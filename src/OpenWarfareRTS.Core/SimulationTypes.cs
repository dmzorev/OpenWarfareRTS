namespace OpenWarfareRTS.Core;

public readonly record struct EntityId(uint Value);

/// <summary>X/Y are ground coordinates; elevation is independent. All values are raw fixed-point units.</summary>
public readonly record struct WorldPosition(int X, int Y, int Elevation = 0)
{
    public const int UnitsPerCell = 1024;
    public const int MaximumExtent = 1 << 29;
}

/// <summary>Both winner IDs are zero for a draw. A team win sets only WinningTeam.</summary>
public sealed record MatchOutcome(long Tick, string Reason, uint WinningPlayer, uint WinningTeam)
{
    public bool IsDraw => WinningPlayer == 0 && WinningTeam == 0;
    public bool Won(uint player, uint team) => WinningTeam != 0 ? team == WinningTeam : player != 0 && player == WinningPlayer;
}

public sealed record SimulationReport(long Tick, int EntityCount, string StateHash)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MatchOutcome? Outcome { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MatchStatistics? Statistics { get; init; }
}

/// <summary>Final totals. Commands exclude surrender and count submitted orders, not successful actions.</summary>
public readonly record struct PlayerStatistics(uint PlayerId, uint Team, long Commands, long Produced, long Lost,
    long Captured, long? EliminatedAt, bool Surrendered);

public sealed class MatchStatistics(IReadOnlyList<PlayerStatistics> players) : IEquatable<MatchStatistics>
{
    public IReadOnlyList<PlayerStatistics> Players { get; } = Array.AsReadOnly(players.ToArray());
    public bool Equals(MatchStatistics? other) => other != null && Players.SequenceEqual(other.Players);
    public override bool Equals(object? obj) => obj is MatchStatistics other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var player in Players) hash.Add(player);
        return hash.ToHashCode();
    }
}

/// <summary>SplitMix64 with explicitly wrapping arithmetic; state is part of the authoritative world.</summary>
public struct DeterministicRandom(ulong seed)
{
    public ulong State { get; private set; } = seed;

    public ulong NextUInt64()
    {
        unchecked
        {
            State += 0x9E3779B97F4A7C15UL;
            ulong value = State;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    public int NextInt(int exclusiveMaximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(exclusiveMaximum);
        ulong bound = (ulong)exclusiveMaximum;
        ulong threshold = unchecked(0UL - bound) % bound;
        ulong value;
        do value = NextUInt64(); while (value < threshold);
        return (int)(value % bound);
    }
}
