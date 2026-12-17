using System.Numerics;

namespace OpenWarfareRTS.Godot.Rendering;

// One texel per clump, independent of map area. Only visit roots near live wake sections.
// Coordinates and distances here are in cells, including on maps with non-unit cell size.
internal sealed class ShoreWake
{
    internal const int Width = 256;
    private readonly Dictionary<(int, int), List<int>> _bins = [];
    private readonly List<Vector2> _roots = [];
    private readonly List<byte> _pigment = [];
    private readonly List<int> _touched = [];
    private Vector4[] _sum = [];
    internal byte[] Pixels { get; private set; } = [];
    internal int Count => _roots.Count;
    internal int Height => (Count + Width - 1) / Width;
    internal int Active => _touched.Count;

    private static int Bin(float coordinate) => (int)MathF.Floor(coordinate / 2);

    internal int Add(Vector2 root, byte pigment)
    {
        int index = Count;
        var key = (Bin(root.X), Bin(root.Y));
        if (!_bins.TryGetValue(key, out var ids)) _bins.Add(key, ids = []);
        ids.Add(index);
        _roots.Add(root);
        _pigment.Add(pigment);
        return index;
    }

    internal void Seal()
    {
        _sum = new Vector4[Count];
        Pixels = new byte[Width * Height * 4];
        Array.Fill(Pixels, (byte)128);
        for (int i = 0; i < Count; i++) Pixels[i * 4 + 3] = _pigment[i];
    }

    internal void Clear()
    {
        foreach (int i in _touched)
        {
            _sum[i] = default;
            Pixels[i * 4] = Pixels[i * 4 + 1] = Pixels[i * 4 + 2] = 128;
        }
        _touched.Clear();
    }

    internal void Section(Vector2 center, Vector2 tangent, float width, float seconds, float age, float power)
    {
        // A low swell travels ahead of the visible foam. Its trailing trough
        // pulls leaves back towards the track. Use the actual section tangent on turns.
        float front = .63f * width + seconds * .87f;
        float reach = front + .84f;
        var normal = new Vector2(tangent.Y, -tangent.X);
        for (int y = Bin(center.Y - reach); y <= Bin(center.Y + reach); y++)
        for (int x = Bin(center.X - reach); x <= Bin(center.X + reach); x++)
        {
            if (!_bins.TryGetValue((x, y), out var ids)) continue;
            foreach (int i in ids)
            {
                var delta = _roots[i] - center;
                float along = Vector2.Dot(delta, tangent) / .48f;
                if (Math.Abs(along) >= 1) continue;
                float side = Vector2.Dot(delta, normal);
                float distance = Math.Abs(side) - front;
                if (distance is < -1.08f or > .58f) continue;
                float weight = 1 - along * along;
                weight *= weight;
                float crest = Pulse(distance / .58f);
                float trough = Pulse((distance + .62f) / .46f);
                float gain = weight * power * (1 - age * age);
                var push = normal * (Math.Clamp(side * 4, -1, 1) * (crest - .68f * trough));
                if (_sum[i].W == 0) _touched.Add(i);
                _sum[i] += new Vector4(push * gain, (crest - .38f * trough) * gain, weight);
            }
        }

        static float Pulse(float t)
        {
            float value = Math.Max(0, 1 - t * t);
            return value * value;
        }
    }

    internal void Finish()
    {
        foreach (int i in _touched)
        {
            // Bound overlapping sections, including intersecting wakes from several ships.
            var motion = _sum[i] / Math.Max(1, _sum[i].W);
            Pixels[i * 4] = Pack(motion.X);
            Pixels[i * 4 + 1] = Pack(motion.Y);
            Pixels[i * 4 + 2] = Pack(motion.Z);
        }
        static byte Pack(float value) => (byte)MathF.Round(128 + 127 * value);
    }
}
