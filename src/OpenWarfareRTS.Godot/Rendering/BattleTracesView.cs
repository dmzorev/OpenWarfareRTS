using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class BattleTracesView
{
    private readonly record struct Pending(long Tick, WorldPosition Point, ImpactAftermathStyle Style, float Angle);
    private readonly record struct Trace(int Cell, long Tick, WorldPosition Point, ImpactAftermathStyle Style,
        Basis Surface, float MarkSize, Vector3 Drift, Color Dust);

    private readonly UnitCatalog _catalog;
    private readonly int _water;
    private readonly Trace?[] _traces;
    private readonly Dictionary<int, int> _byCell;
    private readonly List<Pending> _pending = [];
    private readonly ColoredMeshBatch _scorches = new(new QuadMesh { Size = Vector2.One }, "ScorchMarks", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;

            float grain(vec2 p) {
                return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
            }

            float noise(vec2 p) {
                vec2 cell = floor(p);
                vec2 f = smoothstep(vec2(0.0), vec2(1.0), fract(p));
                return mix(mix(grain(cell), grain(cell + vec2(1.0, 0.0)), f.x),
                           mix(grain(cell + vec2(0.0, 1.0)), grain(cell + vec2(1.0, 1.0)), f.x), f.y);
            }

            void fragment() {
                vec2 p = (UV - vec2(0.5)) * 2.0;
                float flecks = noise(p * 12.0);
                float radius = length(p * vec2(1.05, 1.23)) + 0.20 * (noise(p * 4.0) - 0.5);
                float soot = 1.0 - smoothstep(0.32, 0.75, radius);
                float fringe = (1.0 - smoothstep(0.53, 0.96, radius)) * flecks * 0.17;
                ALBEDO = COLOR.rgb * (0.7 + 0.65 * flecks);
                ALPHA = COLOR.a * min(1.0, soot * (0.62 + 0.38 * smoothstep(0.16, 0.78, flecks)) + fringe);
            }
            """ }
    });
    private readonly ColoredMeshBatch _dust = BattleDamageView.NewPuffs("SettlingDust");
    private int _nextSlot;
    private long _tick = -1;

    internal Node3D Node { get; } = new() { Name = "BattleTraces", TopLevel = true };

    internal BattleTracesView(UnitCatalog catalog, int capacity)
    {
        _catalog = catalog;
        _water = catalog.Locomotion?.Terrains.ToList().IndexOf("water") ?? -1;
        _traces = new Trace?[capacity];
        _byCell = new(capacity);
        _scorches.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        _dust.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        Node.AddChild(_scorches.Node);
        Node.AddChild(_dust.Node);
    }

    internal void Accept(in WorldEvent value, EffectStyle style)
    {
        if (value.Kind != WorldEventKind.ProjectileImpact || value.Impact is not { Airborne: false } contact ||
            style.BubbleTrail || style.ImpactAftermath is not { } aftermath ||
            aftermath is { ScorchSeconds: 0, DustSeconds: 0 } || _pending.Count >= _traces.Length) return;
        uint seed = unchecked((uint)(value.ProjectileId * 67 + value.Tick * 131 + contact.Position.X * 7L + contact.Position.Y * 19L));
        float angle = (seed % 1021) * (Mathf.Tau / 1021);
        _pending.Add(new(value.Tick, contact.Position, aftermath, angle));
    }

    internal void Clear()
    {
        _pending.Clear();
        ResetTraces();
        _tick = -1;
        _scorches.Clear();
        _dust.Clear();
        _scorches.Publish();
        _dust.Publish();
    }

    internal void Apply(NavigationGrid? grid, FrameExchange.FrameLease? observation, long tick, float alpha, int tickRate, Vector3 cameraBack)
    {
        if (tick < _tick) ResetTraces();
        _tick = tick;
        double time = tick + (double)alpha;
        int write = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            var pending = _pending[i];
            if (pending.Tick > time) { _pending[write++] = pending; continue; }
            if (grid is not null && FiringEffectsView.Visible(observation, pending.Point) &&
                (time - pending.Tick) / tickRate < Math.Max(pending.Style.ScorchSeconds, pending.Style.DustSeconds))
                Stamp(grid, pending);
        }
        if (write < _pending.Count) _pending.RemoveRange(write, _pending.Count - write);

        _scorches.Clear();
        _dust.Clear();
        var screen = FiringEffectsView.Billboard(cameraBack, Vector3.Right);
        for (int i = 0; i < _traces.Length; i++)
        {
            if (_traces[i] is not { } trace) continue;
            float age = (float)((time - trace.Tick) / tickRate);
            if (age >= Math.Max(trace.Style.ScorchSeconds, trace.Style.DustSeconds))
            {
                _byCell.Remove(trace.Cell);
                _traces[i] = null;
                continue;
            }
            if (!FiringEffectsView.Visible(observation, trace.Point)) continue;
            var center = Display(trace.Point);
            if (trace.MarkSize > 0 && age < trace.Style.ScorchSeconds)
            {
                float fade = 1 - Mathf.SmoothStep(0.46f, 1, (float)(age / trace.Style.ScorchSeconds));
                _scorches.Add(center + trace.Surface.Z * 0.018f, new(trace.MarkSize, trace.MarkSize, 1),
                    trace.Surface, new(0.073f, 0.049f, 0.034f, 0.80f * fade));
            }
            if (age < trace.Style.DustSeconds) DrawDust(trace, (float)(age / trace.Style.DustSeconds), center, screen);
        }
        _scorches.Publish();
        _dust.Publish();
    }

    private void Stamp(NavigationGrid grid, in Pending pending)
    {
        var point = pending.Point;
        int cellSize = grid.CellSize;
        if ((uint)point.X >= (long)grid.Width * cellSize || (uint)point.Y >= (long)grid.Height * cellSize ||
            grid.TerrainAt(point) == _water) return;
        int cell = grid.CellAt(point);
        if (grid.IsCliff(cell)) return;
        int height = grid.SurfaceElevationAt(point);
        long clearance = (long)point.Elevation - height;
        if (clearance < -WorldPosition.UnitsPerCell / 8 || clearance > WorldPosition.UnitsPerCell * 5 / 8) return;

        var rise = grid.SurfaceRiseAt(cell);
        var normal = new Vector3(-rise.X, cellSize, -rise.Y).Normalized();
        var drift = new Vector3(MathF.Cos(pending.Angle), 0, MathF.Sin(pending.Angle));
        var tangent = drift.Slide(normal).Normalized();
        var surface = new Basis(tangent, normal.Cross(tangent), normal);
        float size = pending.Style.ScorchSeconds > 0 ? FitMark(grid, point, height, rise, (float)pending.Style.Size) : 0;
        if (size == 0 && pending.Style.DustSeconds == 0) return;

        var dust = FiringEffectsView.SurfaceOf(_catalog, new(point, Terrain: grid.TerrainAt(point))) switch
        {
            ImpactSurface.Stone => new Color(0.67f, 0.63f, 0.58f, 0.41f),
            ImpactSurface.Mud => new Color(0.48f, 0.39f, 0.31f, 0.29f),
            _ => new Color(0.75f, 0.65f, 0.50f, 0.51f)
        };
        if (!_byCell.TryGetValue(cell, out int slot))
        {
            slot = _nextSlot;
            _nextSlot = (_nextSlot + 1) % _traces.Length;
            if (_traces[slot] is { } previous) _byCell.Remove(previous.Cell);
            _byCell.Add(cell, slot);
        }
        _traces[slot] = new(cell, pending.Tick, point with { Elevation = height }, pending.Style, surface, size, drift, dust);
    }

    private float FitMark(NavigationGrid grid, WorldPosition point, int height, SurfaceRise rise, float size)
    {
        // Keep the entire stamp on one plane, clear of cliff edges, banks and map borders.
        for (int i = 0; i < 3; i++, size *= 0.58f)
            if (Fits(size)) return size;
        return 0;

        bool Fits(float diameter)
        {
            int reach = Mathf.CeilToInt(diameter * 0.71f * WorldPosition.UnitsPerCell);
            int cellSize = grid.CellSize;
            long right = (long)point.X + reach, bottom = (long)point.Y + reach;
            if (point.X < reach || point.Y < reach || right >= (long)grid.Width * cellSize ||
                bottom >= (long)grid.Height * cellSize) return false;
            for (int y = (point.Y - reach) / cellSize; y <= bottom / cellSize; y++)
                for (int x = (point.X - reach) / cellSize; x <= right / cellSize; x++)
                {
                    int cell = y * grid.Width + x;
                    if (grid.IsCliff(cell) || grid.TerrainAt(cell) == _water || grid.TerrainAt(cell, upper: true) == _water ||
                        grid.SurfaceRiseAt(cell) != rise ||
                        Math.Abs((long)grid.SurfaceElevationAt(cell, point.X, point.Y) - height) > 3) return false;
                }
            return true;
        }
    }

    private void DrawDust(in Trace trace, float phase, Vector3 center, Basis screen)
    {
        float size = (float)trace.Style.Size;
        float lift = phase * (1 - 0.58f * phase);
        float fade = 1 - phase;
        var tint = trace.Dust with { A = trace.Dust.A * Mathf.SmoothStep(0, 0.24f, phase) * fade * fade };
        var side = trace.Drift.Cross(Vector3.Up);
        center += trace.Drift * (phase * size * 0.52f) + Vector3.Up * (0.14f + size * lift * 0.56f);
        float spread = (0.17f + phase * 0.44f) * size;
        float cloud = (0.63f + phase * 0.78f) * size;
        _dust.Add(center + side * spread, new(cloud, cloud * 0.57f, 1), screen, tint);
        _dust.Add(center - side * spread * 0.76f, new(cloud * 0.84f, cloud * 0.52f, 1), screen, tint with { A = tint.A * 0.74f });
        if (size > 1.3f)
            _dust.Add(center + trace.Drift * spread * 0.72f, new(cloud * 0.9f, cloud * 0.48f, 1), screen, tint with { A = tint.A * 0.67f });
    }

    private void ResetTraces()
    {
        Array.Clear(_traces);
        _byCell.Clear();
        _nextSlot = 0;
    }

    private static Vector3 Display(WorldPosition position) =>
        new Vector3(position.X, position.Elevation, position.Y) / WorldPosition.UnitsPerCell;
}
