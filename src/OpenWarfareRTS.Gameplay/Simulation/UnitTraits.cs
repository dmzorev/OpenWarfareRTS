using System.Diagnostics.CodeAnalysis;

namespace OpenWarfareRTS.Core;

/// <summary>Domain identity at a lifecycle boundary. No ECS handles escape the world.</summary>
public readonly record struct UnitActor(EntityId Id, int UnitType, uint Owner);

public enum UnitRemoval { Removed, Destroyed, Transformed }

/// <summary>One instance per live actor and full trait key. Only deterministic simulation state belongs here.</summary>
public interface IUnitTrait
{
    void OnSpawned(UnitActor self, long tick) { }
    /// <summary>Rebuild derived data after ReadState. Serialized state must remain unchanged.</summary>
    void OnRestored(UnitActor self, long tick) { }
    void OnOwnerChanged(UnitActor self, uint previousOwner, long tick) { }
    /// <summary>Runs instead of OnSpawned. Copy desired values from the matching old instance before it is removed.</summary>
    void OnTransformed(UnitActor self, UnitActor previous, IUnitTrait? source, long tick) => OnSpawned(self, tick);
    void OnRemoved(UnitActor self, UnitRemoval reason, long tick) { }
    void Advance(UnitActor self, GameplayTick tick) { }

    /// <summary>Canonical bytes for both the world hash and snapshots. Must have no side effects.</summary>
    void WriteState(BinaryWriter writer);
    /// <summary>Restore a fresh instance without spawn or transformation callbacks. Consume exactly one section.</summary>
    void ReadState(BinaryReader reader);
}

public sealed record UnitTraitFactory(int UnitType, string Module, int Version, string Key,
    GameplayPhase Phases, Func<IUnitTrait> Create)
{
    public IReadOnlyList<TraitProjection> Views { get; init; } = [];
}

internal sealed class UnitTraitRuntime
{
    private sealed class Slot(UnitActor actor, UnitTraitFactory[] layout)
    {
        internal UnitActor Actor = actor;
        internal readonly UnitTraitFactory[] Layout = layout;
        internal readonly IUnitTrait[] Instances = new IUnitTrait[layout.Length];

        internal IUnitTrait? Find(string key, string? module = null)
        {
            for (int i = 0; i < Layout.Length; i++)
                if (Layout[i].Key == key && (module == null || Layout[i].Module == module)) return Instances[i];
            return null;
        }
    }

    private readonly UnitTraitFactory[][] _layouts;
    private readonly UnitCommandSet? _commands;
    private readonly Dictionary<EntityId, Slot> _actors = [];
    private readonly List<Slot> _ordered = [];
    private bool _dirty;
    internal bool HasViews { get; }
    internal GameplayPhase Phases { get; }
    private const int MaximumBytes = 1024 * 1024;
    private readonly SnapshotBuffer _buffer = new(MaximumBytes);
    private readonly BinaryWriter _section;

