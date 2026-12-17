using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public enum VictoryDecision { Continue, Defeat, Victory, Draw }

/// <summary>Completed matching actors at the end of this tick, regardless of visibility.</summary>
public readonly record struct VictoryCheck(long Tick, uint PlayerId, uint Team, int Count);

public readonly record struct MatchParticipant(uint PlayerId, uint Team, long? EliminatedAt = null, bool Surrendered = false)
{
    internal int Side => Team == 0 ? (int)PlayerId : -(int)Team;
}

/// <summary>Immutable public state, shared across views until the next transition.</summary>
public sealed class MatchProgress
{
    public IReadOnlyList<MatchParticipant> Players { get; }
    public MatchOutcome? Outcome { get; }

    public bool CanSurrender { get; }
    public MatchStatistics? Statistics { get; }

    internal MatchProgress(MatchParticipant[] players, MatchOutcome? outcome, bool legacy, MatchStatistics? statistics = null)
    {
        Players = Array.AsReadOnly(players);
        Outcome = outcome;
        CanSurrender = !legacy && outcome == null;
        Statistics = statistics;
    }

    public bool IsActive(uint player)
    {
        for (int i = 0; i < Players.Count; i++)
            if (Players[i].PlayerId == player) return Players[i].EliminatedAt == null;
        return false;
    }
}

/// <summary>The decision must be a pure function of the check and immutable compiled options.</summary>
public sealed class VictoryCondition
{
    public string Reason { get; }
    public IReadOnlyList<int> Types { get; }
    public int MinimumAtStart { get; }
    internal Func<VictoryCheck, VictoryDecision> Decide { get; }

    public VictoryCondition(string reason, IEnumerable<int> types, Func<VictoryCheck, VictoryDecision> decide, int minimumAtStart = 0)
    {
        if (string.IsNullOrEmpty(reason) || reason.Length > 96 ||
            !reason.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new ArgumentException("Expected a stable victory reason ID.", nameof(reason));
        ArgumentOutOfRangeException.ThrowIfNegative(minimumAtStart);
        Reason = reason;
        MinimumAtStart = minimumAtStart;
        Decide = decide ?? throw new ArgumentNullException(nameof(decide));
        Types = Array.AsReadOnly(types.Distinct().Order().ToArray());
        if (Types.Count == 0 || Types[0] < 0) throw new ArgumentException("Expected one or more objective types.", nameof(types));
    }
}

public sealed class VictorySetup
{
    internal MatchProgress Initial { get; }
    internal VictoryCondition Condition { get; }
    internal bool[] Matches { get; }

    internal bool Legacy { get; }

    public VictorySetup(VictoryCondition condition, IEnumerable<MatchParticipant> participants, int typeCount, bool legacy = false)
    {
        var players = participants.OrderBy(p => p.PlayerId).ToArray();
        if (players.Any(p => p.PlayerId is < 1 or > 8 || p.Team > 8 || p.EliminatedAt != null || p.Surrendered) ||
            players.Select(p => p.PlayerId).Distinct().Count() != players.Length || players.Select(p => p.Side).Distinct().Count() < 2)
            throw new ArgumentException("Victory requires at least two opposing sides with distinct active players.");
        Condition = condition;
        Legacy = legacy;
        Initial = new(players, null, legacy);
        Matches = new bool[typeCount];
        foreach (int type in condition.Types)
        {
            if (type >= typeCount) throw new ArgumentException($"Unknown victory unit type {type}.");
            Matches[type] = true;
        }
    }
}

public sealed partial class SimulationWorld
{
    public MatchProgress? Match { get; private set; }
    public override bool IsFinished => Match?.Outcome != null;

    private PlayerStatistics[]? _totals;
    private uint _surrenders;

    private bool ApplyParticipation(WorldCommand command)
    {
        if (command.Issuer == 0) return true;
        if (_totals != null && Match!.IsActive(command.Issuer))
        {
            uint bit = 1u << (int)command.Issuer;
            if ((_surrenders & bit) == 0)
            {
                if (command.Kind == CommandKind.Surrender)
                {
                    _surrenders |= bit;
                    return false;
                }
                ref var counts = ref _totals[command.Issuer];
                counts = counts with { Commands = counts.Commands + 1 };
                return true;
            }
        }
        else if (_totals == null && command.Kind != CommandKind.Surrender) return true;
        EmitEvent(new(Tick, WorldEventKind.CommandDenied, default, Owner: command.Issuer));
        return false;
    }

