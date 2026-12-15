using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

/// <summary>Visual routes in continuous cell coordinates, independent of the playable surface.</summary>
[Tool, GlobalClass]
public partial class TerrainRoads : Resource
{
    [Export] public Godot.Collections.Array<Vector2[]> Main { get; set; } = [];
    [Export] public Godot.Collections.Array<Vector2[]> Access { get; set; } = [];
    [Export] public Godot.Collections.Array<Vector2[]> HaulTracks { get; set; } = [];
    [Export] public Godot.Collections.Array<Rect2> Yards { get; set; } = [];
    [Export(PropertyHint.Range, "1,4,0.05")] public float MainWidth { get; set; } = 2.15f;
    [Export(PropertyHint.Range, "1,4,0.05")] public float AccessWidth { get; set; } = 1.48f;
    /// <summary>Tyre centres in cells. Zero keeps the width-derived tracks of existing maps.</summary>
    [Export(PropertyHint.Range, "0,1,0.01")] public float WheelSpacing { get; set; }

    internal RoadMask Bake(NavigationGrid grid)
    {
        var mask = new RoadMask(grid, WheelSpacing);
        foreach (var route in Main) mask.Road(route, MainWidth, main: true);
        foreach (var route in Access) mask.Road(route, AccessWidth);
        foreach (var yard in Yards) mask.Yard(yard.Abs());
        foreach (var route in HaulTracks) mask.Road(route, 2, haul: true);
        return mask;
    }
}

// R is the road cross section, G the wheel tracks, B the gravel apron, A heavy traffic.
// Rasterize each short span locally once. Junctions keep the strongest mark in each channel.
internal sealed class RoadMask
{
    private readonly int _width, _height;
    private readonly float _scale, _cellSize;
    private readonly byte[] _pixels;

    private readonly float _spacing;
    internal float DetailScale { get; }

    internal RoadMask(NavigationGrid grid, float wheelSpacing)
    {
        _spacing = Math.Clamp(wheelSpacing, 0, 1);
        // The original rut, tread and verge sizes were authored for a .90-cell track.
        DetailScale = _spacing > 0 ? Math.Clamp(_spacing / .9f, .55f, 1.1f) : 1;
        _scale = Math.Min(16f, 2048f / Math.Max(grid.Width, grid.Height));
        _width = Math.Clamp(Mathf.CeilToInt(grid.Width * _scale), 1, 2048);
        _height = Math.Clamp(Mathf.CeilToInt(grid.Height * _scale), 1, 2048);
        _cellSize = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        _pixels = new byte[_width * _height * 4];
    }

    internal void Bind(ShaderMaterial material)
    {
        using var image = Image.CreateFromData(_width, _height, false, Image.Format.Rgba8, _pixels);
        material.SetShaderParameter("road_mask", ImageTexture.CreateFromImage(image));
        material.SetShaderParameter("has_roads", true);
    }

    internal (byte Lane, byte Rut, byte Yard, byte Haul) Sample(Vector2 cells)
    {
        var pixel = Pixel(cells);
        int i = (pixel.Y * _width + pixel.X) * 4;
        return (_pixels[i], _pixels[i + 1], _pixels[i + 2], _pixels[i + 3]);
    }

    internal bool Occupied(Vector3 position, bool wide = false)
    {
        var mark = Sample(new Vector2(position.X, position.Z) / _cellSize);
        return mark.Lane > (wide ? 8 : 63) || mark.Yard > (wide ? 8 : 58);
    }

