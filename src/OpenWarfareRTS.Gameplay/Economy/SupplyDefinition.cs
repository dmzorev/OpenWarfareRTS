using System.Text.Json.Serialization;

namespace OpenWarfareRTS.Core;

public enum SupplyRole { Truck, Mine, Depot }

// Timed sources expose one indivisible load. A finite lifetime denotes loose cargo.
public sealed record ContainerDefinition(int Size, int ProductionTicks, int LoadTicks, int LifetimeTicks = 0);

public sealed record SupplyDefinition
{
    public SupplyRole Role { get; }
    public int Capacity { get; }
    public int InitialAmount { get; }
    public bool RemoveWhenEmpty { get; }
    public ContainerDefinition? Container { get; }
    public string? DropUnit { get; }

    public SupplyDefinition(SupplyRole role, int capacity = 0, int? initialAmount = null, bool removeWhenEmpty = false,
        ContainerDefinition? container = null, string? dropUnit = null)
    {
        if (!Enum.IsDefined(role) || capacity is < 0 or > 1000000 ||
            (role == SupplyRole.Depot ? capacity != 0 : capacity == 0))
            throw new ArgumentException("Supply trucks and mines require a positive capacity. Depots have no capacity.");
        Role = role;
        Capacity = capacity;
        if ((initialAmount.HasValue || removeWhenEmpty) && role != SupplyRole.Mine)
            throw new ArgumentException("Only mines can set a starting stock or disappear when empty.");
        if (initialAmount is { } amount && (amount < 1 || amount > capacity))
            throw new ArgumentOutOfRangeException(nameof(initialAmount));
        InitialAmount = initialAmount ?? capacity;
        RemoveWhenEmpty = removeWhenEmpty;
        if (container is { } c && (role != SupplyRole.Mine || c.Size < 1 || c.Size > capacity ||
            c.LoadTicks < 1 || c.ProductionTicks < 0 || c.LifetimeTicks < 0 ||
            (c.LifetimeTicks > 0 ? !removeWhenEmpty || c.ProductionTicks != 0 || c.Size != capacity : c.ProductionTicks == 0)))
            throw new ArgumentException("A container needs a mine, size, loading duration and either production or a loose cargo lifetime.");
        if (dropUnit != null && (string.IsNullOrWhiteSpace(dropUnit) || role != SupplyRole.Truck))
            throw new ArgumentException("Only a truck may drop a cargo unit.");
        Container = container;
        DropUnit = dropUnit;
    }
}

public readonly record struct SupplyPose(int Amount, int Capacity, bool Automatic, EntityId Mine, EntityId Depot,
    EntityId Station)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ContainerPose Container { get; init; }
}

public readonly record struct ContainerPose(int Production, EntityId Loader, int Loading);

public readonly record struct SupplySourcePose(EntityId Id, int UnitType, WorldPosition Position, int Amount, int Capacity);