    private void CountMatchEvent(WorldEvent value)
    {
        uint player = value.Owner;
        if (value.Kind == WorldEventKind.Produced && !TryGetGameplayOwner(value.TargetEntity, out player)) return;
        if (player is 0 or > 8) return;
        ref var row = ref _totals![player];
        switch (value.Kind)
        {
            case WorldEventKind.Produced:
            case WorldEventKind.ConstructionCompleted: row = row with { Produced = row.Produced + 1 }; break;
            case WorldEventKind.Destroyed: row = row with { Lost = row.Lost + 1 }; break;
            case WorldEventKind.OwnerChanged: row = row with { Captured = row.Captured + 1 }; break;
        }
    }

    private MatchProgress Progress(MatchParticipant[] players, MatchOutcome? outcome)
    {
        MatchStatistics? stats = null;
        if (_totals != null && outcome != null)
            stats = new(players.Select(p => _totals[p.PlayerId] with { PlayerId = p.PlayerId, Team = p.Team,
                EliminatedAt = p.EliminatedAt, Surrendered = p.Surrendered }).ToArray());
        return new(players, outcome, _totals == null, stats);
    }

    private void Neutralize(uint player)
    {
        _construction?.CancelPlayer(player);
        // Ownership hooks can change orders and transformations. Never keep Frent handles across them.
        var ids = new List<EntityId>();
        for (int i = 0; i < Count; i++)
            if (_entityHandles[i].Get<OwnershipState>().Owner == player)
                ids.Add(_entityHandles[i].Get<EntityIdentity>().Id);
        ids.Sort(static (a, b) => a.Value.CompareTo(b.Value));
        foreach (var id in ids)
            if (_indices.TryGetValue(id, out int index) && _entityHandles[index].Get<OwnershipState>().Owner == player)
                ChangeOwner(index, 0);
    }

    private void ResolveVictory(VictorySetup setup, CancellationToken stop)
    {
        Span<int> counts = stackalloc int[9];
        counts.Clear();
        for (int i = 0; i < Count; i++)
        {
            ref var actor = ref _entityHandles[i];
            if (!setup.Matches[actor.Get<EntityIdentity>().Type] || _construction?.IsFoundation(actor) == true) continue;
            uint owner = actor.Get<OwnershipState>().Owner;
            if (owner is > 0 and <= 8) counts[(int)owner]++;
        }

        // All decisions see the same post-phase state. A contested claim is a draw.
        var players = Match!.Players;
        MatchParticipant[]? changed = null;
        int surviving = 0, claimed = 0;
        bool multiple = false, draw = false;
        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (player.EliminatedAt.HasValue) continue;
            bool surrendered = (_surrenders & (1u << (int)player.PlayerId)) != 0;
            var decision = surrendered ? VictoryDecision.Defeat : setup.Condition.Decide(new(Tick, player.PlayerId, player.Team, counts[(int)player.PlayerId]));
            switch (decision)
            {
                case VictoryDecision.Defeat:
                    changed ??= players.ToArray();
                    changed[i] = player with { EliminatedAt = Tick, Surrendered = surrendered };
                    continue;
                case VictoryDecision.Draw: draw = true; break;
                case VictoryDecision.Victory:
                    if (claimed != 0 && claimed != player.Side) draw = true;
                    claimed = player.Side;
                    break;
                case VictoryDecision.Continue: break;
                default: throw new InvalidOperationException("Invalid victory decision.");
            }
            if (surviving != 0 && surviving != player.Side) multiple = true;
            surviving = player.Side;
        }
        stop.ThrowIfCancellationRequested();
        MatchOutcome? outcome = null;
        if (draw || claimed != 0 || !multiple)
        {
            int side = draw ? 0 : claimed != 0 ? claimed : surviving;
            string reason = _surrenders != 0 ? "surrender" : setup.Condition.Reason;
            outcome = new(Tick, reason, (uint)Math.Max(side, 0), (uint)Math.Max(-side, 0));
        }
        if (changed == null && outcome == null) return;
        if (!setup.Legacy && changed != null)
        {
            foreach (var p in changed)
                if (p.EliminatedAt == Tick) Neutralize(p.PlayerId);
            SynchronizeVisibility(stop);
            stop.ThrowIfCancellationRequested();
        }
        _surrenders = 0;
        Match = Progress(changed ?? players.ToArray(), outcome);
        // Public transitions carry no entity, position or private counters.
        if (changed != null)
            foreach (var p in changed)
                if (p.EliminatedAt == Tick) _events.Add(new(Tick, WorldEventKind.PlayerEliminated, default, Owner: p.PlayerId));
        if (outcome != null) _events.Add(new(Tick, WorldEventKind.MatchEnded, default) { Outcome = outcome });
    }

