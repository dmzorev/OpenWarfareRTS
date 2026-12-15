using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Presentation only. Red tracks exploration, green tracks current sight.</summary>
internal sealed class SoftFogMask
{
    private const double RevealSeconds = 0.16;
    private const double CoverSeconds = 0.30;
    private readonly List<(int Offset, byte Target)> _pending = [];
    private double _revealFraction, _coverFraction;
    internal byte[] Pixels { get; private set; } = [];
    internal bool Animating => _pending.Count != 0;

    // Rebuild the sparse list only on a new simulation frame. A reversal starts at
    // the displayed value, even if the previous transition was still in progress.
    internal void SetTargets(ReadOnlySpan<CellVisibility> states, ReadOnlySpan<byte> strength, bool reset)
    {
        _pending.Clear();
        if (Pixels.Length != states.Length * 2)
        {
            Pixels = new byte[states.Length * 2];
            reset = true;
        }
        if (reset) _revealFraction = _coverFraction = 0;
        for (int i = 0; i < states.Length; i++)
        {
            byte explored = states[i] == CellVisibility.Unknown ? (byte)0 : byte.MaxValue;
            byte visible = strength.IsEmpty ? (states[i] == CellVisibility.Visible ? byte.MaxValue : (byte)0) : strength[i];
            int offset = 2 * i;
            if (reset)
            {
                Pixels[offset] = explored;
                Pixels[offset + 1] = visible;
                continue;
            }
            if (Pixels[offset] != explored) _pending.Add((offset, explored));
            if (Pixels[offset + 1] != visible) _pending.Add((offset + 1, visible));
        }
    }

    internal bool Advance(double seconds)
    {
        if (!Animating || seconds <= 0) return false;
        int reveal = Step(seconds, RevealSeconds, ref _revealFraction);
        int cover = Step(seconds, CoverSeconds, ref _coverFraction);
        bool changed = false;
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var (offset, target) = _pending[i];
            int value = Pixels[offset];
            int next = value < target ? Math.Min(value + reveal, target) : Math.Max(value - cover, target);
            changed |= next != value;
            Pixels[offset] = (byte)next;
            if (next != target) continue;
            _pending[i] = _pending[^1];
            _pending.RemoveAt(_pending.Count - 1);
        }
        return changed;
    }

    // Carry sub-byte motion across render frames so the duration is independent of FPS.
    private static int Step(double seconds, double duration, ref double fraction)
    {
        double amount = Math.Min(seconds / duration, 1) * byte.MaxValue + fraction;
        int step = (int)amount;
        fraction = amount - step;
        return step;
    }
}
