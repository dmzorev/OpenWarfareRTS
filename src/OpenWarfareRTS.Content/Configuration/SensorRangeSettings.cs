using System.ComponentModel.DataAnnotations;

namespace OpenWarfareRTS.Content;

public enum SensorRangeMode { Hidden, Selected, Always }
public enum SensorRangeOwner { Own = 1, Allies = 2, Neutral = 4, Enemies = 8 }

public sealed class SensorRangeStyleSettings
{
    public string? Label { get; init; }
    public SensorRangeMode Mode { get; init; } = SensorRangeMode.Selected;
    [RegularExpression("^#[0-9a-fA-F]{8}$"), StringLength(9, MinimumLength = 9)]
    public string? Color { get; init; }
    public SensorRangeOwner[] Owners { get; init; } = [SensorRangeOwner.Own, SensorRangeOwner.Allies];
}

public sealed class SensorRangeSettings
{
    public SensorRangeStyleSettings Jam { get; init; } = new();
    public SensorRangeStyleSettings Stealth { get; init; } = new();
    public SensorRangeStyleSettings Radar { get; init; } = new();
    public Dictionary<string, SensorRangeStyleSettings> Types { get; init; } = new(StringComparer.Ordinal);
}

public enum RangeOverlaySource { Fixed, Radar, Detector, Jam, Stealth, DroneEscort, Attack, Guard, Vision, Construction, Repair }

public sealed class RangeOverlaySettings
{
    [MinLength(1)] public string? Type { get; init; }
    public RangeOverlaySource Source { get; init; }
    public int? Radius { get; init; }
    public SensorRangeMode? Mode { get; init; }
    [RegularExpression("^#[0-9a-fA-F]{8}$")] public string? Color { get; init; }
    public SensorRangeOwner[]? Owners { get; init; }

    internal void Validate()
    {
        if (Radius is < 0 or > OpenWarfareRTS.Core.WorldPosition.MaximumExtent || Radius is null && Source == RangeOverlaySource.Fixed)
            throw new ArgumentException("Presentation.Ranges requires a valid Radius or a dynamic Source.");
    }
}
