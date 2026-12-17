using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.AI;

/// <summary>Optional local-save contract. Both methods run on the simulation owner between ticks.
/// WriteState must be observational. Decorators must include the state of their inner planner.</summary>
public interface ISavableSkirmishPlanner : ISkirmishPlanner
{
    int StateVersion { get; }
    void WriteState(BinaryWriter writer, SimulationWorld world);
    void ReadState(BinaryReader reader, SimulationWorld world);
}

public sealed partial class SkirmishAi
{
    public int StateVersion => 1;

    public void WriteState(BinaryWriter writer, SimulationWorld world)
    {
        writer.Write(_player); writer.Write(_lastTick);
        writer.Write(_engineer.Value); writer.Write(_deposit.Value); writer.Write(_avoidDeposit.Value);
        WritePoint(writer, _capturePosition);
        writer.Write(_captureProgress); writer.Write(_captureLastProgress); writer.Write(_captureRetryAt);
        writer.Write(_mine.Value); writer.Write(_mineBuilder.Value); writer.Write(_avoidMine.Value);
        WritePoint(writer, _mineBuilderPosition);
        writer.Write(_mineWork); writer.Write(_mineProgressAt); writer.Write(_mineRetryAt);
        writer.Write(_productionStatus); writer.Write(_diagnostics);
        _baseConstruction.WriteState(writer, world);
        _army.WriteState(writer);
    }

    public void ReadState(BinaryReader reader, SimulationWorld world)
    {
        if (reader.ReadUInt32() != _player) throw new InvalidDataException("Planner seat differs.");
        _lastTick = reader.ReadInt64();
        long last = world.Match?.Players.Single(p => p.PlayerId == _player).EliminatedAt ?? world.Tick;
        if (_lastTick != last - 1) throw new InvalidDataException("Planner tick differs from the saved turn.");
        _engineer = new(reader.ReadUInt32()); _deposit = new(reader.ReadUInt32()); _avoidDeposit = new(reader.ReadUInt32());
        _capturePosition = ReadPoint(reader);
        _captureProgress = reader.ReadInt32(); _captureLastProgress = reader.ReadInt64(); _captureRetryAt = reader.ReadInt64();
        _mine = new(reader.ReadUInt32()); _mineBuilder = new(reader.ReadUInt32()); _avoidMine = new(reader.ReadUInt32());
        _mineBuilderPosition = ReadPoint(reader);
        _mineWork = reader.ReadInt32(); _mineProgressAt = reader.ReadInt64(); _mineRetryAt = reader.ReadInt64();
        _productionStatus = reader.ReadString(); Volatile.Write(ref _diagnostics, reader.ReadString());
        _baseConstruction.ReadState(reader, world);
        _army.ReadState(reader);
    }

    internal static void WritePoint(BinaryWriter writer, WorldPosition point)
    {
        writer.Write(point.X); writer.Write(point.Y); writer.Write(point.Elevation);
    }

    internal static WorldPosition ReadPoint(BinaryReader reader) => new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
}

public sealed partial class BaseConstructionPlanner
{
    private long _candidateIndex;

    internal void WriteState(BinaryWriter writer, SimulationWorld world)
    {
        if (_strategy is not CompactBuildingSiteSearch)
            throw new NotSupportedException("Custom site search requires a planner with its own save contract.");
        writer.Write(_tracked.Site.Value); writer.Write(_tracked.Builder.Value);
        writer.Write(_bestDistance); writer.Write(_progressTick);
        writer.Write(Status); writer.Write(CandidatesChecked);
        // A terrain edit between the last macro cycle and the save invalidates both caches on the next Plan.
        bool valid = _searchGrid != null && ReferenceEquals(world.BaseNavigationGrid, _searchGrid) &&
            ReferenceEquals(world.NavigationGrid, _accessGrid);
        writer.Write(valid);
        if (!valid) return;
        writer.Write(_retryAfter.Count);
        foreach (var (key, tick) in _retryAfter.OrderBy(p => p.Key.Type).ThenBy(p => p.Key.Builder.Value).ThenBy(p => p.Key.Task))
        {
            writer.Write(key.Type); writer.Write(key.Builder.Value); writer.Write(key.Task); writer.Write(tick);
        }
        writer.Write(_candidates != null);
        if (_candidates == null) return;
        writer.Write(_searchKey.Type); writer.Write(_searchKey.Builder.Value); writer.Write(_searchKey.Task);
        writer.Write(_candidateIndex);
    }

