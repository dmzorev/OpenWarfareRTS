using System.Numerics;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Seamless linear detail, independent of map area. RG and BA each store
/// premultiplied light and coverage so tiny stones and leaves survive mip filtering.</summary>
internal static class RiverbedPattern
{
    internal const int Size = 768;
    internal const int Cells = 12;

    internal static byte[] Bake(int seed)
    {
        var pixels = new byte[Size * Size * 4];
        uint state = unchecked((uint)seed);
        float Random(float min, float max)
        {
            uint z = unchecked(state += 0x9e3779b9u);
            z = unchecked((z ^ (z >> 16)) * 0x21f0aaadu);
            z = unchecked((z ^ (z >> 15)) * 0x735a2d97u);
            return min + (max - min) * (((z ^ (z >> 15)) >> 8) * (1f / 16777216));
        }
        Vector2 Point() => new(Random(0, Size), Random(0, Size));
        Vector2 Ray()
        {
            float angle = Random(0, MathF.Tau);
            return new(MathF.Cos(angle), MathF.Sin(angle));
        }

        // Each pocket has a large cobble with smaller gravel around its foot.
        for (int i = 0; i < 185; i++)
        {
            var center = Point();
            float radius = Random(5, 16);
            for (int j = 0; j < 11; j++)
            {
                var point = center + Ray() * (j == 0 ? 0 : radius * Random(.88f, 3.2f));
                float a = j == 0 ? radius : radius * Random(.13f, .52f);
                float b = a * Random(.48f, .93f);
                float tint = Random(.58f, 1);
                var axis = Ray();
                int reach = (int)MathF.Ceiling(1.58f * a);
                for (int y = (int)point.Y - reach; y <= point.Y + reach; y++)
                for (int x = (int)point.X - reach; x <= point.X + reach; x++)
                {
                    var p = new Vector2(x, y) - point;
                    float u = Vector2.Dot(p, axis) / a;
                    float v = (p.X * axis.Y - p.Y * axis.X) / b;
                    float r = u * u + v * v + .18f * u * v * (u - v);
                    if (Math.Abs(u) > 1.4f || Math.Abs(v) > 1.4f || r > 1.68f) continue;
                    float light = .12f + .58f * MathF.Sqrt(Math.Max(0, 1 - r)) - (.23f * p.X + .31f * p.Y) / a;
                    if (r > 1) light = .045f;
                    Stamp(x, y, 0, tint * light, Math.Min(1, (1.68f - r) * 1.32f));
                }
            }
        }

        // Tapered, curved ribbons. Local +Y is the downstream direction.
        for (int i = 0; i < 315; i++)
        {
            var root = Point();
            float size = Random(.52f, 1.22f);
            float lean = Random(.08f, .69f);
            for (int j = 0; j < 12; j++)
            {
                var axis = Ray();
                var side = new Vector2(-axis.Y, axis.X);
                float length = size * Random(12, 31);
                float width = size * Random(1.15f, 2.85f);
                float curve = Random(-.48f, .48f);
                float light = Random(.5f, 1);
                int steps = (int)(length * 2);
                for (int k = 0; k <= steps; k++)
                {
                    float t = (float)k / steps;
                    var point = root + length * t * (axis + side * (curve * (1 - t)) + Vector2.UnitY * (t * lean));
                    float half = .26f + width * (1 - t) * (2.6f * t + .42f);
                    for (int y = (int)(point.Y - half); y <= point.Y + half; y++)
                    for (int x = (int)(point.X - half); x <= point.X + half; x++)
                    {
                        float r = Vector2.DistanceSquared(point, new(x, y)) / (half * half);
                        if (r > 1) continue;
                        Stamp(x, y, 2, light * (.17f + .95f * t) * (1 - .45f * r), Math.Min(1, (1 - r) * 2));
                    }
                }
            }
        }
        return pixels;

        void Stamp(int x, int y, int channel, float light, float coverage)
        {
            int offset = (((y + Size) % Size) * Size + (x + Size) % Size) * 4 + channel;
            byte shade = (byte)(255 * coverage * Math.Clamp(light, 0, 1));
            pixels[offset] = Math.Max(pixels[offset], shade);
            pixels[offset + 1] = Math.Max(pixels[offset + 1], (byte)(255 * coverage));
        }
    }
}