    internal void Road(Vector2[] points, float width, bool haul = false, bool main = false)
    {
        if (points.Length < 2) return;
        float half = Math.Clamp(width, 1, 4) * .5f;
        // Two passes fit on a broad through road. They converge at the entrances
        // to the yards, where the hand-authored truck paths take over.
        float offset = main && half >= _spacing * 1.55f ? _spacing * .71f : 0;
        Vector2 Passes(Vector2 p, float travel)
        {
            if (offset == 0) return Vector2.Zero;
            float end = Math.Min(p.DistanceTo(points[0]), p.DistanceTo(points[^1]));
            float spread = offset * Mathf.SmoothStep(3.2f, 7.5f, end);
            return spread * new Vector2(1 + .14f * MathF.Sin(travel * .69f), -1 + .17f * MathF.Sin(travel * .51f + 2));
        }
        var passes = Vector2.Zero;
        float distance = 0;
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            var before = points[Math.Max(0, i - 2)];
            var after = points[Math.Min(points.Length - 1, i + 1)];
            int count = Math.Clamp(Mathf.CeilToInt(a.DistanceTo(b) * 1.5f), 2, 128);
            var previous = a;
            for (int k = 1; k <= count; k++)
            {
                var point = a.CubicInterpolate(b, before, after, k / (float)count);
                // Taper at turnouts and yard entrances instead of drawing a hard T in the ruts.
                var middle = (previous + point) * .5f;
                float fade = Mathf.SmoothStep(0, 1.65f, Math.Min(middle.DistanceTo(points[0]), middle.DistanceTo(points[^1])));
                float next = distance + previous.DistanceTo(point);
                var nextPasses = Passes(point, next);
                Span(previous, point, half, fade, haul, distance, passes, nextPasses);
                passes = nextPasses;
                distance = next;
                previous = point;
            }
        }
    }

    private void Span(Vector2 a, Vector2 b, float half, float fade, bool haul, float distance,
        Vector2 passes, Vector2 nextPasses)
    {
        var delta = b - a;
        float length = delta.Length();
        if (length < .0001f) return;
        var axis = delta / length;
        float radius = half + .52f;
        float gauge = _spacing > 0 ? _spacing * .5f : Math.Min(.45f, half * .49f);
        float grooveRadius = .205f * DetailScale;
        float dustRadius = .45f * DetailScale;
        bool split = passes != Vector2.Zero || nextPasses != Vector2.Zero;
        float returnWear = split ? .85f + .12f * MathF.Sin(distance * .83f) : 1;
        var start = Pixel(a.Min(b) - Vector2.One * radius);
        var end = Pixel(a.Max(b) + Vector2.One * radius);
        // Project texel centres onto the tangent and normal. Only narrow bands
        // along either wheel track need the second distance calculation.
        float step = 1 / _scale;
        for (int y = start.Y; y <= end.Y; y++)
        {
            float dy = (y + .5f) * step - a.Y;
            int index = (y * _width + start.X) * 4;
            for (int x = start.X; x <= end.X; x++, index += 4)
            {
                float dx = (x + .5f) * step - a.X;
                float along = axis.X * dx + axis.Y * dy;
                float over = along < 0 ? along : along > length ? along - length : 0;
                float lateral = axis.X * dy - axis.Y * dx;
                float across = Math.Abs(lateral);
                float squared = over * over + across * across;
                if (squared >= radius * radius) continue;
                if (haul)
                {
                    // Carry the tread phase around the bend. The broad low values
                    // are scuffed dust, the two narrow peaks are tyre impressions.
                    float d = Math.Abs(across - gauge);
                    if (d > dustRadius || over * over > .04f) continue;
                    float travel = distance + Math.Clamp(along, 0, length);
                    float tread = MathF.Cos((travel + d * .53f) * (Mathf.Tau / (.29f * DetailScale)));
                    float r = MathF.Sqrt(over * over + d * d);
                    float dust = .32f * Math.Max(0, 1 - r / dustRadius);
                    float tyre = (.59f + .25f * tread) * Math.Max(0, 1 - r / (.17f * DetailScale));
                    Mark(index + 3, (dust + tyre) * fade);
                    continue;
                }
                Mark(index, (.36f + (half - MathF.Sqrt(squared)) * .69f) * (.63f + .37f * fade));
                if (Math.Abs(over) > grooveRadius) continue;
                if (split)
                {
                    var lanes = passes.Lerp(nextPasses, Math.Clamp(along / length, 0, 1));
                    Rut(lateral - lanes.X, fade);
                    Rut(lateral - lanes.Y, fade * returnWear);
                }
                else Rut(lateral, fade);

                void Rut(float fromCenter, float wear)
                {
                    float wheel = Math.Abs(fromCenter) - gauge;
                    float groove = over * over + wheel * wheel;
                    if (groove < grooveRadius * grooveRadius)
                        Mark(index + 1, (1 - MathF.Sqrt(groove) / grooveRadius) * wear);
                }
            }
        }
    }

    internal void Yard(Rect2 rect) => PaintYard(rect, _pixels.AsSpan(2), _width, _height, _scale, 4);

    // The static road atlas and the observer's single-channel building layer use the same falloff.
    internal static void PaintYard(Rect2 rect, Span<byte> pixels, int width, int height, float scale, int stride)
    {
        if (!rect.HasArea()) return;
        var start = ((Vector2I)((rect.Position - Vector2.One) * scale)).Max(Vector2I.Zero);
        var end = ((Vector2I)((rect.End + Vector2.One) * scale)).Min(new Vector2I(width - 1, height - 1));
        float radius = Math.Min(.85f, .5f * Math.Min(rect.Size.X, rect.Size.Y));
        var inner = rect.Grow(-radius);
        for (int y = start.Y; y <= end.Y; y++)
        for (int x = start.X; x <= end.X; x++)
        {
            var p = new Vector2(x + .5f, y + .5f) / scale;
            float distance = p.DistanceTo(p.Clamp(inner.Position, inner.End)) - radius;
            ref byte value = ref pixels[(y * width + x) * stride];
            value = Math.Max(value, (byte)(255 * Math.Clamp(.5f - distance, 0, 1)));
        }
    }

    private Vector2I Pixel(Vector2 p) =>
        new(Math.Clamp((int)(p.X * _scale), 0, _width - 1), Math.Clamp((int)(p.Y * _scale), 0, _height - 1));

    private void Mark(int index, float value)
    {
        if (value > 0) _pixels[index] = Math.Max(_pixels[index], (byte)(255 * Math.Min(1, value)));
    }
}
