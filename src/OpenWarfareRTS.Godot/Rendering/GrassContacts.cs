using System.Numerics;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>One texel per rooted tuft. Only contacts and recovering stems need updates.
/// Positions, half extents and elevation are in render space (one cell per unit).</summary>
internal sealed class GrassContacts
{
    internal const int Width = 256;
    private readonly Dictionary<(int, int), List<int>> _bins = [];
    private readonly List<(Vector3 Root, byte Tint)> _plants = [];
    private readonly List<int> _active = [];
    private State[] _states = [];
    private uint _viewer;
    private double _time;
    private float _elapsed;
    private bool _dirty;

    private struct State
    {
        public Vector3 Bend, Target;
        public bool Active, Crushed;
    }

    internal int Height => (_plants.Count + Width - 1) / Width;
    internal int Active => _active.Count;
    internal byte[] Pixels { get; private set; } = [];

    private static int Bin(float value) => (int)MathF.Floor(value);

    internal int Add(Vector3 root, byte tint)
    {
        int id = _plants.Count;
        var key = (Bin(root.X), Bin(root.Z));
        if (!_bins.TryGetValue(key, out var ids)) _bins.Add(key, ids = []);
        ids.Add(id);
        _plants.Add((root, tint));
        return id;
    }

    internal void Seal()
    {
        _states = new State[_plants.Count];
        Pixels = new byte[Width * Height * 4];
        for (int i = 0; i < _plants.Count; i++)
        {
            Pixels[i * 4] = Pixels[i * 4 + 1] = 128;
            Pixels[i * 4 + 3] = _plants[i].Tint;
        }
    }

    internal void Begin(uint viewer, double seconds)
    {
        _dirty = false;
        _elapsed = (float)(seconds - _time);
        if (_viewer != viewer || _elapsed < 0 || _elapsed > 3)
        {
            foreach (int i in _active)
            {
                _states[i] = default;
                Pack(i, default);
            }
            _active.Clear();
            _elapsed = .1f;
        }
        _viewer = viewer;
        _time = seconds;
    }

    internal void Observe(Vector3 position, Vector2 forward, Vector2 halfSize, bool walking)
    {
        if (_plants.Count == 0 || forward.LengthSquared() < .0001f) return;
        forward = Vector2.Normalize(forward);
        var right = new Vector2(forward.Y, -forward.X);
        var center = new Vector2(position.X, position.Z);
        // Brush stems ahead of the feet. Wheels/tracks press across the whole chassis.
        if (walking) center += forward * halfSize.Y * .55f;
        float reach = halfSize.Length();
        for (int z = Bin(center.Y - reach); z <= Bin(center.Y + reach); z++)
        for (int x = Bin(center.X - reach); x <= Bin(center.X + reach); x++)
        {
            if (!_bins.TryGetValue((x, z), out var ids)) continue;
            foreach (int i in ids)
            {
                var root = _plants[i].Root;
                if (Math.Abs(root.Y - position.Y) > .36f) continue;
                var delta = new Vector2(root.X, root.Z) - center;
                float side = Vector2.Dot(delta, right) / halfSize.X;
                float along = Vector2.Dot(delta, forward) / halfSize.Y;
                float a = side * side, b = along * along;
                float d = walking ? a + b : a * a + b * b;
                if (d >= 1) continue;
                float weight = 1 - d * d * (3 - 2 * d);
                var push = walking ? right * MathF.CopySign(.78f, side) + .21f * forward :
                    .89f * forward + .36f * side * right;
                var target = new Vector3(push, walking ? .18f : .91f) * weight;
                ref var state = ref _states[i];
                if (target.Z <= state.Target.Z) continue;
                if (!state.Active) _active.Add(i);
                state.Active = true;
                state.Target = target;
            if (!walking) state.Crushed = true;
            }
        }
    }

    internal bool End()
    {
        float press = 1 - MathF.Exp(-34 * _elapsed);
        float release = 1 - MathF.Exp(-1.75f * _elapsed);
        float spring = 1 - MathF.Exp(-5.4f * _elapsed);
        for (int n = _active.Count - 1; n >= 0; n--)
        {
            int i = _active[n];
            ref var state = ref _states[i];
            float rate = state.Target.Z >= state.Bend.Z ? press :
                state.Crushed ? release : spring;
            state.Bend = Vector3.Lerp(state.Bend, state.Target, rate);
            state.Target = default;
            if (state.Bend.LengthSquared() < .00001f)
            {
                state = default;
                _active[n] = _active[^1];
                _active.RemoveAt(_active.Count - 1);
            }
            Pack(i, state.Bend);
        }
        return _dirty;
    }

    private void Pack(int index, Vector3 bend)
    {
        int offset = index * 4;
        byte x = (byte)(128 + MathF.Round(127 * bend.X));
        byte z = (byte)(128 + MathF.Round(127 * bend.Y));
        byte down = (byte)MathF.Round(255 * bend.Z);
        if (Pixels[offset] == x && Pixels[offset + 1] == z && Pixels[offset + 2] == down) return;
        Pixels[offset] = x;
        Pixels[offset + 1] = z;
        Pixels[offset + 2] = down;
        _dirty = true;
    }
}
