using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class BattleDamageView
{
    internal readonly record struct Wreck(EntityId Entity, int UnitType, uint Owner, WorldPosition Position,
        FacingDirection Facing, bool Falling, float Bank, float Nose, float RotorAngle)
    {
        public bool InWater { get; init; }
        public bool UnderBridge { get; init; }
        public float SinkDepth { get; init; }
        public float Opacity { get; init; } = 1;
    }

    private enum Profile { None, Vehicle, Amphibian, Ship, Rotorcraft, FixedWing, Drone }
    private readonly record struct FlightPath(WorldPosition Destination, float Duration, float Contact)
    {
        public float Touchdown => Duration * Contact;
    }
    private readonly record struct Death(WorldEvent Event, FlightPath? Flight = null);

    private const int WreckBudget = 96, PuffBudget = 768;
    private const float WreckSeconds = 16;
    private const float FallTimeScale = 1.24f;
    private static readonly Basis SurfaceQuad = new(Vector3.Right, Vector3.Forward, Vector3.Up);
    private readonly UnitCatalog _catalog;
    private readonly Profile[] _profiles;
    private readonly int _water;
    private readonly Dictionary<EntityId, WorldEvent> _hits = [];
    private readonly List<Death> _deaths = [];
    private readonly Dictionary<EntityId, Wreck> _wrecks = [];
    private readonly List<EntityId> _expiredHits = [];
    private readonly HashSet<EntityId> _spentSources = [];
    private readonly ColoredMeshBatch _puffs = NewPuffs();
    private readonly ColoredMeshBatch _ripples = NewRipples();
    private double _time;
    private long _spentTick = -1;
    private int _tickRate = 25, _puffCount;
    public MultiMeshInstance3D Node => _puffs.Node;
    public IReadOnlyDictionary<EntityId, Wreck> Wrecks => _wrecks;

    public BattleDamageView(UnitCatalog catalog)
    {
        _catalog = catalog;
        _profiles = catalog.Units.Select(Classify).ToArray();
        _water = catalog.Locomotion?.Terrains.ToList().IndexOf("water") ?? -1;
        Node.AddChild(_ripples.Node);
    }

    public bool Supports(int unitType) => (uint)unitType < (uint)_profiles.Length && _profiles[unitType] != Profile.None;

    private static Profile Classify(UnitDefinition unit)
    {
        if (unit.Flight is { } flight)
        {
            if (flight.Categories.Names.Contains("drone", StringComparer.Ordinal)) return Profile.Drone;
            return flight.Mode == FlightMode.ForwardFlight ? Profile.FixedWing : Profile.Rotorcraft;
        }
        if (unit.Footprint is not null || unit.TerrainSeeker is not null) return Profile.None;
        var locomotor = unit.Locomotor.Id;
        if (locomotor == "infantry") return Profile.None;
        if (unit.Movable && locomotor.StartsWith("naval", StringComparison.Ordinal)) return Profile.Ship;
        if (unit.Movable && locomotor.StartsWith("amphibious", StringComparison.Ordinal)) return Profile.Amphibian;
        return locomotor is "vehicle" or "tracked" or "tracked-tank" ||
            (unit.Movable && unit.Passenger?.Type != "infantry" && unit.Armor is "Mechanical" or "Light") ? Profile.Vehicle : Profile.None;
    }

    public void Clear()
    {
        _hits.Clear();
        _spentSources.Clear();
        _spentTick = -1;
        ClearWrecks();
        _puffs.Clear();
        _puffs.Publish();
        _ripples.Clear();
        _ripples.Publish();
        _time = 0;
    }

    public void ClearWrecks()
    {
        _deaths.Clear();
        _wrecks.Clear();
    }

    public void Accept(WorldEvent value)
    {
        if (!Supports(value.UnitType)) return;
        if (_spentTick != value.Tick) { _spentTick = value.Tick; _spentSources.Clear(); }
        if (value.Kind == WorldEventKind.ProjectileImpact)
        {
            var mounts = _catalog.Units[value.UnitType].Weapons;
            if ((uint)value.Mount < (uint)mounts.Count && mounts[value.Mount].Weapon.ConsumesSource)
                _spentSources.Add(value.Entity);
            return;
        }
        if (value.Kind == WorldEventKind.Damaged)
        {
            _hits[value.Entity] = value;
            return;
        }
        if (value.Kind != WorldEventKind.Destroyed) return;
        _hits.Remove(value.Entity);
        if (_spentSources.Contains(value.Entity)) return;
        if (_deaths.Count == WreckBudget) _deaths.RemoveAt(0);
        _deaths.Add(new(value));
    }

    public float HitPulse(EntityId id)
    {
        if (!_hits.TryGetValue(id, out var hit)) return 0;
        float age = Seconds(hit.Tick);
        return age is >= 0 and < 0.21f ? (1 - age / 0.21f) * Math.Clamp(hit.Amount / 35f, 0.22f, 1) : 0;
    }

    public void Apply(FrameExchange.FrameLease frame, float alpha, Vector3 cameraBack)
    {
        if (frame.Tick + (double)alpha < _time - 1) { _hits.Clear(); _deaths.Clear(); }
        _time = frame.Tick + (double)alpha;
        _tickRate = frame.TickRate;
        _wrecks.Clear();
        _puffs.Clear();
        _ripples.Clear();
        _puffCount = 0;
        var basis = Basis.LookingAt(-cameraBack.Normalized(), MathF.Abs(cameraBack.Y) > 0.98f ? Vector3.Back : Vector3.Up);

        _expiredHits.Clear();
        foreach (var (id, hit) in _hits)
            if (Seconds(hit.Tick) >= 0.21f) _expiredHits.Add(id);
        foreach (var id in _expiredHits) _hits.Remove(id);

        foreach (var actor in frame.Poses)
        {
            if (_puffCount >= PuffBudget || actor.Carrier != default || actor.Health <= 0 ||
                !Supports(actor.UnitType) || 2L * actor.Health > _catalog.Units[actor.UnitType].MaxHealth) continue;
            if (actor.Submergence.Depth >= 0.75f) continue;
            var point = Display(actor.Previous).Lerp(Display(actor.Current), alpha) + Vector3.Up * (actor.Flight.Airborne ? 0.8f : 1.12f);
            Smoke(point, basis, actor.Id, 0.83f);
        }

        int write = 0;
        for (int read = 0; read < _deaths.Count; read++)
        {
            var entry = _deaths[read];
            var death = entry.Event;
            float age = Seconds(death.Tick);
            if (age < 0) { _deaths[write++] = entry; continue; }

            var profile = _profiles[death.UnitType];
            var grid = death.Destruction is { UnderBridge: true } ? frame.BaseGrid ?? frame.Grid : frame.Grid;
            if (entry.Flight is null && death.Destruction is { } motion)
            {
                if (motion.DropToElevation is int elevation)
                {
                    float height = (death.Position.Elevation - elevation) / (float)WorldPosition.UnitsPerCell;
                    entry = entry with { Flight = new(death.Position with { Elevation = elevation }, Math.Clamp(0.37f * MathF.Sqrt(height), 0.3f, 1.15f), 1) };
                }
                else if (motion.Airborne)
                    entry = entry with { Flight = TraceFall(grid, death, profile) };
            }

            var flight = entry.Flight;
            float touchdown = flight?.Touchdown ?? 0;
            bool falling = flight.HasValue && age < touchdown;
            var point = flight is { } path ? FallingPosition(death, path, Math.Min(path.Contact, age / path.Duration)) : death.Position;
            bool deckDrop = death.Destruction?.DropToElevation is not null;
            if (flight.HasValue && !falling && !deckDrop) point = point with { Elevation = Ground(grid, point) };

            bool wet = !falling && _water >= 0 && (flight.HasValue && !deckDrop
                ? grid?.TerrainAt(point) : death.Destruction?.SupportTerrain) == _water;
            float aftermath = age - touchdown;
            float sinkTime = profile switch { Profile.Ship => 5.2f, Profile.Amphibian => 3.2f, _ => 2.45f };
            if (aftermath >= (wet ? sinkTime + 1.1f : WreckSeconds)) continue;
            _deaths[write++] = entry;
            if (!FiringEffectsView.Visible(frame, point)) continue;

            var facing = death.Destruction?.Facing ?? FacingDirection.FromQuarterTurns(death.QuarterTurns);
            float side = death.Entity.Value % 2 == 0 ? 1 : -1;
            float t = flight is { } airborne ? Math.Min(airborne.Contact, age / airborne.Duration) : 0;
            float tilt = Mathf.SmoothStep(0, 1, t);
            float settle = falling ? 0 : Mathf.SmoothStep(0, 0.5f, aftermath);
            float bank = 0, nose = 0, rotorAngle = 0;
            if (flight is { } timed && t > 0)
            {
                float turn = profile switch
                {
                    Profile.FixedWing => 0.56f * t * t,
                    Profile.Drone => Mathf.Tau * 0.72f * t,
                    Profile.Rotorcraft => Mathf.Tau * 1.125f * t * (0.36f + 0.64f * t),
                    _ => 0.35f * t
                };
                facing = Turn(facing, side * turn);
                bank = side * tilt * Mathf.Lerp(profile == Profile.FixedWing ? 0.90f : 0.62f, 0.22f, settle);
                nose = tilt * Mathf.Lerp(profile == Profile.FixedWing ? 0.63f : 0.38f, 0.11f, settle);
                float spinTime = Math.Min(age, timed.Touchdown);
                rotorAngle = ((float)(death.Tick % 500) / _tickRate +
                    spinTime * (1 - 0.5f * spinTime / timed.Duration)) * 38;
            }

            if (wet)
            {
                float sink = Math.Clamp(aftermath / sinkTime, 0, 1);
                float submergence = death.Destruction?.Submergence ?? 0;
                float depth = submergence * 0.65f + (0.25f * sink + 0.75f * sink * sink) * (profile == Profile.Ship ? 2.35f : 1.48f);
                if (sink < 1 && submergence < 0.75f)
                    AddWreck(bank + side * sink * 0.47f, nose + sink * 0.28f, inWater: true, depth,
                        1 - Mathf.SmoothStep(0.65f, 1, sink));
                WaterAftermath(Display(point), basis, aftermath, sinkTime, profile == Profile.Ship, submergence >= 0.75f);
                continue;
            }

            AddWreck(bank, nose);
            if (falling && flight is { } trace)
            {
                for (int i = 0; i < 6; i++)
                {
                    float sample = age - i * 0.125f;
                    if (sample < 0) break;
                    var trail = FallingPosition(death, trace, Math.Min(trace.Contact, sample / trace.Duration));
                    if (!FiringEffectsView.Visible(frame, trail)) continue;
                    Puff(Display(trail) + Vector3.Up * (0.25f + i * 0.065f),
                        basis, (profile == Profile.Drone ? 0.68f : 1) * (0.34f + i * 0.14f),
                        new(0.21f, 0.19f, 0.18f, 0.67f - i * 0.085f));
                }
                if (FiringEffectsView.Visible(frame, death.Position))
                    Burst(Display(death.Position) + Vector3.Up * 0.3f, basis, age, 0.62f);
                continue;
            }

            float burst = profile == Profile.Drone ? 0.7f : flight.HasValue ? 1.75f : 1.5f;
            Burst(Display(point) + Vector3.Up * 0.98f, basis, aftermath, burst);
            if (aftermath < 8)
                Smoke(Display(point) + Vector3.Up * 0.96f, basis, death.Entity, Math.Min(1, (8 - aftermath) / 3));

            void AddWreck(float roll, float pitch, bool inWater = false, float depth = 0, float opacity = 1) =>
                _wrecks[death.Entity] = new(death.Entity, death.UnitType, death.Owner, point, facing, falling, roll, pitch, rotorAngle)
                { InWater = inWater, UnderBridge = death.Destruction?.UnderBridge == true, SinkDepth = depth, Opacity = opacity };
        }
        if (write < _deaths.Count) _deaths.RemoveRange(write, _deaths.Count - write);
        _puffs.Publish();
        _ripples.Publish();
    }

    private float Seconds(long tick) => (float)((_time - tick) / _tickRate);

    private FlightPath TraceFall(NavigationGrid? grid, WorldEvent death, Profile profile)
    {
        float height = MathF.Sqrt(Math.Max(0, (death.Position.Elevation - Ground(grid, death.Position)) / 1024f));
        float duration = profile switch
        {
            Profile.FixedWing => Math.Clamp(0.9f + 0.43f * height, 1.2f, 2.8f),
            Profile.Drone => Math.Clamp(0.5f + 0.23f * height, 0.6f, 1.25f),
            _ => FallTimeScale * Math.Clamp(0.7f + 0.34f * height, 0.75f, 1.65f)
        };
        var motion = death.Destruction!.Value;
        float limit = profile == Profile.FixedWing ? 9200 : profile == Profile.Drone ? 2500 : 3700;
        float drift = (profile is Profile.FixedWing or Profile.Drone ? duration * 0.95f : duration / FallTimeScale * 0.72f) * _tickRate;
        var velocity = new Vector2(death.Position.X - (long)motion.Previous.X, death.Position.Y - (long)motion.Previous.Y);
        if (profile == Profile.FixedWing && velocity == Vector2.Zero && _catalog.Units[death.UnitType].Flight is { } airframe)
            velocity = new Vector2(motion.Facing.X, motion.Facing.Y).Normalized() * airframe.MinimumSpeed;
        int x = death.Position.X + (int)Math.Clamp(velocity.X * drift, -limit, limit);
        int y = death.Position.Y + (int)Math.Clamp(velocity.Y * drift, -limit, limit);
        if (grid is not null)
        {
            x = Math.Clamp(x, 0, grid.Width * grid.CellSize - 1);
            y = Math.Clamp(y, 0, grid.Height * grid.CellSize - 1);
        }
        var end = new WorldPosition(x, y);
        var path = new FlightPath(end with { Elevation = Ground(grid, end) }, duration, 1);

        // Find the first terrain contact once, including an uphill slope or bridge along the glide.
        const int probes = 36;
        for (int i = 1; i < probes; i++)
        {
            float high = i / (float)probes;
            if (!TouchesGround(high)) continue;
            float low = (i - 1) / (float)probes;
            for (int step = 0; step < 7; step++)
            {
                float middle = (low + high) / 2;
                if (TouchesGround(middle)) high = middle; else low = middle;
            }
            return path with { Contact = high };
        }
        return path;

        bool TouchesGround(float time)
        {
            var point = FallingPosition(death, path, time);
            return point.Elevation <= Ground(grid, point);
        }
    }

    private static WorldPosition FallingPosition(WorldEvent death, FlightPath path, float t)
    {
        float travel = t * (1 - 0.12f * t) / 0.88f;
        return new((int)Mathf.Lerp(death.Position.X, path.Destination.X, travel),
            (int)Mathf.Lerp(death.Position.Y, path.Destination.Y, travel),
            (int)Mathf.Lerp(death.Position.Elevation, path.Destination.Elevation, t * t));
    }

    private static FacingDirection Turn(FacingDirection from, float radians)
    {
        float yaw = Mathf.Atan2(from.X, from.Y) + radians;
        return new(Mathf.RoundToInt(Mathf.Sin(yaw) * 1024), Mathf.RoundToInt(Mathf.Cos(yaw) * 1024));
    }

    private void WaterAftermath(Vector3 point, Basis basis, float age, float sinkTime, bool ship, bool submerged)
    {
        float scale = ship ? 1.45f : 0.95f;
        float ripple = (age / 1.35f) % 1;
        float width = scale * (0.55f + ripple * 2.6f);
        _ripples.Add(point + Vector3.Up * 0.035f, new(width, width, 1), SurfaceQuad,
            new(0.65f, 0.85f, 0.92f, (1 - ripple) * (1 - age / (sinkTime + 1.1f)) * 0.85f));
        if (age < 0.55f && !submerged)
            Puff(point + Vector3.Up * (0.25f + age), basis, scale * (0.7f + age), new(0.75f, 0.9f, 0.95f, 0.8f * (1 - age / 0.55f)));
        for (int i = 0; i < 3; i++)
        {
            float phase = (age * 1.3f + i / 3f) % 1;
            var bubble = point + new Vector3((i - 1) * scale * 0.26f, 0.03f + 0.23f * phase, phase * scale * 0.24f);
            Puff(bubble, basis, scale * (0.12f + phase * 0.19f),
                new(0.62f, 0.84f, 0.91f, 0.65f * (1 - phase) * Math.Clamp(sinkTime - age + 1, 0, 1)));
        }
    }

    private static int Ground(NavigationGrid? grid, WorldPosition p) => grid?.SurfaceElevationAt(p) ?? 0;
    private static Vector3 Display(WorldPosition p) => new Vector3(p.X, p.Elevation, p.Y) / WorldPosition.UnitsPerCell;

    private void Smoke(Vector3 point, Basis basis, EntityId id, float opacity)
    {
        for (int i = 0; i < 3; i++)
        {
            float t = (float)((_time / _tickRate * 0.72 + (id.Value % 17) / 17.0 + i / 3.0) % 1);
            Puff(point + new Vector3(0.43f * t, 1.39f * t, 0.21f * t), basis, 0.43f + 0.83f * t,
                new(0.32f, 0.30f, 0.28f, opacity * 0.77f * (1 - t)));
        }
    }

    private void Burst(Vector3 point, Basis basis, float age, float scale)
    {
        if (age < 0.27f)
            Puff(point, basis, scale * (0.8f + age * 3), new(1, 0.43f + 0.5f * (1 - age / 0.27f), 0.19f, 1 - age / 0.27f));
        if (age < 0.95f)
        {
            float step = age / 0.95f;
            Puff(point + Vector3.Up * (0.4f * step), basis, scale * (1 + step * 0.9f), new(0.36f, 0.31f, 0.26f, 0.7f * (1 - step)));
        }
    }

    private void Puff(Vector3 point, Basis basis, float size, Color color)
    {
        if (_puffCount >= PuffBudget) return;
        _puffs.Add(point, new(size, size, 1), basis, color);
        _puffCount++;
    }

    private static ColoredMeshBatch NewRipples() => new(new QuadMesh { Size = Vector2.One }, "WreckRipples", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;
            void fragment() {
                float radius = length(UV - vec2(0.5));
                ALBEDO = COLOR.rgb;
                ALPHA = COLOR.a * (1.0 - smoothstep(0.01, 0.044, abs(radius - 0.39)));
            }
            """ }
    });

    private static ColoredMeshBatch NewPuffs() => new(new QuadMesh { Size = Vector2.One }, "BattleDamage", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;
            void fragment() {
                vec2 p = (UV - vec2(0.5)) * 2.0;
                float r = length(p);
                float edge = 0.89 + 0.06 * sin(11.0 * p.x) * cos(13.0 * p.y);
                ALBEDO = COLOR.rgb;
                ALPHA = COLOR.a * (1.0 - smoothstep(0.20, edge, r));
            }
            """ }
    });
}
