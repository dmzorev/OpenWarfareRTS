using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private FiringEffectsView _firingEffects = null!;
    private RocketSmokeView _rocketSmoke = null!;
    private BattleTracesView _battleTraces = null!;
    private ColoredMeshBatch _projectiles = null!;
    private ColoredMeshBatch _lightRockets = null!;
    private readonly Dictionary<string, (ColoredMeshBatch Batch, float HalfLength)> _missileModels = new(StringComparer.Ordinal);
    private UnitCatalog _combatCatalog = null!;
    private (WeaponDefinition Weapon, EffectStyle Style)[][] _weaponEffects = [];
    private readonly List<WorldEvent> _firingEvents = [];
    private readonly Dictionary<EntityId, WorldEvent> _barrelShots = [];
    private long _lastExhaustTick = -1;
    private int _firingWaterTerrain = -1;

    private void CreateCombatEffects(UnitCatalog catalog, EffectCatalog effects)
    {
        _combatCatalog = catalog;
        _firingWaterTerrain = catalog.Locomotion?.Terrains.ToList().IndexOf("water") ?? -1;
        _battleDamage = new BattleDamageView(catalog, index => _models[index].BreakawayParts, wreckSmokeSeconds: 12);
        AddChild(_battleDamage.Node);
        _weaponEffects = catalog.Units.Select(unit => unit.Weapons.Select(mount =>
            (mount.Weapon, effects.Weapons[mount.Weapon.Id])).ToArray()).ToArray();
        _projectiles = new(new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 8, Rings = 4 }, "Projectiles");
        _projectiles.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        _lightRockets = new(new CapsuleMesh { Radius = 0.11f, Height = 1, RadialSegments = 8, Rings = 3 }, "LightRockets",
            new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.72f });
        _lightRockets.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        _firingEffects = new(dynamicLights: true);
        _rocketSmoke = new();
        _battleTraces = new(catalog, capacity: 160);
        AddChild(_projectiles.Node);
        AddChild(_lightRockets.Node);
        AddChild(_firingEffects.Node);
        AddChild(_rocketSmoke.Node);
        AddChild(_battleTraces.Node);
        foreach (var path in _weaponEffects.SelectMany(mounts => mounts).Select(mount => mount.Style.ProjectileModel).OfType<string>().Distinct())
        {
            var model = ProjectileMesh.Load(path);
            _missileModels.Add(path, model);
            AddChild(model.Batch.Node);
        }
    }

    private void AcceptFiringEvent(WorldEvent value)
    {
        _firingEffects.AcceptInterception(value);
        if (value.UnitType >= 0 && value.Kind is (WorldEventKind.WeaponFired or WorldEventKind.ProjectileImpact))
        {
            _firingEvents.Add(value);
            if (value.Kind == WorldEventKind.ProjectileImpact)
                _battleTraces.Accept(value, _weaponEffects[value.UnitType][value.Mount].Style);
        }
        if (value.UnitType >= 0 && value.Kind == WorldEventKind.WeaponFired && value.Mount == 0 &&
            (_models[value.UnitType].Barrel is not null || _models[value.UnitType].TurretMount?.Weapon.Projectile == ProjectileKind.Missile))
            _barrelShots[value.Entity] = value;
    }

    private void UpdateFiringEffects(FrameExchange.FrameLease frame, float alpha)
    {
        _firingEffects.BeginFrame();
        double time = (double)frame.Tick + alpha;
        UpdateProjectiles(frame, alpha, time);
        int write = 0;
        for (int read = 0; read < _firingEvents.Count; read++)
        {
            var value = _firingEvents[read];
            var (weapon, style) = _weaponEffects[value.UnitType][value.Mount];
            bool fired = value.Kind == WorldEventKind.WeaponFired;
            if (fired && weapon.Effect == WeaponEffect.Repair && _models[value.UnitType].Rigger is not null) continue;
            if (!FiringEffectsView.Visible(frame, fired ? value.SourcePosition : value.Position)) continue;
            bool smallArms = fired && style.SmallArms is not null;
            double age = time - value.Tick;
            double duration = fired ? FiringEffectsView.LaunchLifetime(style) * frame.TickRate : style.DurationTicks;
            if (age >= duration) continue;
            _firingEvents[write++] = value;
            if (age < 0) continue;
            var contact = value.Impact is { } hit && FiringEffectsView.Visible(frame, hit.Position) ? value.Impact : null;
            var endpoint = contact?.Position ?? value.Position;
            var target = Display(endpoint);
            if (!fired)
            {
                if (_firingEffects.IsInterception(value)) continue;
                var incoming = value.ProjectileId > 0 && value.SourcePosition != default
                    ? Display(value.SourcePosition).DirectionTo(target) : Vector3.Zero;
                _firingEffects.DrawProjectileImpact(target, style, (float)(age / duration), _camera.Basis.Z,
                    FiringEffectsView.SurfaceOf(_combatCatalog, contact), incoming);
                continue;
            }
            if (style.AirDrop || style.AirLaunchDelayTicks is > 0) continue;
            var launch = weapon.VerticalLaunchTicks > 0 ? Vector3.Up :
                weapon.Trajectory == ProjectileTrajectory.Arc || _models[value.UnitType].Barrel is not null
                ? LaunchDirection(weapon, value.SourcePosition, value.Position) : Vector3.Zero;
            var rack = RackLaunch(value.UnitType, value.Departure);
            var source = rack?.Tail ?? VisualMuzzle(value.UnitType, value.SourcePosition, value.Departure, launch, value.Outlet, value.Mount);
            if (_models[value.UnitType].Gunner is not null && _actors.TryGetValue(value.Entity, out var gunner)
                && gunner.GunnerFlash is { } flash)
                source = flash;
            if (_models[value.UnitType].Aircraft && _actors.TryGetValue(value.Entity, out var carrier) &&
                _combatCatalog.Units[value.UnitType].Weapons[value.Mount].Outlets is { } sockets)
            {
                var socket = sockets[value.Outlet];
                source = carrier.Node.Transform * (new Vector3(-socket.Right, socket.Height, socket.Forward) / CellSize);
                launch = carrier.Node.Basis.Z;
                if (!smallArms) source -= launch * (float)style.Size;
            }
            if (smallArms)
            {
                if (contact is { UnitType: not null, Airborne: false }) target.Y += 0.65f;
                _firingEffects.DrawShot(source, target, style, (float)(age / frame.TickRate), _camera.Basis.Z,
                    FiringEffectsView.VisibleFraction(frame, value.SourcePosition, endpoint),
                    contact is null ? ImpactSurface.Suppressed : FiringEffectsView.SurfaceOf(_combatCatalog, contact),
                    FiringEffectsView.HasTracer(style, weapon, value));
            }
            else
            {
                var direction = rack?.Direction ?? (launch == Vector3.Zero ? source.DirectionTo(target) : launch);
                var dust = FiringEffectsView.GroundDustPoint(value, style, frame.Grid, _firingWaterTerrain);
                _firingEffects.DrawProjectileLaunch(source, direction, style, (float)(age / frame.TickRate), _camera.Basis.Z,
                    dust is { } point && FiringEffectsView.Visible(frame, point) ? Display(point) : null);
            }
        }
        if (write < _firingEvents.Count) _firingEvents.RemoveRange(write, _firingEvents.Count - write);
        _battleTraces.Apply(frame.BaseGrid ?? frame.Grid, frame, frame.Tick, alpha, frame.TickRate, _camera.Basis.Z);
        _firingEffects.DrawInterceptions(time, frame.TickRate, _camera.Basis.Z, frame);
        _firingEffects.Publish();
    }

    private void UpdateProjectiles(FrameExchange.FrameLease frame, float alpha, double time)
    {
        _projectiles.Clear();
        _lightRockets.Clear();
        foreach (var mesh in _missileModels.Values) mesh.Batch.Clear();
        foreach (ref readonly var pose in frame.Poses)
        {
            if (!pose.Flight.Airborne || !_models[pose.UnitType].WingStores || !_actors.TryGetValue(pose.Id, out var actor)) continue;
            foreach (var channel in frame.Weapons.Slice(pose.WeaponOffset, pose.WeaponCount))
            {
                var style = _weaponEffects[pose.UnitType][channel.Mount].Style;
                if (!style.AirLaunchDelayTicks.HasValue) continue;
                var carrier = actor.Node.Transform;
                carrier.Basis *= new Basis(Vector3.Up, Mathf.Pi);
                ProjectileMesh.AirStores(_missileModels[style.ProjectileModel!], (float)style.Size,
                    carrier, pose.Flight, pose.Ammo, channel, _combatCatalog.Units[pose.UnitType].Weapons[channel.Mount]);
            }
        }
        if (frame.Tick < _lastExhaustTick) _rocketSmoke.Clear();
        bool emitSmoke = frame.Tick != _lastExhaustTick;
        _lastExhaustTick = frame.Tick;
        foreach (var shot in frame.Projectiles)
        {
            var (weapon, style) = _weaponEffects[shot.UnitType][shot.Mount];
            var from = Display(shot.Previous);
            var to = Display(shot.Current);
            var launch = Vector3.Zero;
            if (style.AirDrop && shot.LaunchProjection is { Origin: { } release } && shot.Departure.Tick > 0)
            {
                var drop = DropPose(shot, Display(release), from, to, alpha, time, weapon.Projectile == ProjectileKind.Grenade);
                var model = _missileModels[style.ProjectileModel!];
                model.Batch.Add(drop.Origin, Vector3.One * ((float)style.Size / model.HalfLength), drop.Basis, Colors.White);
                continue;
            }
            (Vector3 Center, Vector3 Tail, Vector3 Direction)? rack = null;
            if (shot.LaunchProjection is { PreviousWeight: > 0, Origin: { } origin } anchor && shot.Departure.Tick > 0)
            {
                rack = RackLaunch(shot.UnitType, shot.Departure);
                if (anchor.LaunchTangent is { } tangent) launch = Display(tangent).Normalized();
                var muzzle = rack?.Center ?? VisualMuzzle(shot.UnitType, origin, shot.Departure, launch, mountIndex: shot.Mount);
                var offset = muzzle - Display(origin);
                from += offset * anchor.PreviousWeight;
                to += offset * anchor.CurrentWeight;
            }
            if (style.AirLaunchDelayTicks is int delay && _combatCatalog.Units[shot.UnitType].Flight is { } flight)
                ProjectileMesh.Separate(shot, delay, weapon.ProjectileSpeed, flight, frame.Tick, ref from, ref to);
            var forward = from.DirectionTo(to);
            if (style.AirLaunchDelayTicks.HasValue && shot.Departure.Tick == frame.Tick &&
                shot.LaunchProjection is { Origin: { } socket } && _actors.TryGetValue(shot.Departure.Source, out var carrier))
            {
                var body = shot.Departure.BodyFacing;
                var local = (Display(socket) - Display(shot.Departure.Origin)).Rotated(Vector3.Up, -Mathf.Atan2(body.X, body.Y));
                from = to = carrier.Node.Transform * local;
                forward = carrier.Node.Basis.Z;
            }
            if (rack is { } departure)
            {
                if (forward == Vector3.Zero && frame.Tick == shot.Departure.Tick) forward = departure.Direction;
                else if (frame.Tick == shot.Departure.Tick + 1 && forward != Vector3.Zero)
                    forward = departure.Direction.Slerp(forward, alpha);
            }
            if (forward == Vector3.Zero) forward = launch;
            if (forward == Vector3.Zero) forward = new Vector3(shot.Facing.X, 0, shot.Facing.Y).Normalized();
            if (forward == Vector3.Zero) forward = Vector3.Forward;
            var up = MathF.Abs(forward.Y) > 0.99f ? Vector3.Right : Vector3.Up;
            var point = from.Lerp(to, alpha);
            float size = (float)style.Size;
            var color = new Color((float)style.Color[0], (float)style.Color[1], (float)style.Color[2]);
            var basis = Basis.LookingAt(forward, up);
            if (style.ProjectileModel is { } path)
            {
                var mesh = _missileModels[path];
                mesh.Batch.Add(point, Vector3.One * (size / mesh.HalfLength), basis, Colors.White);
            }
            else if (weapon.Projectile == ProjectileKind.Missile)
            {
                var rocketBasis = new Basis(basis.X, forward, basis.Y);
                var casing = new Color(0.45f, 0.49f, 0.46f).Lerp(color, 0.2f);
                _lightRockets.Add(point, Vector3.One * (2 * size), rocketBasis, casing);
            }
            else if (style.ProjectileEffects is { Plasma: true })
            {
                _projectiles.Add(point, Vector3.One * size, basis, color);
                _firingEffects.DrawPlasmaTrail(point, to - from, time - shot.Departure.Tick - 1, style, _camera.Basis.Z);
            }
            else _projectiles.Add(point, new(size, size, size * 2.3f), basis, color);

            if (weapon.Projectile == ProjectileKind.Missile)
            {
                var motor = RocketSmokeView.Motor.At(style, weapon, shot, time, frame.TickRate);
                var offset = forward * size;
                _firingEffects.DrawExhaust(point - offset, forward, style, motor, time, shot.Id, _camera.Basis.Z);
                if (emitSmoke) _rocketSmoke.Emit(from - offset, to - offset, shot, motor, frame.Tick);
            }
        }
        _projectiles.Publish();
        _lightRockets.Publish();
        foreach (var mesh in _missileModels.Values) mesh.Batch.Publish();
        _rocketSmoke.Publish(time, frame);
    }

    private Transform3D DropPose(in ProjectilePose shot, Vector3 origin, Vector3 previous, Vector3 current,
        float alpha, double time, bool tumble)
    {
        var departure = shot.Departure;
        if (time < departure.Tick + 1 && _actors.TryGetValue(departure.Source, out var actor) &&
            actor.Payload is { } payload)
            return payload.GlobalTransform.Orthonormalized();

        var body = departure.BodyFacing;
        var heading = new Basis(Vector3.Up, Mathf.Atan2(body.X, body.Y) + Mathf.Pi);
        var socket = Display(departure.Origin) + heading * _models[shot.UnitType].PayloadOffset;
        var anchor = shot.LaunchProjection!.Value;
        previous += (socket - origin) * anchor.PreviousWeight;
        current += (socket - origin) * anchor.CurrentWeight;
        return ProjectileMesh.Drop(shot, socket, previous, current, alpha, time, tumble);
    }

    private (Vector3 Center, Vector3 Tail, Vector3 Direction)? RackLaunch(int type, ProjectileDeparture departure)
    {
        if (departure.Tick <= 0 || _models[type].Rack is not { } rack) return null;
        var normal = _terrain.NormalAt(departure.Origin);
        var body = departure.BodyFacing;
        var heading = rack.Style.FollowsBody ? body : departure.MountFacing;
        var bodyFacing = AlongSlope(Mathf.Atan2(body.X, body.Y), normal);
        var tubeFacing = AlongSlope(Mathf.Atan2(heading.X, heading.Y), normal);
        var bodyBasis = new Basis(-normal.Cross(bodyFacing).Normalized(), normal, -bodyFacing);
        var tubeBasis = new Basis(-normal.Cross(tubeFacing).Normalized(), normal, -tubeFacing);
        var socket = Display(departure.Origin) + bodyBasis * rack.Socket;
        var mounted = rack.Pose(1);
        return (socket + tubeBasis * mounted.Origin, socket + tubeBasis * rack.Tail,
            (tubeBasis * mounted.Basis * Vector3.Forward).Normalized());
    }

    private static Vector3 LaunchDirection(WeaponDefinition weapon, WorldPosition from, WorldPosition to) =>
        Display(weapon.LaunchTangent(from, to)).Normalized();

    private Vector3 VisualMuzzle(int type, WorldPosition fallback, ProjectileDeparture departure, Vector3 launch = default, int outlet = 0, int mountIndex = 0)
    {
        var model = _models[type];
        if (departure.Tick <= 0) return Display(fallback);
        var aim = departure.MountFacing;
        float heading = Mathf.Atan2(aim.X, aim.Y);
        var origin = Display(departure.Origin);
        if (model.Packs is { } packs && _actors.TryGetValue(departure.Source, out var actor)
            && actor.Pack is { } pack && pack.Model == packs[mountIndex] && pack.ReleaseTick == departure.Tick)
            return origin + pack.ReleaseOffset;
        if (model.ShoulderMuzzle is { } shoulder)
            return origin + shoulder.Rotated(Vector3.Up, heading);
        if (model.Barrel is not { } barrel) return Display(fallback);

        var normal = _terrain.NormalAt(departure.Origin);
        var body = departure.BodyFacing;
        var bodyForward = AlongSlope(Mathf.Atan2(body.X, body.Y), normal);
        var mount = new Basis(normal.Cross(bodyForward).Normalized(), normal, bodyForward);
        var forward = AlongSlope(heading, normal);
        var adjusted = BarrelRig.Aim(launch, normal, forward);
        var turret = new Basis(-normal.Cross(adjusted.Forward).Normalized(), normal, -adjusted.Forward);
        float pitch = launch == Vector3.Zero ? 0 : adjusted.Pitch - barrel.RestPitch;
        var socket = new Vector3(-barrel.Socket.X, barrel.Socket.Y, -barrel.Socket.Z);
        var muzzle = (uint)outlet < (uint)barrel.Outlets.Length ? barrel.Outlets[outlet] : barrel.Bore;
        return origin + mount * socket + turret * (barrel.Pivot + muzzle.Rotated(Vector3.Right, pitch));
    }
}
