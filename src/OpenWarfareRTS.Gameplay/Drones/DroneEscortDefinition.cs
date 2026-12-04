namespace OpenWarfareRTS.Core;

public sealed record DroneEscortDefinition
{
    public string Unit { get; }
    public int Count { get; }
    public int Radius { get; }

    public DroneEscortDefinition(string unit, int count, int radius)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        if (count is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(count));
        if (radius is < 2048 or > WorldPosition.MaximumExtent) throw new ArgumentOutOfRangeException(nameof(radius));
        Unit = unit;
        Count = count;
        Radius = radius;
    }

    public bool CanUse(UnitDefinition drone) => drone.DroneEscort is null && drone.Flight is { Mode: FlightMode.Hover, Ammo: 0 } &&
        drone.Weapons.Count == 1 && drone.Weapon is { Effect: WeaponEffect.Damage, MinRange: 0, ConsumesSource: false } &&
        drone.Abilities.Count == 0 && drone.Upgrades.Count == 0 && drone.Capturable is null;
}
