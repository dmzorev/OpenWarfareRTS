namespace OpenWarfareRTS.Content;

/// <summary>Presentation only. Distances are in display cells, speeds in cells or radians per second.</summary>
public sealed record ModelBreakaway
{
    public double MinimumStrength { get; init; } = 0.16;
    public double Speed { get; init; } = 2.3;
    public double Lift { get; init; } = 4.2;
    public double Spin { get; init; } = 5.4;
    public double Lifetime { get; init; } = 3.8;
    public double Height { get; init; } = 0.72;
    public int Side { get; init; }
    public bool AirborneOnly { get; init; }
    public double Bank { get; init; }
    public double RotorSilhouette { get; init; }
    public double RotorOffset { get; init; } = 0.6;

    public bool IsValid() =>
        MinimumStrength is >= 0 and <= 0.98 && Speed is >= 0 and <= 10 && Lift is >= 0 and <= 10 &&
        Spin is >= 0 and <= 24 && Lifetime is >= 0.25 and <= 10 && Height is >= 0 and <= 8 && Side is >= -1 and <= 1 &&
        Bank is >= 0 and <= 1.4 && (Bank == 0 || AirborneOnly && Side != 0) &&
        RotorSilhouette is >= 0 and <= 4 && (RotorSilhouette == 0 || AirborneOnly && Side != 0) && RotorOffset is >= 0 and <= 8;
}
