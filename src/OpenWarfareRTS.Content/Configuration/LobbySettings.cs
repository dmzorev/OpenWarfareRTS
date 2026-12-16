using System.ComponentModel.DataAnnotations;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Content;

/// <summary>Initial lobby choices. A match records the resolved choices, never references these defaults.</summary>
public sealed class LobbySettings
{
    public FogMode Fog { get; init; } = FogMode.Hidden;
    public bool ColoredRadar { get; init; }
    public bool LocalAi { get; init; } = true;
    [Range(1, 16)] public int InputDelay { get; init; } = 6;
    public string? DefaultFaction { get; init; }
    public FactionSettings[] Factions { get; init; } = [];

    public string Product(string? factionId, string unit) =>
        Factions.FirstOrDefault(f => f.Id == factionId)?.Buildings.GetValueOrDefault(unit) ?? unit;

    public string? FactionFor(int row) => Factions.Length == 0 ? null :
        Factions[(Array.FindIndex(Factions, f => f.Id == DefaultFaction) + row) % Factions.Length].Id;
}

public sealed class FactionSettings
{
    [Required, RegularExpression("^[a-zA-Z0-9._-]{1,64}$")] public string Id { get; init; } = "";
    [Required] public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    // Optional presentation key in the host's palette. Never part of the match recipe.
    public string? DefaultColor { get; init; }
    public Dictionary<string, string> Buildings { get; init; } = new(StringComparer.Ordinal);
}