    internal void ReadState(BinaryReader reader, SimulationWorld world)
    {
        _tracked = (new(reader.ReadUInt32()), new(reader.ReadUInt32()));
        _bestDistance = reader.ReadInt64(); _progressTick = reader.ReadInt64();
        Status = reader.ReadString(); CandidatesChecked = reader.ReadInt64();
        if (!reader.ReadBoolean()) return;
        _searchGrid = world.BaseNavigationGrid ?? throw new InvalidDataException("Missing AI terrain.");
        _accessGrid = world.NavigationGrid;
        int count = reader.ReadInt32();
        if (count is < 0 or > 100000) throw new InvalidDataException("Invalid construction retry count.");
        for (int i = 0; i < count; i++)
        {
            var key = (reader.ReadInt32(), new EntityId(reader.ReadUInt32()), reader.ReadInt64());
            if ((uint)key.Item1 >= _types.Count || !_retryAfter.TryAdd(key, reader.ReadInt64()))
                throw new InvalidDataException("Invalid construction retry.");
        }
        if (!reader.ReadBoolean()) return;
        _searchKey = (reader.ReadInt32(), new(reader.ReadUInt32()), reader.ReadInt64());
        _candidateIndex = reader.ReadInt64();
        if (_strategy is not CompactBuildingSiteSearch || (uint)_searchKey.Type >= _types.Count ||
            _types[_searchKey.Type].Footprint == null || _candidateIndex < 0 || _candidateIndex > 4L * _searchGrid.CellCount)
            throw new InvalidDataException("Invalid building search cursor.");
        _candidates = _strategy.Candidates(_searchGrid, _center, _types[_searchKey.Type]).GetEnumerator();
        for (long i = 0; i < _candidateIndex; i++)
            if (!_candidates.MoveNext()) throw new InvalidDataException("Building search ended prematurely.");
    }
}

internal sealed partial class ArmyPlanner
{
    internal void WriteState(BinaryWriter writer)
    {
        writer.Write(_slots.Length);
        foreach (var slot in _slots)
        {
            writer.Write(slot.Active);
            if (slot.Active) slot.Sergeant!.WriteState(writer);
        }
    }

    internal void ReadState(BinaryReader reader)
    {
        if (reader.ReadInt32() != _slots.Length) throw new InvalidDataException("Squad layout changed.");
        var assigned = new HashSet<EntityId>();
        foreach (var slot in _slots)
        {
            slot.Active = reader.ReadBoolean();
            if (slot.Active) slot.Sergeant = Sergeant.ReadState(reader, slot.Rule, assigned);
        }
    }
}

internal sealed partial class Sergeant
{
    internal void WriteState(BinaryWriter writer)
    {
        writer.Write((int)_strategyName);
        writer.Write(_members.Length);
        foreach (var member in _members) writer.Write(member.Id.Value);
        writer.Write(_lastOrder.HasValue);
        if (_lastOrder is { } order)
        {
            writer.Write((int)order.Kind);
            SkirmishAi.WritePoint(writer, order.Position);
        }
        _strategy.WriteState(writer);
    }

    internal static Sergeant ReadState(BinaryReader reader, AiSergeantRule rule, HashSet<EntityId> assigned)
    {
        var strategy = (SergeantStrategy)reader.ReadInt32();
        if (strategy != rule.Definition.Strategy && strategy != rule.UnderThreatStrategy)
            throw new InvalidDataException("Unexpected squad strategy.");
        int count = reader.ReadInt32();
        if (count < 0 || count > 100000 || count > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid squad size.");
        // The next Update refreshes all poses from the world. Members may have died since the last AI cycle.
        var members = new EntityPose[count];
        for (int i = 0; i < count; i++)
        {
            var id = new EntityId(reader.ReadUInt32());
            if (id == default || !assigned.Add(id)) throw new InvalidDataException("Invalid squad membership.");
            members[i] = new(id, 0, default, default);
        }
        var result = new Sergeant(rule.Definition, members, strategy);
        if (reader.ReadBoolean())
        {
            var kind = (CommandKind)reader.ReadInt32();
            if (kind is not (CommandKind.MoveSelected or CommandKind.AttackMove or CommandKind.HoldPosition))
                throw new InvalidDataException("Invalid squad order.");
            result._lastOrder = new(kind, SkirmishAi.ReadPoint(reader));
        }
        result._strategy.ReadState(reader);
        return result;
    }
}
