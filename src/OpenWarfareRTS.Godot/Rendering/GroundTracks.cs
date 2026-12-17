using System.Numerics;
using System.Runtime.InteropServices;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Observer-local wheel paths in render XZ. Index short stretches by position so
/// shading a patch of ground has bounded cost regardless of the total distance travelled.</summary>
internal sealed class GroundTracks
{
    internal const int Width = 512;
    internal const float Lifetime = 14;
    private const int Capacity = 16384;
    private const int Slots = 8;
    private readonly Strip[] _history = new Strip[Capacity];
    private readonly int _columns, _rows;
    private readonly float _bin;
    private int _end;
    private long _frame;
    private uint _viewer;
    private double _time, _uploaded;
    private float _maxStepSquared;
    private bool _changed;

    internal readonly record struct Strip(Vector2 Start, Vector2 End, float Width, float Phase, float Time);
    internal int Count { get; private set; }
    internal Strip Recent(int n) => _history[(_end - 1 - n) & (Capacity - 1)];
    internal int Columns => _columns;
    internal float BinSize => _bin;
    internal int Height { get; }
    internal byte[] Pixels { get; }

    internal struct Path
    {
        internal long Frame;
        internal Vector2 Last, Start, Direction;
        internal float Phase, SprayTravel;
    }

    internal GroundTracks(float width, float depth)
    {
        _bin = Math.Max(1, Math.Max(width, depth) / 192);
        _columns = (int)Math.Ceiling(width / _bin);
        _rows = (int)Math.Ceiling(depth / _bin);
        int texels = _columns * _rows * (Slots / 4) + Capacity * 2;
        Height = (texels + Width - 1) / Width;
        Pixels = new byte[Width * Height * 16];
    }

    internal void Begin(uint viewer, double seconds)
    {
        _frame++;
        // A slow frame can cover several ticks. Permit ordinary travel during catch-up,
        // but never draw a chord through a long skip, teleport or missing observation.
        float dt = (float)(seconds - _time);
        float maxStep = Math.Clamp(4.5f * dt, .65f, 4f);
        _maxStepSquared = maxStep * maxStep;
        if (_viewer != viewer || seconds < _time || dt > 1.5f)
        {
            _frame++; // Break every path, including any still attached to a reused actor.
            if (_viewer != viewer || seconds < _time)
            {
                Count = 0;
                _changed = false;
                _uploaded = double.NegativeInfinity;
            }
        }
        _viewer = viewer;
        _time = seconds;
        while (Count > 0 && seconds - Recent(Count - 1).Time >= Lifetime) Count--;
    }

    // Follow the two contact lines independently, including reversing and pivot turns.
    // Width is positive for track links and negative for tyres.
    internal Vector2 Observe(ref Path path, Vector2 point, float width)
    {
        Vector2 step = point - path.Last;
        if (path.Frame != _frame - 1 || path.Frame == 0 || step.LengthSquared() > _maxStepSquared)
        {
            path = new() { Frame = _frame, Last = point, Start = point };
            return default;
        }
        path.Frame = _frame;
        float length = step.Length();
        if (length < .001f)
        {
            Write(ref path, path.Last, width);
            return default;
        }

        // Keep long straights cheap but split at changes of direction before the chord
        // can cut across the inside of a bend. Carry the pattern through every join.
        var direction = step / length;
        if (path.Start == path.Last || Vector2.Dot(direction, path.Direction) < .976f)
        {
            Write(ref path, path.Last, width);
            path.Direction = direction;
        }
        path.Last = point;
        if (Vector2.DistanceSquared(point, path.Start) >= .42f * .42f)
            Write(ref path, point, width);
        return step;
    }

    private void Write(ref Path path, Vector2 end, float width)
    {
        float distance = Vector2.Distance(path.Start, end);
        if (distance < .035f) return;
        _history[_end] = new(path.Start, end, width, path.Phase, (float)_time);
        _end = (_end + 1) & (Capacity - 1);
        Count = Math.Min(Count + 1, Capacity);
        path.Start = end;
        path.Phase = (path.Phase + distance) % (Math.Abs(width) * .64f);
        _changed = true;
    }

    internal bool Publish()
    {
        if (!_changed || Count == 0 || _time - _uploaded < 1.0 / 20) return false;
        _uploaded = _time;
        _changed = false;
        // Two RGBA texels of indices per bin followed by start/end and pattern data.
        // Texel zero is the sentinel. Newer passes win at heavily travelled crossings.
        var values = MemoryMarshal.Cast<byte, float>(Pixels.AsSpan());
        int offset = _columns * _rows * Slots;
        values[..offset].Clear();
        for (int i = 0; i < Count; i++)
        {
            var s = Recent(i);
            float pad = Math.Abs(s.Width) * .84f;
            var lo = (Vector2.Min(s.Start, s.End) - new Vector2(pad)) / _bin;
            var hi = (Vector2.Max(s.Start, s.End) + new Vector2(pad)) / _bin;
            for (int y = Math.Max(0, (int)lo.Y); y <= Math.Min(_rows - 1, (int)hi.Y); y++)
            for (int x = Math.Max(0, (int)lo.X); x <= Math.Min(_columns - 1, (int)hi.X); x++)
            {
                int slot = (y * _columns + x) * Slots;
                for (int j = slot; j < slot + Slots; j++)
                {
                    if (values[j] != 0) continue;
                    values[j] = offset / 4;
                    break;
                }
            }
            values[offset++] = s.Start.X;
            values[offset++] = s.Start.Y;
            values[offset++] = s.End.X;
            values[offset++] = s.End.Y;
            values[offset++] = s.Width;
            values[offset++] = s.Phase;
            values[offset++] = s.Time;
            values[offset++] = 0;
        }
        return true;
    }
}
