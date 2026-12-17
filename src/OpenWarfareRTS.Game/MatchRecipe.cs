using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Game;

public enum CommandAuthority { Players, LocalSandbox }

/// <summary>Player numbers survive closed seats. Start IDs belong to the map.</summary>
public sealed record Seat
{
    public uint PlayerId { get; }
    public string? StartId { get; }
    public uint Team { get; }
    /// <summary>Optional simulation name, included in the world hash. Defaults to the player colour.</summary>
    public string? WorldName { get; init; }
    public string? FactionId { get; init; }
    public bool IsBot { get; private init; }
    public string? ProfileId { get; private init; }

    private Seat(uint playerId, string? startId, uint team) => (PlayerId, StartId, Team) = (playerId, startId, team);

    public static Seat Human(uint playerId, string startId, uint team = 0)
    {
        ArgumentNullException.ThrowIfNull(startId);
        return new(playerId, startId, team);
    }

    public static Seat Bot(uint playerId, string startId, uint team = 0, string? profileId = null) =>
        Human(playerId, startId, team) with { IsBot = true, ProfileId = profileId };

    public static Seat Closed(uint playerId) => new(playerId, null, 0);
}

public sealed record MatchRequest
{
    /// <summary>One seat per map start. Player numbers begin at one. Defaults to humans with restricted commands.</summary>
    public static MatchRequest ForMap(OpenWarfareRTS.Content.GameMap map, ulong seed, Func<uint, string, Seat>? assign = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        assign ??= (player, start) => Seat.Human(player, start);
        return new() { Seed = seed, Seats = map.Slots.Select((start, i) => assign((uint)i + 1, start)).ToArray() };
    }

    public required ulong Seed { get; init; }
    /// <summary>Select LastHeadquarters for a lobby with a single headquarters type and no manifest victory condition.</summary>
    public string? Headquarters { get; init; }
    public bool HasOpponents => Seats.Where(s => s.StartId != null)
        .Select(s => s.Team == 0 ? (int)s.PlayerId : -(int)s.Team).Distinct().Skip(1).Any();
    public required IReadOnlyList<Seat> Seats { get; init; }
    public int? TickRate { get; init; }
    public int? SpeedPerTick { get; init; }
    public CommandAuthority Authority { get; init; } = CommandAuthority.Players;
    public FogMode? Fog { get; init; }
    public VisionOptions? Vision { get; init; }
}

public sealed record VisionOptions(int FogCellSize = WorldPosition.UnitsPerCell, int FogVisibilityHoldTicks = 0,
    bool TerrainOccludesVision = false, bool TerrainOccludesFog = false, bool DownhillVision = false,
    bool ColoredRadar = false, ContactDisplayStyle RadarStyle = ContactDisplayStyle.BuildingModels);

public sealed record BotRecipe(string ProfileId, string ProfileFingerprint, int PolicyVersion, SkirmishStart Start);
public sealed record ResolvedSeat(uint PlayerId, string? StartId, uint Team, string? WorldName, BotRecipe? Bot = null, FactionRecipe? Faction = null);

/// <summary>Resolved in-memory start. No paths, content providers or mutable world state.</summary>
public sealed partial class MatchRecipe
{
    public IReadOnlyList<MatchRule> Rules { get; }
    public string GameId { get; }
    public string ContentFingerprint { get; }
    public string MapId { get; }
    public string GameplayFingerprint { get; }
    public string EffectiveContentFingerprint { get; }
    public string? StartSetId { get; }
    public string? StartSetFingerprint { get; }
    public ulong Seed { get; }
    public int TickRate { get; }
    public int SpeedPerTick { get; }
    public CommandAuthority Authority { get; }
    public FogMode Fog { get; }
    public VisionOptions Vision { get; }
    public IReadOnlyList<ResolvedSeat> Seats { get; }

    internal MatchRecipe(string gameId, MatchInputs inputs, ulong seed, int tickRate, int speedPerTick,
        CommandAuthority authority, FogMode fog, VisionOptions vision, ResolvedSeat[] seats, MatchRule[] rules)
        : this(gameId, inputs.Compiled.ContentFingerprint, inputs.Map.Id, inputs.Compiled.GameplayFingerprint,
            inputs.Compiled.EffectiveContentFingerprint, inputs.StartSet?.Id, inputs.StartSet?.Fingerprint,
            seed, tickRate, speedPerTick, authority, fog, vision, seats, rules) { }

    private MatchRecipe(string gameId, string content, string map, string gameplay, string effective,
        string? set, string? setFingerprint, ulong seed, int tickRate, int speedPerTick,
        CommandAuthority authority, FogMode fog, VisionOptions vision, ResolvedSeat[] seats, MatchRule[] rules)
    {
        Rules = Array.AsReadOnly(rules);
        GameId = gameId;
        ContentFingerprint = content;
        MapId = map;
        GameplayFingerprint = gameplay;
        EffectiveContentFingerprint = effective;
        StartSetId = set;
        StartSetFingerprint = setFingerprint;
        Seed = seed;
        TickRate = tickRate;
        SpeedPerTick = speedPerTick;
        Authority = authority;
        Fog = fog;
        Vision = vision;
        Seats = Array.AsReadOnly(seats);
    }
}
