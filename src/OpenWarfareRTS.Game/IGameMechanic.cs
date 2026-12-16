using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

/// <summary>One deterministic rule per world. Advance sees the current GameplayTick.Phase. WriteState supplies both hash and snapshot bytes.</summary>
public interface IGameMechanic : IEndOfTickRule
{
    /// <summary>Consume exactly the bytes produced by WriteState. Reject invalid state.</summary>
    void ReadState(BinaryReader reader);
}

internal sealed class MechanicGroup : IPhasedGameplayRule, IRuntimeSnapshotMechanic
{
    // RuntimeArchive limits the whole custom section to 1 MiB.
    private const int MaximumBytes = 1024 * 1024;

    // Hashing and snapshot capture run on the world owner. Reuse the section between reports.
    private readonly MemoryStream _buffer = new();
    private readonly BinaryWriter _section;

    private readonly IGameMechanic[] _instances;

    private readonly Dictionary<GameplayPhase, IGameMechanic[]> _schedule = [];
    public GameplayPhase Phases { get; }

    internal MechanicGroup(List<(GameplayPhase Phases, IGameMechanic Instance)> instances)
    {
        _section = new BinaryWriter(_buffer);
        _instances = instances.Select(pair => pair.Instance).ToArray();
        foreach (var phase in Enum.GetValues<GameplayPhase>())
        {
            var scheduled = instances.Where(pair => (pair.Phases & phase) != 0).Select(pair => pair.Instance).ToArray();
            if (scheduled.Length == 0) continue;
            Phases |= phase;
            _schedule.Add(phase, scheduled);
        }
        // Data alone still contributes to the world's registration identity.
        if (Phases == 0) { Phases = GameplayPhase.EndOfTick; _schedule.Add(Phases, []); }
    }

    public void Advance(GameplayTick tick)
    {
        foreach (var mechanic in _schedule[tick.Phase]) mechanic.Advance(tick);
    }

    public void WriteSnapshot(BinaryWriter writer) => WriteState(writer);

    public void WriteState(BinaryWriter writer)
    {
        writer.Write(_instances.Length);
        int remaining = MaximumBytes - sizeof(int);
        foreach (var mechanic in _instances)
        {
            _buffer.SetLength(0);
            mechanic.WriteState(_section);
            _section.Flush();
            if (_buffer.Length > remaining - sizeof(int))
                throw new InvalidDataException("Mechanic state exceeds the snapshot budget.");
            int size = (int)_buffer.Length;
            remaining -= sizeof(int) + size;
            writer.Write(size);
            writer.Write(_buffer.GetBuffer(), 0, size);
        }
    }

    public void ReadSnapshot(BinaryReader reader)
    {
        if (reader.ReadInt32() != _instances.Length) throw new InvalidDataException("Mechanic count mismatch.");
        foreach (var mechanic in _instances)
        {
            int size = reader.ReadInt32();
            if (size < 0 || size > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid mechanic state length.");
            using var buffer = new MemoryStream(reader.ReadBytes(size), writable: false);
            using var section = new BinaryReader(buffer);
            mechanic.ReadState(section);
            if (buffer.Position != size) throw new InvalidDataException("Trailing mechanic state.");
        }
    }
}
