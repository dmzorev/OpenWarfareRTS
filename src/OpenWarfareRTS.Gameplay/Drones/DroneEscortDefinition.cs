namespace OpenWarfareRTS.Core;

public enum DroneEscortRole { Combat, Engineering, Supply }

public enum DroneDeployment { Airborne, OnDemand, TogglePatrol }

public sealed record DroneEscortDefinition
{
    public string Unit { get; }
    public int Count { get; }
    public int Radius { get; }
    public int ReloadTicks { get; }
    public int RespawnTicks { get; }
    public DroneEscortRole Role { get; }
    public DroneDeployment Deployment { get; }

    public DroneEscortDefinition(string unit, int count, int radius, int reloadTicks = 0, int respawnTicks = 0,
        DroneEscortRole role = DroneEscortRole.Combat, DroneDeployment deployment = DroneDeployment.Airborne)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        if (count is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(count));
        if (radius is < 2048 or > WorldPosition.MaximumExtent) throw new ArgumentOutOfRangeException(nameof(radius));
        if (reloadTicks is < 0 or > 1000000) throw new ArgumentOutOfRangeException(nameof(reloadTicks));
        if (respawnTicks is < 0 or > 1000000) throw new ArgumentOutOfRangeException(nameof(respawnTicks));
        if (!Enum.IsDefined(role) || role != DroneEscortRole.Combat && reloadTicks != 0)
            throw new ArgumentException("Utility escorts do not use combat sorties.", nameof(role));
        if (!Enum.IsDefined(deployment)) throw new ArgumentOutOfRangeException(nameof(deployment));
        Deployment = deployment;
        Unit = unit;
        Count = count;
        Radius = radius;
        ReloadTicks = reloadTicks;
        RespawnTicks = respawnTicks;
        Role = role;
    }

    public bool CanUse(UnitDefinition drone) => drone.DroneEscort is null && drone.Upgrades.Count == 0 &&
        drone.Capturable is null && drone.Flight is { NeedsRunway: false } flight &&
        (Deployment == DroneDeployment.Airborne || flight.Mode == FlightMode.Hover) && (Role switch
        {
            DroneEscortRole.Engineering => flight.Mode == FlightMode.Hover && drone.Ammo is null && drone.ConstructionRange > 0 &&
                drone.Abilities.Any(a => a.Kind == AbilityKind.Capture) && drone.Weapons.Count == 1 &&
                drone.Weapon is { Effect: WeaponEffect.Repair } &&
                drone.Abilities.Any(a => a.Kind == AbilityKind.Weapon && a.Mount == drone.Weapons[0].Id),
            DroneEscortRole.Supply => flight.Mode == FlightMode.Hover && drone.Ammo is null &&
                drone.Supply?.Role == SupplyRole.Truck && drone.Weapons.Count == 0,
            _ => drone.Abilities.Count == 0 && (flight.Mode == FlightMode.ForwardFlight ?
            ReloadTicks == 0 && drone.Ammo is null && drone.Weapons.Count == 0 :
            drone.Weapons.Count == 1 && drone.Weapon is { Effect: WeaponEffect.Damage, MinRange: 0 } &&
            (ReloadTicks == 0 ? drone.Ammo is null : !drone.Weapon.ConsumesSource && drone.Ammo?.Pools is [var pool] &&
                drone.Weapons[0].AmmoPool == pool.Id && drone.Weapons[0].AmmoCost == 1 &&
                drone.OnAmmoDepleted == AmmoDepletion.None && drone.Weapon.Burst == 1))
        });
}
