using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Projectile snapshots and independent event effects, batched without per-shot nodes.</summary>
public sealed partial class CombatEffectsView
{
    private readonly UnitCatalog _units;
    private readonly ModelDefinition?[] _models;
    private readonly EffectStyle?[][] _shotStyles;
    private readonly int _waterTerrain;
    private readonly List<WorldEvent> _events = [];
    private readonly Dictionary<(EntityId Entity, int Mount), long> _recoilShots = [];
    private readonly FiringEffectsView? _firingEffects;
    private readonly BattleTracesView _battleTraces;
    private readonly ColoredMeshBatch? _bubbles;
    private readonly Dictionary<EntityId, EntityPose> _workSources = [];
    private readonly Dictionary<string, (ColoredMeshBatch Batch, float Aspect, bool Radial)> _projectileSprites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ColoredMeshBatch Batch, float HalfLength)> _projectileModels = new(StringComparer.Ordinal);
    private readonly ColoredMeshBatch _rounds = new(new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 8, Rings = 4 }, "Projectiles");
    private readonly ColoredMeshBatch _beams = new(new BoxMesh { Size = Vector3.One }, "Tracers");
    private readonly ColoredMeshBatch _impacts = new(new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 12, Rings = 4 }, "Impacts");
    private Vector3 _overlayOffset = Vector3.Up * SpriteWorldView.OverlayHeight;
    public Node3D Node { get; } = new() { Name = "CombatEffects" };
    public int ProjectileCount { get; private set; }
    public int ActiveEffects => _events.Count;
    internal BattleDamageView Damage { get; }
    internal IReadOnlyDictionary<EntityId, double>? ObjectScales { get; set; }
    internal void AlignDepthWithCamera(Camera3D camera)
    {
        var back = camera.Basis.Z;
        _overlayOffset = back * (SpriteWorldView.OverlayHeight / back.Y);
    }

    public CombatEffectsView(UnitCatalog units, EffectCatalog effects, ModelCatalog? models = null)
    {
        _units = units;
        _waterTerrain = units.Locomotion?.Terrains.ToList().IndexOf("water") ?? -1;
        _models = units.Presentations.Select(binding => binding.Model is { } id ? models?.Models.GetValueOrDefault(id) : null).ToArray();
        _shotStyles = units.Units.Select((type, unit) => type.Weapons.Select(mount =>
        {
            if (mount.Weapon.Effect == WeaponEffect.Designate) return null;
            string effect = _models[unit]?.Parts.FirstOrDefault(part => part.Mount == mount.Id && part.ShotEffect is not null)?.ShotEffect
                ?? mount.Weapon.Id;
            return effects.Weapons.TryGetValue(effect, out var style) ? style :
                throw new ArgumentException($"Missing shot effect '{effect}' for {type.Id}.{mount.Id}.");
        }).ToArray()).ToArray();
        Damage = new BattleDamageView(units, modelDefinitions: _models);
        Node.AddChild(Damage.Node);
        _battleTraces = new(units, capacity: 72);
        Node.AddChild(_battleTraces.Node);
        foreach (var styles in _shotStyles) foreach (var style in styles)
        {
            if (style is null) continue;
            if (style.ProjectileModel is { } modelPath && !_projectileModels.ContainsKey(modelPath))
                AddProjectileModel(modelPath);
            if (style.ProjectileTexture is not { } path || _projectileSprites.ContainsKey(path)) continue;
            var texture = GD.Load<Texture2D>(path) ?? throw new ArgumentException("Missing projectile texture: " + path);
            var material = new StandardMaterial3D
            {
                AlbedoTexture = texture, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha, CullMode = BaseMaterial3D.CullModeEnum.Disabled
            };
            // Radial effects must stay round even in a steep dive or along the camera axis.
            bool radial = texture is GradientTexture2D { Fill: GradientTexture2D.FillEnum.Radial };
            if (radial)
            {
                material.BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled;
                material.BillboardKeepScale = true;
            }
            PlaneMesh plane = radial ? new QuadMesh() : new PlaneMesh();
            plane.Size = Vector2.One;
            var batch = new ColoredMeshBatch(plane, "ProjectileSprites", material);
            _projectileSprites.Add(path, (batch, (float)texture.GetWidth() / texture.GetHeight(), radial));
            Node.AddChild(batch.Node);
        }
        if (_projectileModels.Count > 0)
        {
            AddProjectileLight(new Vector3(-54, -38, 0), 0.9f);
            AddProjectileLight(new Vector3(-29, 136, 0), 0.45f);
        }
        _hasMountedRockets = effects.Weapons.Values.Any(style => style.MountedRocket is not null || style.AirLaunchDelayTicks.HasValue);
        if (effects.Weapons.Values.Any(style => style.SmallArms is not null || style.ProjectileEffects is not null))
        {
            _firingEffects = new(dynamicLights: false);
            Node.AddChild(_firingEffects.Node);
        }
        if (effects.Weapons.Values.Any(style => style.BubbleTrail))
        {
            _bubbles = CreateBubbles();
            Node.AddChild(_bubbles.Node);
        }
        Node.AddChild(_rounds.Node); Node.AddChild(_beams.Node); Node.AddChild(_impacts.Node); Node.AddChild(_smoke.Node);
    }
    public void Accept(WorldEvent value)
    {
        _firingEffects?.AcceptInterception(value);
        if (value.UnitType >= 0 && value.Kind is (WorldEventKind.WeaponFired or WorldEventKind.ProjectileImpact))
        {
            _events.Add(value);
            if (value.Kind == WorldEventKind.ProjectileImpact)
                _battleTraces.Accept(value, Style(value.UnitType, value.Mount));
            if (value.Kind == WorldEventKind.WeaponFired && Style(value.UnitType, value.Mount).Recoil is not null)
                _recoilShots[(value.Entity, value.Mount)] = value.Tick;
        }
        Damage.Accept(value);
    }

    internal float? Recoil(EntityId entity, int unit, int mount, double time, int tickRate)
    {
        if (_shotStyles[unit][mount]?.Recoil is not { } recoil) return null;
        return _recoilShots.TryGetValue((entity, mount), out long shot) ? recoil.Displacement((time - shot) / tickRate) : 0;
    }

    public void Clear()
    {
        _events.Clear();
        _recoilShots.Clear();
        Damage.Clear();
        _battleTraces.Clear();
        _firingEffects?.ClearInterceptions();
        _smoke.Clear();
        _bubbleTrail.Clear();
        _lastSmokeTick = -1;
    }
    public void Apply(ReadOnlySpan<ProjectilePose> shots, float alpha, long tick, float flightSurface = 0,
        FrameExchange.FrameLease? observation = null, bool reliefProjection = false,
        ReadOnlySpan<EntityPose> actors = default, ReadOnlySpan<WeaponPose> weapons = default, Vector3? cameraBack = null, int tickRate = 25,
        NavigationGrid? ground = null, NavigationGrid? traceGround = null)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        _rounds.Clear(); _beams.Clear(); _impacts.Clear(); ProjectileCount = shots.Length;
        _firingEffects?.BeginFrame();
        foreach (var sprite in _projectileSprites.Values) sprite.Batch.Clear();
        foreach (var model in _projectileModels.Values) model.Batch.Clear();
        if (tick < _lastSmokeTick) { _smoke.Clear(); _bubbleTrail.Clear(); }
        bool emitTrail = tick != _lastSmokeTick;
        _lastSmokeTick = tick;
        double time = (double)tick + alpha;
        var eye = cameraBack ?? Vector3.Up;
        _workSources.Clear();
        bool sourcesLoaded = false;
        if (_hasMountedRockets) ApplyMountedRockets(actors, weapons, tick, alpha, eye, reliefProjection, flightSurface);
        foreach (var shot in shots)
        {
            var weapon = _units.Units[shot.UnitType].Weapons[shot.Mount].Weapon;
            var style = Style(shot.UnitType, shot.Mount);
            var current = Position(shot.Current);
            var previous = Position(shot.Previous);
            float heading = MathF.Atan2(shot.Facing.X, shot.Facing.Y);
            var projection = shot.Projection;
            bool release = shot.LaunchProjection is { Origin: not null } && shot.Departure.Tick > 0;
            bool visibleDrop = style.AirDrop && release;
            bool airLaunch = style.AirLaunchDelayTicks.HasValue && release;
            if (style.AirLaunchDelayTicks is int delay && _units.Units[shot.UnitType].Flight is { } flight)
                ProjectileMesh.Separate(shot, delay, weapon.ProjectileSpeed, flight, tick, ref previous, ref current);
            if (!reliefProjection && (visibleDrop || airLaunch) && _units.Units[shot.UnitType].Flight?.Mode == FlightMode.Hover)
            {
                var drop = shot.LaunchProjection!.Value;
                float lift = SpriteWorldView.HoverLift(shot.Departure.Origin.Elevation / 1024f, flightSurface);
                previous.Z -= lift * drop.PreviousWeight;
                current.Z -= lift * drop.CurrentWeight;
            }
            else if (!reliefProjection && projection.Hover != HoverEndpoints.None)
            {
                var destination = Position(projection.Destination);
                float sourceLift = Lift(projection.LaunchElevation, HoverEndpoints.Source, projection.Hover, flightSurface);
                float targetLift = Lift(projection.Destination.Elevation, HoverEndpoints.Target, projection.Hover, flightSurface);
                float travelled = projection.Travelled / 1024f;
                float previousTravel = Math.Max(0, travelled - previous.DistanceTo(current));
                previous.Z -= PathLift(previous, previousTravel);
                current.Z -= PathLift(current, travelled);
                var aim = destination - previous.Lerp(current, alpha);
                heading = MathF.Atan2(aim.X, aim.Z - targetLift);

                float PathLift(Vector3 point, float distance) => Mathf.Lerp(sourceLift, targetLift,
                    distance > 0 ? distance / (distance + point.DistanceTo(destination)) : 0);
            }
            var forward = previous.DirectionTo(current);
            if (forward == Vector3.Zero)
                forward = weapon.VerticalLaunchTicks > 0 && tick <= shot.Departure.Tick + weapon.VerticalLaunchTicks
                    ? Vector3.Up : new(MathF.Sin(heading), 0, MathF.Cos(heading));
            bool handThrown = weapon.Projectile == ProjectileKind.Grenade && LaunchAnimation(shot.UnitType, shot.Mount)?.LaunchLocal is not null;
            Vector3? dropSocket = visibleDrop ? Position(shot.Departure.Origin) : null;
            if (shot.LaunchProjection is { PreviousWeight: > 0 } anchor &&
                LaunchVisual(shot.UnitType, shot.Mount, shot.Departure, style, forward) is { } launch)
            {
                // Offset the published samples from the muzzle without inserting a separate launch leg.
                var offset = anchor.Origin is { } origin ? launch.Center - Position(origin) :
                    Vector3.Up * (launch.Center.Y - _overlayOffset.Y - anchor.HeightAboveActor / 1024f);
                previous += offset * anchor.PreviousWeight;
                current += offset * anchor.CurrentWeight;
                if (dropSocket.HasValue) dropSocket = launch.Center;
                var tangent = previous.DirectionTo(current);
                if (tangent != Vector3.Zero)
                    forward = anchor.Origin.HasValue && tick == shot.Departure.Tick + 1 && style.MountedRocket is not null
                        ? launch.Direction.Slerp(tangent, alpha) : tangent;
                else if (anchor.Origin.HasValue) forward = launch.Direction;
            }
            if (weapon.Trajectory == ProjectileTrajectory.Cruise && weapon.VerticalLaunchTicks > 0 &&
                shot.Departure.Tick > 0 && tick == shot.Departure.Tick + weapon.VerticalLaunchTicks + 1)
                forward = Vector3.Up.Slerp(forward, alpha);
            if (style.BubbleTrail)
            {
                float dive = SpriteWorldView.SubmergenceBlend(shot.LaunchSubmergence / (float)byte.MaxValue);
                var offset = _overlayOffset * BubbleDepthOffset + Vector3.Up *
                    (dive * SpriteWorldView.SubmergenceTravel * ModelScale(shot.UnitType, shot.Departure.Source));
                previous -= offset;
                current -= offset;
            }
            var point = previous.Lerp(current, alpha);
            float size = (float)style.Size;
            if ((visibleDrop || airLaunch) && shot.Departure.Tick == tick && alpha < 1 && !actors.IsEmpty)
            {
                if (!sourcesLoaded)
                {
                    foreach (ref readonly var actor in actors)
                        if (actor.Flight.Airborne) _workSources[actor.Id] = actor;
                    sourcesLoaded = true;
                }
                if (_workSources.TryGetValue(shot.Departure.Source, out var carrier))
                    point += (Position(carrier.Previous) - Position(carrier.Current)) * (1 - alpha);
            }
            if (dropSocket is { } socket && style.ProjectileModel is { } path)
            {
                var drop = ProjectileMesh.Drop(shot, socket, previous, current, alpha, time, weapon.Projectile == ProjectileKind.Grenade);
                drop.Origin += point - previous.Lerp(current, alpha);
                var (mesh, halfLength) = _projectileModels[path];
                mesh.Add(drop.Origin, Vector3.One * (size / halfLength), drop.Basis, Colors.White);
            }
            else if (style.ProjectileModel is not null || style.ProjectileTexture is not null) ProjectileVisual(style, point, forward, eye);
            else _rounds.Add(point, new(size, size, handThrown ? size : size * 1.7f), PitchBasis(forward, eye), Color(style.Color));
            if (style.ProjectileEffects is { Plasma: true })
                _firingEffects!.DrawPlasmaTrail(point, current - previous, time - shot.Departure.Tick - 1, style, eye);
            if (style.BubbleTrail)
            {
                if (emitTrail) EmitBubbles(previous, current, forward, size, shot.Id, tick);
            }
            else if (weapon.Projectile == ProjectileKind.Missile)
            {
                var motor = RocketSmokeView.Motor.At(style, weapon, shot, time, tickRate);
                var offset = forward * size;
                _firingEffects?.DrawExhaust(point - offset, forward, style, motor, time, shot.Id, eye);
                if (emitTrail) _smoke.Emit(previous - offset, current - offset, shot, motor, tick);
            }
            else if (style.ProjectileEffects is null && !handThrown)
                Beam(previous, point, (float)style.BeamWidth, Color(style.Color, 0.5f));
            else if (weapon.Projectile == ProjectileKind.Cannon && weapon.Trajectory is (ProjectileTrajectory.Direct or ProjectileTrajectory.Planar) &&
                style.ProjectileEffects is { FlashSize: > 0 })
            {
                float streak = Math.Min(previous.DistanceTo(point), size * 2.7f);
                Beam(point - forward * streak, point, (float)style.BeamWidth * 0.55f, Color(style.Color, 0.56f));
            }
        }
        _smoke.Publish(time, observation);
        PublishBubbles(time, observation);
        int write = 0;
        for (int read = 0; read < _events.Count; read++)
        {
            var value = _events[read];
            var style = Style(value.UnitType, value.Mount);
            var weapon = _units.Units[value.UnitType].Weapons[value.Mount].Weapon;
            bool fired = value.Kind == WorldEventKind.WeaponFired;
            bool smallArms = style.SmallArms is not null && fired &&
                weapon is { Projectile: ProjectileKind.Hitscan, Effect: WeaponEffect.Damage };
            bool projectileLaunch = style.ProjectileEffects is not null && fired &&
                weapon.Projectile != ProjectileKind.Hitscan;
            double age = time - value.Tick;
            double duration = smallArms || projectileLaunch || fired && style.Recoil is not null
                ? FiringEffectsView.LaunchLifetime(style) * tickRate : style.DurationTicks;
            if (age >= duration || !FiringEffectsView.Visible(observation, fired ? value.SourcePosition : value.Position))
            {
                if (fired && style.Recoil is not null && _recoilShots.TryGetValue((value.Entity, value.Mount), out long latest) && latest == value.Tick)
                    _recoilShots.Remove((value.Entity, value.Mount));
                continue;
            }
            _events[write++] = value; if (age < 0) continue;
            float phase = (float)(age / style.DurationTicks);
            var contact = value.Impact is { } hit && FiringEffectsView.Visible(observation, hit.Position) ? value.Impact : null;
            var endpoint = contact?.Position ?? value.Position;
            if (fired)
            {
                if (weapon.ConsumesSource || style.BubbleTrail || style.AirDrop || style.AirLaunchDelayTicks is > 0) continue;
                if (weapon.Projectile == ProjectileKind.Grenade &&
                    LaunchAnimation(value.UnitType, value.Mount)?.LaunchLocal is not null)
                    continue;
                var sourcePoint = value.SourcePosition;
                if (weapon.Effect == WeaponEffect.Repair && _units.Presentations[value.UnitType].Model == "rigger") continue;
                if (weapon.Effect == WeaponEffect.Repair && observation is not null)
                {
                    if (!sourcesLoaded)
                    {
                        foreach (var pose in observation.Poses) _workSources[pose.Id] = pose;
                        sourcesLoaded = true;
                    }
                    if (_workSources.TryGetValue(value.Entity, out var actor) && actor.Flight.Airborne)
                        sourcePoint = WorkSource(actor, value.Position, alpha);
                }
                var source = Position(sourcePoint);
                var direction = source.DirectionTo(Position(endpoint));
                if (weapon.VerticalLaunchTicks > 0) direction = Vector3.Up;
                if (direction == Vector3.Zero) direction = Vector3.Forward;
                if (value.Departure.Tick > 0 && LaunchVisual(value.UnitType, value.Mount, value.Departure, style, direction) is { } launch)
                {
                    source = style.MountedRocket is null ? launch.Center : launch.Center - launch.Direction * (float)style.Size;
                    direction = launch.Direction;
                }
                else if (style.AirLaunchDelayTicks.HasValue && value.Departure.Tick > 0)
                {
                    var body = value.Departure.BodyFacing;
                    direction = new Vector3(body.X, 0, body.Y).Normalized();
                    source -= direction * (float)style.Size;
                }
                else if (smallArms) source.Y += (float)style.SmallArms!.FallbackMuzzleHeight;
                if (!reliefProjection) source.Z -= Lift(sourcePoint.Elevation, HoverEndpoints.Source, value.Hover, flightSurface);
                if (projectileLaunch)
                {
                    var dust = FiringEffectsView.GroundDustPoint(value, style, ground ?? observation?.Grid, _waterTerrain);
                    _firingEffects!.DrawProjectileLaunch(source, direction, style, (float)(age / tickRate), eye,
                        dust is { } point && FiringEffectsView.Visible(observation, point) ? Position(point) : null);
                    continue;
                }
                if (weapon.Projectile == ProjectileKind.Hitscan)
                {
                    var target = Position(endpoint);
                    if (!reliefProjection) target.Z -= Lift(endpoint.Elevation, HoverEndpoints.Target, value.Hover, flightSurface);
                    if (smallArms)
                    {
                        if (contact is { UnitType: not null, Airborne: false })
                            target += Vector3.Up * 0.32f;
                        _firingEffects!.DrawShot(source, target, style, (float)(age / tickRate), eye,
                            FiringEffectsView.VisibleFraction(observation, sourcePoint, endpoint),
                            contact is null ? ImpactSurface.Suppressed : FiringEffectsView.SurfaceOf(_units, contact),
                            FiringEffectsView.HasTracer(style, weapon, value));
                        continue;
                    }
                    Beam(source, target, (float)style.BeamWidth, Color(style.Color, 1 - phase));
                }
                _impacts.Add(source, new(0.25f * (1 - phase), 0.05f, 0.25f * (1 - phase)), 0, Color(style.Color, 1 - phase));
            }
            else
            {
                if (_firingEffects?.IsInterception(value) == true) continue;
                float size = (float)style.ImpactSize * (0.3f + phase);
                var target = Position(endpoint);
                if (!reliefProjection) target.Z -= Lift(endpoint.Elevation, HoverEndpoints.Target, value.Hover, flightSurface);
                if (style.ProjectileEffects is not null && !style.BubbleTrail)
                {
                    var incoming = value.ProjectileId > 0 && value.SourcePosition != default
                        ? Position(value.SourcePosition).DirectionTo(target) : Vector3.Zero;
                    _firingEffects!.DrawProjectileImpact(target, style, phase, eye, FiringEffectsView.SurfaceOf(_units, contact), incoming);
                }
                else _impacts.Add(target, new(size * 2, 0.08f, size * 2), 0, Color(style.ImpactColor, 1 - phase));
            }
        }
        if (write < _events.Count) _events.RemoveRange(write, _events.Count - write);
        _battleTraces.Apply(traceGround ?? observation?.BaseGrid ?? ground ?? observation?.Grid, observation, tick, alpha, tickRate, eye);
        _firingEffects?.DrawInterceptions(time, tickRate, eye, observation, _overlayOffset);
        _firingEffects?.Publish();
        _rounds.Publish(); _beams.Publish(); _impacts.Publish();
        foreach (var sprite in _projectileSprites.Values) sprite.Batch.Publish();
        foreach (var model in _projectileModels.Values) model.Batch.Publish();
    }
    internal WorldPosition WorkSource(in EntityPose actor, WorldPosition target, float alpha)
    {
        var previous = actor.Previous; var current = actor.Current;
        var point = new WorldPosition((int)Mathf.Lerp(previous.X, current.X, alpha), (int)Mathf.Lerp(previous.Y, current.Y, alpha),
            (int)Mathf.Lerp(previous.Elevation, current.Elevation, alpha));
        return ObjectGeometry.ClosestPoint(_units.Units[actor.UnitType], point, target) with { Elevation = point.Elevation };
    }
    internal EffectStyle Style(int unit, int mount) => _shotStyles[unit][mount]!;
    private void Beam(Vector3 from, Vector3 to, float width, Color color)
    {
        var delta = to - from;
        float length = delta.Length();
        if (length < 0.003f) return;
        var direction = delta / length;
        var up = Math.Abs(direction.Y) < 0.99f ? Vector3.Up : Vector3.Right;
        _beams.Add((from + to) / 2, new(width, width, length), Basis.LookingAt(direction, up), color);
    }
    private static float Lift(int elevation, HoverEndpoints endpoint, HoverEndpoints hover, float flightSurface) =>
        (hover & endpoint) != 0 ? SpriteWorldView.HoverLift(elevation / 1024f, flightSurface) : 0;
    private Vector3 Position(WorldPosition p) => new Vector3(p.X, p.Elevation, p.Y) / 1024f + _overlayOffset;
    private static Color Color(double[] c, float alpha = 1) => new((float)c[0], (float)c[1], (float)c[2], alpha);
}
