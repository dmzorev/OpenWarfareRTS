using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Projectile snapshots and independent event effects, batched without per-shot nodes.</summary>
public sealed partial class CombatEffectsView
{
    private readonly UnitCatalog _units;
    private readonly EffectCatalog _effects;
    private readonly ModelDefinition?[] _models;
    private readonly List<WorldEvent> _events = [];
    private readonly FiringEffectsView? _firingEffects;
    private readonly ColoredMeshBatch? _bubbles;
    private readonly Dictionary<EntityId, EntityPose> _workSources = [];
    private readonly Dictionary<string, (ColoredMeshBatch Batch, float Aspect)> _projectileSprites = new(StringComparer.Ordinal);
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
        _units = units; _effects = effects;
        _models = units.Presentations.Select(binding => binding.Model is { } id ? models?.Models.GetValueOrDefault(id) : null).ToArray();
        Damage = new BattleDamageView(units, modelDefinitions: _models);
        Node.AddChild(Damage.Node);
        foreach (var type in units.Units) foreach (var mount in type.Weapons)
        {
            if (mount.Weapon.Effect == WeaponEffect.Designate) continue;
            if (!effects.Weapons.TryGetValue(mount.Weapon.Id, out var style)) throw new ArgumentException("Missing effect: " + mount.Weapon.Id);
            if (style.ProjectileModel is { } modelPath && !_projectileModels.ContainsKey(modelPath))
                AddProjectileModel(modelPath);
            if (style.ProjectileTexture is not { } path || _projectileSprites.ContainsKey(path)) continue;
            var texture = GD.Load<Texture2D>(path) ?? throw new ArgumentException("Missing projectile texture: " + path);
            var material = new StandardMaterial3D
            {
                AlbedoTexture = texture, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha, CullMode = BaseMaterial3D.CullModeEnum.Disabled
            };
            var batch = new ColoredMeshBatch(new PlaneMesh { Size = Vector2.One }, "ProjectileSprites", material);
            _projectileSprites.Add(path, (batch, (float)texture.GetWidth() / texture.GetHeight()));
            Node.AddChild(batch.Node);
        }
        if (_projectileModels.Count > 0)
        {
            AddProjectileLight(new Vector3(-54, -38, 0), 0.9f);
            AddProjectileLight(new Vector3(-29, 136, 0), 0.45f);
        }
        _hasMountedRockets = effects.Weapons.Values.Any(style => style.MountedRocket is not null);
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
        if (value.UnitType >= 0 && value.Kind is (WorldEventKind.WeaponFired or WorldEventKind.ProjectileImpact)) _events.Add(value);
        Damage.Accept(value);
    }
    public void Clear()
    {
        _events.Clear();
        Damage.Clear();
        _smoke.Clear();
        _bubbleTrail.Clear();
        _lastSmokeTick = -1;
    }
    public void Apply(ReadOnlySpan<ProjectilePose> shots, float alpha, long tick, float flightSurface = 0,
        FrameExchange.FrameLease? observation = null, bool reliefProjection = false,
        ReadOnlySpan<EntityPose> actors = default, ReadOnlySpan<WeaponPose> weapons = default, Vector3? cameraBack = null, int tickRate = 25)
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
        if (_hasMountedRockets) ApplyMountedRockets(actors, weapons, tick, alpha, eye);
        foreach (var shot in shots)
        {
            var weapon = _units.Units[shot.UnitType].Weapons[shot.Mount].Weapon;
            var style = _effects.Weapons[weapon.Id];
            var current = Position(shot.Current);
            var previous = Position(shot.Previous);
            float heading = MathF.Atan2(shot.Facing.X, shot.Facing.Y);
            var projection = shot.Projection;
            if (!reliefProjection && projection.Hover != HoverEndpoints.None)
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
            if (shot.LaunchProjection is { PreviousWeight: > 0 } anchor &&
                LaunchVisual(shot.UnitType, shot.Mount, shot.Departure, style, forward) is { } launch)
            {
                // Offset the published samples from the muzzle without inserting a separate launch leg.
                var offset = anchor.Origin is { } origin ? launch.Center - Position(origin) :
                    Vector3.Up * (launch.Center.Y - _overlayOffset.Y - anchor.HeightAboveActor / 1024f);
                previous += offset * anchor.PreviousWeight;
                current += offset * anchor.CurrentWeight;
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
            if (style.ProjectileModel is not null || style.ProjectileTexture is not null) ProjectileVisual(style, point, forward, eye);
            else _rounds.Add(point, new(size, size, handThrown ? size : size * 1.7f), PitchBasis(forward, eye), Color(style.Color));
            if (style.BubbleTrail)
            {
                if (emitTrail) EmitBubbles(previous, current, forward, size, shot.Id, tick);
            }
            else if (weapon.Projectile == ProjectileKind.Missile)
            {
                var tail = point - forward * size;
                _firingEffects?.DrawExhaust(tail, forward, style, time, shot.Id, eye);
                if (emitTrail) _smoke.Emit(tail, shot.Current, style, time);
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
        _workSources.Clear();
        bool sourcesLoaded = false;
        int write = 0;
        for (int read = 0; read < _events.Count; read++)
        {
            var value = _events[read];
            if (!FiringEffectsView.Visible(observation, value.Kind == WorldEventKind.WeaponFired ? value.SourcePosition : value.Position))
                continue;
            var style = Style(value.UnitType, value.Mount);
            var weapon = _units.Units[value.UnitType].Weapons[value.Mount].Weapon;
            bool smallArms = style.SmallArms is not null && value.Kind == WorldEventKind.WeaponFired &&
                weapon is { Projectile: ProjectileKind.Hitscan, Effect: WeaponEffect.Damage };
            bool projectileLaunch = style.ProjectileEffects is not null && value.Kind == WorldEventKind.WeaponFired &&
                weapon.Projectile != ProjectileKind.Hitscan;
            double age = time - value.Tick;
            double duration = smallArms || projectileLaunch ? FiringEffectsView.LaunchLifetime(style) * tickRate : style.DurationTicks;
            if (age >= duration) continue;
            _events[write++] = value; if (age < 0) continue;
            float phase = (float)(age / style.DurationTicks);
            var contact = value.Impact is { } hit && FiringEffectsView.Visible(observation, hit.Position) ? value.Impact : null;
            var endpoint = contact?.Position ?? value.Position;
            if (value.Kind == WorldEventKind.WeaponFired)
            {
                if (weapon.ConsumesSource || style.BubbleTrail) continue;
                if (weapon.Projectile == ProjectileKind.Grenade &&
                    LaunchAnimation(value.UnitType, value.Mount)?.LaunchLocal is not null)
                    continue;
                var sourcePoint = value.SourcePosition;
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
                else if (smallArms) source.Y += (float)style.SmallArms!.FallbackMuzzleHeight;
                if (!reliefProjection) source.Z -= Lift(sourcePoint.Elevation, HoverEndpoints.Source, value.Hover, flightSurface);
                if (projectileLaunch)
                {
                    _firingEffects!.DrawProjectileLaunch(source, direction, style, (float)(age / tickRate), eye);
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
                            contact is null ? ImpactSurface.Suppressed : FiringEffectsView.SurfaceOf(_units, contact));
                        continue;
                    }
                    Beam(source, target, (float)style.BeamWidth, Color(style.Color, 1 - phase));
                }
                _impacts.Add(source, new(0.25f * (1 - phase), 0.05f, 0.25f * (1 - phase)), 0, Color(style.Color, 1 - phase));
            }
            else
            {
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
    private EffectStyle Style(int unit, int mount) => _effects.Weapons[_units.Units[unit].Weapons[mount].Weapon.Id];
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
