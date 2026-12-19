namespace OpenWarfareRTS.Core;

/// <summary>One repeating orbit, sampled uniformly in time without a duplicate endpoint.
/// Each tangent is velocity times the sample interval, in 1024 subunits per world unit.</summary>
public sealed class OrbitalTrack
{
    public readonly record struct Sample(WorldPosition Point, WorldPosition Tangent);
    private readonly Sample[] _samples;
    public long PeriodMicroticks { get; }
    private const int One = 1 << 20;

    public OrbitalTrack(long periodMicroticks, ReadOnlySpan<Sample> samples)
    {
        if (periodMicroticks < 1_000_000) throw new ArgumentOutOfRangeException(nameof(periodMicroticks));
        if (samples.Length < 3) throw new ArgumentException("At least three orbit samples required.",nameof(samples));
        PeriodMicroticks = periodMicroticks;
        _samples = samples.ToArray();
    }

    // Derive phase directly from absolute time. A nonintegral tick period never
    // accumulates whole-tick rounding errors, even after many revolutions.
    private long Phase(long tick)
    {
        Int128 elapsed = (Int128)tick*1_000_000 % PeriodMicroticks;
        if (elapsed < 0) elapsed += PeriodMicroticks;
        return (long)(elapsed*_samples.Length*One/PeriodMicroticks);
    }

    public WorldPosition At(long tick) => Evaluate(Phase(tick),1024);
    public WorldPosition SubunitsAt(long tick) => Evaluate(Phase(tick),1);

    // Sample the closed line at exact phase fractions for the tactical chart.
    public WorldPosition SubunitsAtPhase(int part,int total)
    {
        if (total <= 0 || part < 0 || part > total) throw new ArgumentOutOfRangeException();
        return Evaluate((long)((Int128)(part%total)*_samples.Length*One/total),1);
    }

    private WorldPosition Evaluate(long phase,int divisor)
    {
        int i = (int)(phase/One);
        var (p,v) = _samples[i];
        var (q,w) = _samples[(i+1)%_samples.Length];
        long t = phase%One, u = One-t;
        long a = u*u*(u+3*t), b = t*u*u, c = t*t*(t+3*u), d = -u*t*t;
        Int128 denominator = (Int128)One*One*One*divisor;
        int Axis(int x,int dx,int y,int dy)
        {
            Int128 value = (Int128)a*x+(Int128)b*dx+(Int128)c*y+(Int128)d*dy;
            return (int)((value+(value < 0 ? -denominator : denominator)/2)/denominator);
        }
        return new(Axis(p.X,v.X,q.X,w.X),Axis(p.Y,v.Y,q.Y,w.Y),Axis(p.Elevation,v.Elevation,q.Elevation,w.Elevation));
    }

    internal void WriteConfiguration(BinaryWriter writer)
    {
        writer.Write(PeriodMicroticks);
        writer.Write(_samples.Length);
        foreach (var (position,tangent) in _samples)
        {
            Write(position);
            Write(tangent);
        }
        void Write(WorldPosition p) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Elevation); }
    }
}