    internal UnitTraitRuntime(int typeCount, IReadOnlyList<UnitTraitFactory> factories, UnitCommandSet? commands)
    {
        _section = new BinaryWriter(_buffer);
        _layouts = new UnitTraitFactory[typeCount][];
        Array.Fill(_layouts, Array.Empty<UnitTraitFactory>());
        foreach (var group in factories.GroupBy(f => f.UnitType))
        {
            if ((uint)group.Key >= typeCount) throw new ArgumentOutOfRangeException(nameof(factories));
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in group)
            {
                if (string.IsNullOrWhiteSpace(f.Module) || f.Version <= 0 || string.IsNullOrWhiteSpace(f.Key) ||
                    f.Create == null || !keys.Add(f.Key)) throw new ArgumentException($"Invalid or duplicate unit trait '{f.Key}'.");
                if (f.Phases != 0) IPhasedGameplayRule.Validate(f.Phases);
                HasViews |= f.Views.Count != 0;
                Phases |= f.Phases;
            }
            _layouts[group.Key] = group.OrderBy(f => f.Module, StringComparer.Ordinal)
                .ThenBy(f => f.Key, StringComparer.Ordinal).ToArray();
        }
        commands?.Validate(typeCount, _layouts);
        _commands = commands;
    }

    internal bool TryGet<T>(EntityId id, string key, [NotNullWhen(true)] out T? trait) where T : class, IUnitTrait
    {
        trait = _actors.TryGetValue(id, out var slot) ? slot.Find(key) as T : null;
        return trait != null;
    }

    private Slot? Create(UnitActor actor)
    {
        var layout = _layouts[actor.UnitType];
        if (layout.Length == 0) return null;
        var slot = new Slot(actor, layout);
        for (int i = 0; i < layout.Length; i++)
        {
            slot.Instances[i] = layout[i].Create() ?? throw new InvalidOperationException($"Null unit trait '{layout[i].Key}'.");
            foreach (var view in layout[i].Views)
                if (!view.StateType.IsInstanceOfType(slot.Instances[i]))
                    throw new InvalidOperationException($"View '{view.Id}' requires {view.StateType} for '{layout[i].Key}'.");
            _commands?.ValidateState(actor.UnitType, layout[i].Key, slot.Instances[i]);
        }
        _actors.Add(actor.Id, slot);
        _dirty = true;
        return slot;
    }

    internal void Spawn(UnitActor actor, long tick)
    {
        if (Create(actor) is { } slot)
            foreach (var trait in slot.Instances) trait.OnSpawned(actor, tick);
    }

    internal void ChangeOwner(EntityId id, uint owner, long tick)
    {
        if (!_actors.TryGetValue(id, out var slot)) return;
        uint previous = slot.Actor.Owner;
        slot.Actor = slot.Actor with { Owner = owner };
        foreach (var trait in slot.Instances) trait.OnOwnerChanged(slot.Actor, previous, tick);
    }

    internal void Transform(UnitActor previous, UnitActor actor, long tick)
    {
        _actors.TryGetValue(previous.Id, out var old);
        if (Create(actor) is { } slot)
            for (int i = 0; i < slot.Layout.Length; i++)
            {
                var f = slot.Layout[i];
                slot.Instances[i].OnTransformed(actor, previous, old?.Find(f.Key, f.Module), tick);
            }
        Remove(previous.Id, UnitRemoval.Transformed, tick);
    }

    internal void Remove(EntityId id, UnitRemoval reason, long tick)
    {
        if (!_actors.Remove(id, out var slot)) return;
        _dirty = true;
        foreach (var trait in slot.Instances) trait.OnRemoved(slot.Actor, reason, tick);
    }

    private void EnsureOrdered()
    {
        if (_dirty)
        {
            _ordered.Clear();
            foreach (var slot in _actors.Values)
                if (Array.Exists(slot.Layout, static f => f.Phases != 0 || f.Views.Count != 0)) _ordered.Add(slot);
            _ordered.Sort(static (a, b) => a.Actor.Id.Value.CompareTo(b.Actor.Id.Value));
            _dirty = false;
        }
    }

    internal void Project(TraitFrame frame, long tick)
    {
        EnsureOrdered();
        foreach (var slot in _ordered)
            for (int i = 0; i < slot.Layout.Length; i++)
            {
                var views = slot.Layout[i].Views;
                for (int j = 0; j < views.Count; j++)
                    views[j].Write(frame, slot.Instances[i], slot.Actor, tick);
            }
    }

    internal void Advance(GameplayTick tick, CancellationToken cancellation)
    {
        // Freeze membership for this phase. Spawns can participate from the next boundary.
        EnsureOrdered();
        foreach (var slot in _ordered)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int i = 0; i < slot.Layout.Length; i++)
                if ((slot.Layout[i].Phases & tick.Phase) != 0) slot.Instances[i].Advance(slot.Actor, tick);
        }
    }

    internal void WriteIdentity(BinaryWriter writer)
    {
        writer.Write(-84); // Per-type trait layout and length-prefixed per-actor state.
        writer.Write(_layouts.Length);
        foreach (var layout in _layouts)
        {
            writer.Write(layout.Length);
            foreach (var f in layout)
            {
                writer.Write(f.Module);
                writer.Write(f.Version);
                writer.Write(f.Key);
                writer.Write((int)f.Phases);
            }
        }
    }

    internal void WriteState(BinaryWriter writer, EntityId id, int type)
    {
        if (_layouts[type].Length == 0) return;
        int remaining = MaximumBytes;
        foreach (var instance in _actors[id].Instances)
        {
            _buffer.SetLength(0);
            instance.WriteState(_section);
            _section.Flush();
            int size = checked((int)_buffer.Length);
            remaining -= sizeof(int) + size;
            if (remaining < 0) throw new InvalidDataException("Unit trait state exceeds the actor budget.");
            writer.Write(size);
            writer.Write(_buffer.GetBuffer(), 0, size);
        }
    }

    internal void BeginRestore()
    {
        _actors.Clear();
        _ordered.Clear();
    }

    internal void ReadState(BinaryReader reader, UnitActor actor, long tick)
    {
        if (Create(actor) is not { } slot) return;
        int remaining = MaximumBytes;
        foreach (var instance in slot.Instances)
        {
            int size = reader.ReadInt32();
            if (size < 0 || size > remaining - sizeof(int) || size > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid unit trait state length.");
            remaining -= sizeof(int) + size;
            using var buffer = new MemoryStream(reader.ReadBytes(size), writable: false);
            using var section = new BinaryReader(buffer);
            instance.ReadState(section);
            if (buffer.Position != size) throw new InvalidDataException("Trailing unit trait state.");
        }
        foreach (var instance in slot.Instances) instance.OnRestored(actor, tick);
    }
}
