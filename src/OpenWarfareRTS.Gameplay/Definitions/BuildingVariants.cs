namespace OpenWarfareRTS.Core;

/// <summary>A completed building is required for new orders. Existing paid orders keep their contract.</summary>
public readonly struct ProductionAccess
{
    private readonly BuildingVariants? _rules;
    private readonly uint _owner;
    private readonly ulong _available;
    internal ProductionAccess(BuildingVariants rules, uint owner, ulong available) =>
        (_rules, _owner, _available) = (rules, owner, available);

    /// <summary>Returns the missing building's unit index, or null if this faction allows the product.</summary>
    public int? MissingBuilding(int product) => _rules?.MissingBuilding(_owner, product, _available);
}

/// <summary>Immutable owner-specific product variants. A substitution preserves the build contract.</summary>
public sealed class BuildingVariants
{
    public static BuildingVariants Empty { get; } = new([]);
    private readonly Dictionary<(uint Player, int Product), int> _types = new();
    private readonly Dictionary<(uint Player, int Product), (int Building, ulong Bit)> _requires = new();
    private readonly Dictionary<(uint Player, int Building), ulong> _unlocks = new();
    internal bool HasRequirements => _requires.Count > 0;

    public BuildingVariants(IEnumerable<(uint Player, int Product, int Variant)> entries,
        IEnumerable<(uint Player, int Product, int Building)>? requirements = null)
    {
        foreach (var (player, product, variant) in entries.OrderBy(e => e.Player).ThenBy(e => e.Product))
        {
            if (player == 0 || product < 0 || variant < 0 || variant == product)
                throw new ArgumentException("Invalid product variant.");
            _types.Add((player, product), variant);
        }
        foreach (var side in (requirements ?? []).OrderBy(e => e.Player).ThenBy(e => e.Product).GroupBy(e => e.Player))
        {
            int index = 0;
            foreach (var (player, product, building) in side)
            {
                if (player == 0 || product < 0 || building < 0 || index >= 64)
                    throw new ArgumentException("Expected up to 64 valid product requirements per player.");
                ulong bit = 1UL << index++;
                _requires.Add((player, product), (building, bit));
                _unlocks[(player, building)] = Unlocks(player, building) | bit;
            }
        }
    }

    public int Resolve(uint player, int product) =>
        _types.Count == 0 ? product : _types.GetValueOrDefault((player, product), product);

    internal ulong Unlocks(uint owner, int type) => _unlocks.GetValueOrDefault((owner, type));

    internal int? MissingBuilding(uint owner, int type, ulong unlocked) =>
        _requires.TryGetValue((owner, Resolve(owner, type)), out var gate) && (gate.Bit & unlocked) == 0 ? gate.Building : null;

    public static bool Compatible(UnitDefinition source, UnitDefinition target) =>
        source.Build != null && target.Build == source.Build &&
        (source.Build.Kind == ProductionKind.PlaceBuilding
            ? target.Footprint != null && target.Destruction != DestructionPolicy.Invulnerable
            : target.Footprint == null && source.Flight?.Mode == target.Flight?.Mode);

    internal void Validate(UnitDefinition[] units)
    {
        foreach (var ((_, product), variant) in _types)
            if (product >= units.Length || variant >= units.Length || !Compatible(units[product], units[variant]))
                throw new ArgumentException("Product variants must share the same build contract.");
        foreach (var ((_, product), (building, _)) in _requires)
            if (product >= units.Length || building >= units.Length ||
                units[product].Build?.Kind != ProductionKind.Unit || units[building].Footprint == null)
                throw new ArgumentException("A unit requirement must reference a building.");
    }

    internal void Write(BinaryWriter writer)
    {
        if (_types.Count != 0)
        {
            writer.Write(-83);
            writer.Write(_types.Count);
            foreach (var ((player, product), variant) in _types)
            {
                writer.Write(player);
                writer.Write(product);
                writer.Write(variant);
            }
        }
        if (_requires.Count == 0) return;
        writer.Write(-84);
        writer.Write(_requires.Count);
        foreach (var ((player, product), (building, _)) in _requires)
        {
            writer.Write(player);
            writer.Write(product);
            writer.Write(building);
        }
    }
}
