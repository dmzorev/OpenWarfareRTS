namespace OpenWarfareRTS.Core;

/// <summary>Immutable match rules. Only the resulting building changes, never the build contract.</summary>
public sealed class BuildingVariants
{
    public static BuildingVariants Empty { get; } = new([]);
    private readonly Dictionary<(uint Player, int Product), int> _types = new();

    public BuildingVariants(IEnumerable<(uint Player, int Product, int Variant)> entries)
    {
        foreach (var (player, product, variant) in entries.OrderBy(e => e.Player).ThenBy(e => e.Product))
        {
            if (player == 0 || product < 0 || variant < 0 || variant == product)
                throw new ArgumentException("Invalid building variant.");
            _types.Add((player, product), variant);
        }
    }

    public int Resolve(uint player, int product) =>
        _types.Count == 0 ? product : _types.GetValueOrDefault((player, product), product);

    internal void Validate(UnitDefinition[] units)
    {
        foreach (var ((_, product), variant) in _types)
            if (product >= units.Length || variant >= units.Length ||
                units[product].Build?.Kind != ProductionKind.PlaceBuilding || units[variant].Build != units[product].Build ||
                units[variant].Footprint == null || units[variant].Destruction == DestructionPolicy.Invulnerable)
                throw new ArgumentException("Building variants must share the same construction settings.");
    }

    internal void Write(BinaryWriter writer)
    {
        if (_types.Count == 0) return;
        writer.Write(-83);
        writer.Write(_types.Count);
        foreach (var ((player, product), variant) in _types)
        {
            writer.Write(player);
            writer.Write(product);
            writer.Write(variant);
        }
    }
}