    private void WriteVictory(BinaryWriter writer, VictorySetup setup)
    {
        writer.Write(setup.Legacy ? "victory-v1" : "victory-v2-neutralize");
        writer.Write(setup.Condition.Reason);
        writer.Write(setup.Condition.Types.Count);
        foreach (int type in setup.Condition.Types) writer.Write(type);
        writer.Write(Match!.Players.Count);
        foreach (var player in Match.Players) { writer.Write(player.PlayerId); writer.Write(player.Team); }
        WriteProgress(writer);
    }

    private void WriteProgress(BinaryWriter writer)
    {
        foreach (var player in Match!.Players)
        {
            writer.Write(player.EliminatedAt ?? 0);
            if (_totals == null) continue;
            var row = _totals[player.PlayerId];
            writer.Write(player.Surrendered);
            writer.Write(row.Commands); writer.Write(row.Produced); writer.Write(row.Lost); writer.Write(row.Captured);
        }
        writer.Write(Match.Outcome != null);
        if (Match.Outcome is { } outcome)
        {
            writer.Write(outcome.Tick);
            writer.Write(outcome.WinningPlayer);
            writer.Write(outcome.WinningTeam);
        }
    }

    private void SnapshotVictory(RuntimeArchive archive)
    {
        if (!archive.Reading) { WriteProgress(archive.Writer!); return; }
        var reader = archive.Reader!;
        var players = Match!.Players.ToArray();
        for (int i = 0; i < players.Length; i++)
        {
            long loss = reader.ReadInt64();
            if (loss < 0 || loss > Tick) throw new InvalidDataException("Invalid elimination tick.");
            if (loss != 0) players[i] = players[i] with { EliminatedAt = loss };
            if (_totals == null) continue;
            bool surrendered = reader.ReadBoolean();
            if (surrendered && loss == 0) throw new InvalidDataException("Active player marked as surrendered.");
            players[i] = players[i] with { Surrendered = surrendered };
            var row = new PlayerStatistics(players[i].PlayerId, players[i].Team, reader.ReadInt64(), reader.ReadInt64(),
                reader.ReadInt64(), reader.ReadInt64(), null, false);
            if (row.Commands < 0 || row.Produced < 0 || row.Lost < 0 || row.Captured < 0)
                throw new InvalidDataException("Invalid match totals.");
            _totals[players[i].PlayerId] = row;
        }
        MatchOutcome? outcome = null;
        if (reader.ReadBoolean())
        {
            string reason = players.Any(p => p.Surrendered && p.EliminatedAt == Tick) ? "surrender" : _mechanics.Victory!.Condition.Reason;
            outcome = new(reader.ReadInt64(), reason, reader.ReadUInt32(), reader.ReadUInt32());
            if (outcome.Tick != Tick || Tick == 0 || outcome.WinningTeam != 0 && outcome.WinningPlayer != 0 ||
                !outcome.IsDraw && !players.Any(p => p.EliminatedAt == null && outcome.Won(p.PlayerId, p.Team)))
                throw new InvalidDataException("Invalid match outcome.");
        }
        else if (players.Where(p => p.EliminatedAt == null).Select(p => p.Side).Distinct().Count() < 2)
            throw new InvalidDataException("Missing match outcome.");
        Match = Progress(players, outcome);
    }
}
