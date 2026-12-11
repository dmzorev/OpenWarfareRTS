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
    private ColoredMeshBatch _projectiles = null!;
    private UnitCatalog _combatCatalog = null!;
    private (WeaponDefinition Weapon, EffectStyle Style)[][] _weaponEffects = [];
    private readonly List<WorldEvent> _firingEvents = [];
    private readonly Dictionary<EntityId, WorldEvent> _barrelShots = [];
    private long _lastExhaustTick = -1;

    private void CreateCombatEffects(UnitCatalog catalog, EffectCatalog effects)
    {
        _combatCatalog = catalog;
        _battleDamage = new BattleDamageView(catalog, index => _models[index].BreakawayParts);
        AddChild(_battleDamage.Node);
        _weaponEffects = catalog.Units.Select(unit => unit.Weapons.Select(mount =>
            (mount.Weapon, effects.Weapons[mount.Weapon.Id])).ToArray()).ToArray();
        _projectiles = new(new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 8, Rings = 4 }, "Projectiles");
        _projectiles.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        _firingEffects = new(dynamicLights: true);
        _rocketSmoke = new();
        AddChild(_projectiles.Node);
        AddChild(_firingEffects.Node);
        AddChild(_rocketSmoke.Node);
    }

    private void AcceptFiringEvent(WorldEvent value)
    {
        if (value.UnitType >= 0 && value.Kind is (WorldEventKind.WeaponFired or WorldEventKind.ProjectileImpact))
            _firingEvents.Add(value);
        if (value.UnitType >= 0 && value.Kind == WorldEventKind.WeaponFired && value.Mount == 0 &&
            _models[value.UnitType].Barrel is not null)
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
                var incoming = value.ProjectileId > 0 && value.SourcePosition != default
                    ? Display(value.SourcePosition).DirectionTo(target) : Vector3.Zero;
                _firingEffects.DrawProjectileImpact(target, style, (float)(age / duration), _camera.Basis.Z,
                    FiringEffectsView.SurfaceOf(_combatCatalog, contact), incoming);
                continue;
            }
            var launch = weapon.Trajectory == ProjectileTrajectory.Arc || _models[value.UnitType].Barrel is not null
                ? LaunchDirection(weapon, value.SourcePosition, value.Position) : Vector3.Zero;
            var source = VisualMuzzle(value.UnitType, value.SourcePosition, value.Departure, launch, value.Outlet);
            if (smallArms)
            {
                if (contact is { UnitType: not null, Airborne: false }) target.Y += 0.65f;
                _firingEffects.DrawShot(source, target, style, (float)(age / frame.TickRate), _camera.Basis.Z,
                    FiringEffectsView.VisibleFraction(frame, value.SourcePosition, endpoint),
                    contact is null ? ImpactSurface.Suppressed : FiringEffectsView.SurfaceOf(_combatCatalog, contact));
            }
            else
            {
                var direction = launch == Vector3.Zero ? source.DirectionTo(target) : launch;
                _firingEffects.DrawProjectileLaunch(source, direction, style, (float)(age / frame.TickRate), _camera.Basis.Z);
            }
        }
        if (write < _firingEvents.Count) _firingEvents.RemoveRange(write, _firingEvents.Count - write);
        _firingEffects.Publish();
    }

    private void UpdateProjectiles(FrameExchange.FrameLease frame, float alpha, double time)
    {
        _projectiles.Clear();
        if (frame.Tick < _lastExhaustTick) _rocketSmoke.Clear();
        bool emitSmoke = frame.Tick != _lastExhaustTick;
        _lastExhaustTick = frame.Tick;
        foreach (var shot in frame.Projectiles)
        {
            var (weapon, style) = _weaponEffects[shot.UnitType][shot.Mount];
            var from = Display(shot.Previous);
            var to = Display(shot.Current);
            var launch = Vector3.Zero;
            if (shot.LaunchProjection is { PreviousWeight: > 0, Origin: { } origin } anchor && shot.Departure.Tick > 0)
            {
                if (anchor.LaunchTangent is { } tangent) launch = Display(tangent).Normalized();
                var offset = VisualMuzzle(shot.UnitType, origin, shot.Departure, launch) - Display(origin);
                from += offset * anchor.PreviousWeight;
                to += offset * anchor.CurrentWeight;
            }
            var forward = from.DirectionTo(to);
            if (forward == Vector3.Zero) forward = launch;
            if (forward == Vector3.Zero) forward = new Vector3(shot.Facing.X, 0, shot.Facing.Y).Normalized();
            if (forward == Vector3.Zero) forward = Vector3.Forward;
            var up = MathF.Abs(forward.Y) > 0.99f ? Vector3.Right : Vector3.Up;
            var point = from.Lerp(to, alpha);
            float size = (float)style.Size;
            var color = new Color((float)style.Color[0], (float)style.Color[1], (float)style.Color[2]);
            _projectiles.Add(point, new(size, size, size * 2.3f), Basis.LookingAt(forward, up), color);

            if (weapon.Projectile == ProjectileKind.Missile)
            {
                var tail = point - forward * (size * 1.15f);
                _firingEffects.DrawExhaust(tail, forward, style, time, shot.Id, _camera.Basis.Z);
                if (emitSmoke) _rocketSmoke.Emit(tail, shot.Current, style, time);
            }
        }
        _projectiles.Publish();
        _rocketSmoke.Publish(time, frame);
    }

    private static Vector3 LaunchDirection(WeaponDefinition weapon, WorldPosition from, WorldPosition to) =>
        Display(weapon.LaunchTangent(from, to)).Normalized();

    private Vector3 VisualMuzzle(int type, WorldPosition fallback, ProjectileDeparture departure, Vector3 launch = default, int outlet = 0)
    {
        var model = _models[type];
        if (departure.Tick <= 0) return Display(fallback);
        var aim = departure.MountFacing;
        float heading = Mathf.Atan2(aim.X, aim.Y);
        var origin = Display(departure.Origin);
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
