using System.Buffers.Binary;
using System.Security.Cryptography;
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

    public const string RandomFaction = "random";
    public bool CanSelect(string? id) => Factions.Length > 0 && (id == RandomFaction || Factions.Any(f => f.Id == id));

    public string RollFaction(ulong seed, uint player)
    {
        // Independent of seat traversal, lobby display order and simulation RNG.
        Span<byte> data = stackalloc byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(data, seed);
        BinaryPrimitives.WriteUInt32LittleEndian(data[8..], player);
        if (Factions.Length == 0) throw new InvalidOperationException("No factions are declared.");
        var ids = Factions.Select(f => f.Id).Order(StringComparer.Ordinal).ToArray();
        return ids[BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(data)) % ids.Length];
    }

    public string Product(string? factionId, string unit)
    {
        var faction = Factions.FirstOrDefault(f => f.Id == factionId);
        return faction?.Buildings.GetValueOrDefault(unit) ?? faction?.Units.GetValueOrDefault(unit) ?? unit;
    }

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
    // Keys are the base set and AI profile selected for this map.
    public Dictionary<string, string> StartingSets { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> AiProfiles { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Units { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Requires { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Buildings { get; init; } = new(StringComparer.Ordinal);
}
