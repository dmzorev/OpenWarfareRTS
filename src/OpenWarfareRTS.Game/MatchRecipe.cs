using OpenWarfareRTS.Content;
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

    private Seat(uint playerId, string? startId, uint team) => (PlayerId, StartId, Team) = (playerId, startId, team);

    public static Seat Human(uint playerId, string startId, uint team = 0)
    {
        ArgumentNullException.ThrowIfNull(startId);
        return new(playerId, startId, team);
    }

    public static Seat Closed(uint playerId) => new(playerId, null, 0);
}

public sealed record MatchRequest
{
    public required ulong Seed { get; init; }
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

public sealed record ResolvedSeat(uint PlayerId, string? StartId, uint Team, string? WorldName);

/// <summary>Resolved in-memory start. No paths, content providers or mutable world state.</summary>
public sealed class MatchRecipe
{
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
        CommandAuthority authority, FogMode fog, VisionOptions vision, ResolvedSeat[] seats)
    {
        GameId = gameId;
        ContentFingerprint = inputs.Compiled.ContentFingerprint;
        MapId = inputs.Map.Id;
        GameplayFingerprint = inputs.Compiled.GameplayFingerprint;
        EffectiveContentFingerprint = inputs.Compiled.EffectiveContentFingerprint;
        StartSetId = inputs.StartSet?.Id;
        StartSetFingerprint = inputs.StartSet?.Fingerprint;
        Seed = seed;
        TickRate = tickRate;
        SpeedPerTick = speedPerTick;
        Authority = authority;
        Fog = fog;
        Vision = vision;
        Seats = Array.AsReadOnly(seats);
    }
}

/// <summary>Local map projection and optional starting set. Loading is complete before Prepare or Bind.</summary>
public sealed class MatchInputs
{
    internal CompiledMap Compiled { get; }
    public GameMap Map => Compiled.Map;
    public StartingSet? StartSet { get; }

    internal MatchInputs(CompiledMap compiled, StartingSet? startSet) => (Compiled, StartSet) = (compiled, startSet);
}
