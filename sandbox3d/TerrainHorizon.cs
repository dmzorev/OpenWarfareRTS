using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

/// <summary>Local sky obstruction from the visible rock envelope, in cell units.</summary>
internal sealed class TerrainHorizon
{
    internal int Width { get; }
    internal int Height { get; }
    private readonly int _samples;
    private readonly float[] _surface;
    private readonly float _cell;
    private readonly int _stride;

    internal TerrainHorizon(NavigationGrid grid)
    {
        // Odd factors keep every old height texel centre on an exact sample.
        int longest = Math.Max(grid.Width, grid.Height);
        _samples = longest <= 153 ? 5 : longest <= 256 ? 3 : 1;
        Width = grid.Width * _samples;
        Height = grid.Height * _samples;
        _stride = grid.Width;
        _cell = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        _surface = new float[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int cell = y / _samples * grid.Width + x / _samples;
            var rise = grid.SurfaceRiseAt(cell);
            float dx = (x % _samples + .5f) / _samples - .5f;
            float dz = (y % _samples + .5f) / _samples - .5f;
            _surface[y * Width + x] = grid.IsCliff(cell) ? float.NegativeInfinity
                : (grid.SurfaceAt(cell).Elevation + rise.X * dx + rise.Y * dz) / grid.CellSize;
        }
    }

    // Project the same triangles that are sent to the mesh and the pick index.
    // The highest intersection wins regardless of the order of the beds.
    internal void Face(Vector3 a, Vector3 b, Vector3 c, Color tint)
    {
        Vector2 Pixel(Vector3 p) => new Vector2(p.X, p.Z) * (_samples / _cell) - Vector2.One * .5f;
        var origin = Pixel(a);
        var q = Pixel(b);
        var r = Pixel(c);
        var u = q - origin;
        var v = r - origin;
        float area = u.Cross(v);
        if (Math.Abs(area) < 1e-6f) return;
        var min = (Vector2I)origin.Min(q).Min(r).Ceil().Max(Vector2.Zero);
        var max = (Vector2I)origin.Max(q).Max(r).Floor().Min(new Vector2(Width - 1, Height - 1));
        for (int y = min.Y; y <= max.Y; y++)
        for (int x = min.X; x <= max.X; x++)
        {
            var d = new Vector2(x, y) - origin;
            float s = d.Cross(v) / area, t = u.Cross(d) / area;
            if (s < -.0001f || t < -.0001f || s + t > 1.0001f) continue;
            float level = (a.Y + s * (b.Y - a.Y) + t * (c.Y - a.Y)) / _cell;
            int i = y * Width + x;
            _surface[i] = Math.Max(_surface[i], level);
        }
    }

    private readonly record struct Tap(int X, int Y, float Distance, float Weight);

    private Tap[] Ray(Vector2 axis)
    {
        var taps = new List<Tap>();
        foreach (float radius in new[] { .22f, .43f, .78f, 1.25f, 2, 3.1f, 4.65f, 6.5f })
        {
            var p = (axis * (radius * _samples)).Round();
            if (p == Vector2.Zero || taps.Count > 0 && taps[^1].X == p.X && taps[^1].Y == p.Y) continue;
            float distance = p.Length() / _samples;
            taps.Add(new((int)p.X, (int)p.Y, distance, 1 / (1 + distance * .21f)));
        }
        return taps.ToArray();
    }

    internal Vector2[] Bake(Vector3 sun, bool parallel = true)
    {
        var sky = new Tap[16][];
        for (int k = 0; k < sky.Length; k++) sky[k] = Ray(Vector2.FromAngle(Mathf.Tau * k / sky.Length));
        var horizontal = new Vector2(sun.X, sun.Z);
        var light = Ray(horizontal.Normalized());
        float slope = sun.Y / Math.Max(.001f, horizontal.Length());
        var shade = new Vector2[_surface.Length];
        // Workers only read the sealed height field and write disjoint rows.
        // Godot resources are created by the caller after all rows complete.
        if (parallel)
            Parallel.For(0, Height, new ParallelOptions { MaxDegreeOfParallelism = 4 }, Row);
        else
            for (int y = 0; y < Height; y++) Row(y);
        return shade;

        void Row(int y)
        {
            for (int x = 0; x < Width; x++)
            {
                int i = y * Width + x;
                float z = _surface[i] + .045f;
                if (!float.IsFinite(z)) continue;
                float blocked = 0;
                foreach (var ray in sky)
                {
                    float peak = 0;
                    foreach (var tap in ray)
                    {
                        if ((uint)(x + tap.X) >= Width || (uint)(y + tap.Y) >= Height) break;
                        float h = _surface[i + tap.Y * Width + tap.X] - z;
                        if (h <= 0) continue;
                        // Projected solid angle of the highest obstruction in this sector.
                        peak = Math.Max(peak, tap.Weight * h * h / (h * h + tap.Distance * tap.Distance));
                    }
                    blocked += peak;
                }
                float cast = 0;
                foreach (var tap in light)
                {
                    if ((uint)(x + tap.X) >= Width || (uint)(y + tap.Y) >= Height) break;
                    float above = _surface[i + tap.Y * Width + tap.X] - z - slope * tap.Distance;
                    float penumbra = .075f + .18f * tap.Distance;
                    cast = Math.Max(cast, Mathf.SmoothStep(-penumbra, penumbra, above) * tap.Weight);
                }
                shade[i] = new(blocked / sky.Length, cast);
            }
        }
    }

    // Reuse the height lookup. RG retain the interpolated foot and crest.
    // BA contain diffuse occlusion and a soft fallback for shadowless renderers.
    internal byte[] Pack(Vector2[] levels, Vector2[] shade)
    {
        var bytes = new byte[Width * Height * 8];
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(bytes.AsSpan());
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int i = y * Width + x;
            float u = Math.Max(0, (x + .5f) / _samples - .5f), v = Math.Max(0, (y + .5f) / _samples - .5f);
            int l = (int)u, r = Math.Min(l + 1, _stride - 1);
            int a = (int)v * _stride, b = Math.Min(a + _stride, levels.Length - _stride);
            var pair = levels[a + l].Lerp(levels[a + r], u - l).Lerp(
                levels[b + l].Lerp(levels[b + r], u - l), v - (int)v);
            var soft = shade[i];
            if (x > 0 && x + 1 < Width && y > 0 && y + 1 < Height)
                soft = (soft * 2 + shade[i - 1] + shade[i + 1] + shade[i - Width] + shade[i + Width]) / 6;
            pixels[4 * i] = (Half)pair.X;
            pixels[4 * i + 1] = (Half)pair.Y;
            pixels[4 * i + 2] = (Half)soft.X;
            pixels[4 * i + 3] = (Half)soft.Y;
        }
        return bytes;
    }
}
