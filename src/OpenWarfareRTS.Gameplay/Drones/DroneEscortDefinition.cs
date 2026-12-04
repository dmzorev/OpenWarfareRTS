namespace OpenWarfareRTS.Core;

public sealed record DroneEscortDefinition
{
    public string Unit { get; }
    public int Count { get; }
    public int Radius { get; }
    public int ReloadTicks { get; }

    public DroneEscortDefinition(string unit, int count, int radius, int reloadTicks = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        if (count is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(count));
        if (radius is < 2048 or > WorldPosition.MaximumExtent) throw new ArgumentOutOfRangeException(nameof(radius));
        if (reloadTicks is < 0 or > 1000000) throw new ArgumentOutOfRangeException(nameof(reloadTicks));
        Unit = unit;
        Count = count;
        Radius = radius;
        ReloadTicks = reloadTicks;
    }

    public bool CanUse(UnitDefinition drone) => drone.DroneEscort is null && drone.Abilities.Count == 0 &&
        drone.Upgrades.Count == 0 && drone.Capturable is null && drone.Flight is { NeedsRunway: false } flight &&
        (flight.Mode == FlightMode.ForwardFlight ? ReloadTicks == 0 && flight.Ammo == 0 && drone.Weapons.Count == 0 :
            drone.Weapons.Count == 1 && drone.Weapon is { Effect: WeaponEffect.Damage, MinRange: 0, ConsumesSource: false } &&
            (ReloadTicks == 0 ? flight.Ammo == 0 : flight.Ammo == 2 && drone.Weapon.Burst == 1));
}
