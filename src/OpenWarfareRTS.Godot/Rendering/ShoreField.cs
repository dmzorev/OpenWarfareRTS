using System.Numerics;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>One RGBA texel per cell. R is signed distance in [-4, 12] cells (positive in water),
/// G is proximity to a rock face, BA is local flow relative to the authored speed.</summary>
internal sealed class ShoreField
{
    internal byte[] Pixels { get; }
    internal float Level { get; }
    private readonly int _width, _height;
    private readonly float _speed;
    internal float Distance(int cell) => Pixels[cell * 4] * (16f / 255) - 4;
    internal float Rockiness(int cell) => Pixels[cell * 4 + 1] / 255f;

    // Sample the same texel centres as shore.gdshaderinc for hulls and tyre contact.
    internal (float Distance, float Rock) Sample(Vector2 point)
    {
        float u = Math.Max(0, point.X - .5f), v = Math.Max(0, point.Y - .5f);
        int x = (int)u, y = (int)v, right = Math.Min(x + 1, _width - 1);
        float Row(int row, int channel)
        {
            int offset = row * _width;
            float a = Pixels[(offset + x) * 4 + channel];
            return a + (Pixels[(offset + right) * 4 + channel] - a) * (u - x);
        }
        float Sample(int channel)
        {
            float a = Row(y, channel);
            return (a + (Row(Math.Min(y + 1, _height - 1), channel) - a) * (v - y)) / 255;
        }
        return (Sample(0) * 16 - 4, Sample(1));
    }

    // Ignore animated ripples and decorative sandbars so stationary hulls stay still.
    internal float DraftAt(Vector2 point, float shallowWidth, float maximum)
    {
        if (maximum <= 0 || point.X < 0 || point.X >= _width || point.Y < 0 || point.Y >= _height) return 0;
        var (distance, rock) = Sample(point);
        if (distance <= 0) return 0;
        float t = distance * (1 + 1.6f * rock) / shallowWidth;
        if (t >= 1) return maximum;
        // The bank levels off at the waterline and falls away towards the channel.
        // Cap the available depth, so lighter hulls start floating sooner.
        return Math.Min(maximum, t * t * (3 - 2 * t) / (1 - t));
    }

    // Sample the same bank deflection and slowdown as the water shader, in cells/s.
    internal Vector2 CurrentAt(int cell) =>
        (new Vector2(Pixels[cell * 4 + 2], Pixels[cell * 4 + 3]) * (2f / 255) - Vector2.One) * _speed;

    internal Vector2 BankNormal(int cell)
    {
        int x = cell % _width, y = cell / _width;
        float At(int u, int v) => Distance(Math.Clamp(v, 0, _height - 1) * _width + Math.Clamp(u, 0, _width - 1));
        var gradient = new Vector2(At(x + 2, y) - At(x - 2, y), At(x, y + 2) - At(x, y - 2));
        return gradient == Vector2.Zero ? Vector2.Zero : Vector2.Normalize(gradient);
    }

    internal ShoreField(NavigationGrid floor, int water, Vector2 current, float level)
    {
        Level = level;
        _width = floor.Width;
        _height = floor.Height;
        _speed = current.Length();
        Pixels = Bake(floor, water, _speed > 0 ? current / _speed : Vector2.Zero);
    }

    internal static byte[] Bake(NavigationGrid floor, int water, Vector2 current)
    {
        int w = floor.Width, h = floor.Height;
        var shore = new float[floor.CellCount];
        var cliff = new float[floor.CellCount];
        bool Wet(int i) => floor.TerrainAt(i) == water;
        for (int i = 0; i < shore.Length; i++)
        {
            // Seed both sides of each interface. Outside the grid the river remains open.
            bool wet = Wet(i);
            bool edge = i % w > 0 && Wet(i - 1) != wet || i % w + 1 < w && Wet(i + 1) != wet ||
                        i >= w && Wet(i - w) != wet || i + w < shore.Length && Wet(i + w) != wet;
            shore[i] = edge ? .5f : 13;
            cliff[i] = !wet && floor.IsCliff(i) ? 0 : 6;
        }
        Sweep(1);
        Sweep(-1);
        for (int i = 0; i < shore.Length; i++)
            if (!Wet(i)) shore[i] = -shore[i];

        var pixels = new byte[4 * shore.Length];
        for (int y = 0, i = 0; y < h; y++)
        for (int x = 0; x < w; x++, i++)
        {
            // Soften the steps at corners without removing one-cell islands and straits.
            float d = shore[i];
            float mean = (At(x - 1, y) + At(x + 1, y) + At(x, y - 1) + At(x, y + 1)) * .25f;
            float smooth = d + .44f * (mean - d);
            pixels[4 * i] = Pack((smooth + 4) / 16);
            pixels[4 * i + 1] = Pack(1 - cliff[i] / 6);
            // Project the current along the local bank. A wider stencil avoids a
            // quarter turn at every grid step. Slow down in the shallows.
            var flow = current;
            if (d < 8)
            {
                var gradient = new Vector2(At(x + 3, y) - At(x - 3, y), At(x, y + 3) - At(x, y - 3));
                float weight = Math.Clamp(1 - d / 8, 0, 1);
                flow -= gradient * (weight * Vector2.Dot(current, gradient) / Math.Max(1, gradient.LengthSquared()));
                flow *= 1 - .63f * weight * weight;
            }
            pixels[4 * i + 2] = Pack(.5f + .5f * flow.X);
            pixels[4 * i + 3] = Pack(.5f + .5f * flow.Y);
        }
        return pixels;

        float At(int x, int y) => shore[Math.Clamp(y, 0, h - 1) * w + Math.Clamp(x, 0, w - 1)];
        static byte Pack(float v) => (byte)Math.Clamp((int)(v * 255 + .5f), 0, 255);

        // Two chamfer passes with diagonal neighbours, independent of channel width.
        void Sweep(int step)
        {
            for (int i = step > 0 ? 0 : shore.Length - 1; (uint)i < shore.Length; i += step)
            {
                int row = i - step * w;
                int x = i % w;
                if ((uint)(x - step) < w) Relax(i, i - step, 1);
                if ((uint)row >= shore.Length) continue;
                Relax(i, row, 1);
                if (x > 0) Relax(i, row - 1, 1.414214f);
                if (x + 1 < w) Relax(i, row + 1, 1.414214f);
            }
        }

        void Relax(int i, int j, float cost)
        {
            shore[i] = Math.Min(shore[i], shore[j] + cost);
            cliff[i] = Math.Min(cliff[i], cliff[j] + cost);
        }
    }
}
