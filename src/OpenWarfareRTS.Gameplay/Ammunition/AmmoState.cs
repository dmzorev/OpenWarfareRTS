namespace OpenWarfareRTS.Core;

/// <summary>One inventory per entity. Other mechanics can debit or supply individual named pools.</summary>
public sealed class AmmoState(AmmoDefinition definition)
{
    private readonly int[] _rounds = definition.Pools.Select(p => p.Capacity).ToArray();
    private System.Collections.ObjectModel.ReadOnlyCollection<AmmoPoolSnapshot>? _published;
    public int Remaining(string pool) => _rounds[definition.Index(pool)];
    public bool Full
    {
        get
        {
            for (int i = 0; i < _rounds.Length; i++)
                if (_rounds[i] != definition.Pools[i].Capacity) return false;
            return true;
        }
    }

    public bool TrySpend(string pool, int amount = 1)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        int index = definition.Index(pool);
        if (_rounds[index] < amount) return false;
        _rounds[index] -= amount;
        _published = null;
        return true;
    }

    public int Refill(string pool, int amount)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        int index = definition.Index(pool);
        int added = Math.Min(amount, definition.Pools[index].Capacity - _rounds[index]);
        if (added > 0) { _rounds[index] += added; _published = null; }
        return added;
    }

    internal void RefillAll(int amount = int.MaxValue)
    {
        for (int i = 0; i < _rounds.Length; i++) Refill(definition.Pools[i].Id, amount);
    }

    // Leases can outlive a simulation step. Never expose the mutable inventory.
    internal AmmoSnapshot Snapshot(bool requested)
    {
        if (_published is null)
        {
            var pools = new AmmoPoolSnapshot[_rounds.Length];
            for (int i = 0; i < pools.Length; i++)
            {
                var pool = definition.Pools[i];
                pools[i] = new(pool.Id, _rounds[i], pool.Capacity);
            }
            _published = Array.AsReadOnly(pools);
        }
        return new(_published, requested);
    }

    internal void Write(BinaryWriter writer)
    {
        foreach (int value in _rounds) writer.Write(value);
    }

    internal void Archive(RuntimeArchive archive)
    {
        for (int i = 0; i < _rounds.Length; i++)
        {
            int value = archive.Value(_rounds[i]);
            if ((uint)value > definition.Pools[i].Capacity) throw new InvalidDataException("Invalid ammo count.");
            if (archive.Reading) _rounds[i] = value;
        }
        if (archive.Reading) _published = null;
    }
}

public readonly struct AmmoSnapshot
{
    private readonly IReadOnlyList<AmmoPoolSnapshot>? _pools;
    public IReadOnlyList<AmmoPoolSnapshot> Pools => _pools ?? Array.Empty<AmmoPoolSnapshot>();
    public bool SupplyRequested { get; }
    public int Count => Pools.Count;
    internal AmmoSnapshot(IReadOnlyList<AmmoPoolSnapshot> pools, bool requested)
    { _pools = pools; SupplyRequested = requested; }
    public AmmoPoolSnapshot this[int index] => Pools[index];
    public int Remaining(string pool)
    {
        for (int i = 0; i < Count; i++) if (this[i].Id == pool) return this[i].Remaining;
        return 0;
    }
}

public readonly record struct AmmoPoolSnapshot(string Id, int Remaining, int Capacity);
