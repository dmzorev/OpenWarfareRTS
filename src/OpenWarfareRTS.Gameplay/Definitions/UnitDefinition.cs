using OpenWarfareRTS.Core.Visibility;
using System.Collections.ObjectModel;

namespace OpenWarfareRTS.Core;

/// <summary>Spatial-unit view over a compiled recipe, retaining the existing host/content API.</summary>
public sealed record UnitDefinition
{
    public EntityDefinition Definition { get; }
    public int VisionRadius => Definition.VisionRadius;
    public TransitDefinition? Transit => Definition.Transit;
    public SensorDefinition? Sensors => Definition.Sensors;
    public TargetCategories TargetCategories => Definition.TargetCategories;
    public AmmoDefinition? Ammo => Definition.Ammo;
    public AmmoDepletion OnAmmoDepleted => Definition.OnAmmoDepleted;
    public AmmoSupplierDefinition? AmmoSupplier => Definition.AmmoSupplier;
    public VeterancyDefinition? Veterancy => Definition.Veterancy;
    public FlightDefinition? Flight => Definition.Flight;
    public int AltitudeSpan { get; }
    public bool OrbitalCruise { get; }
    // The full transition is exposed. Turning around mid-flight never grants instant protection.
    public bool InOrbit(int descent) => OrbitalCruise && descent == 0;
    public bool FlightWeaponsEnabled(int descent, bool lowerFlight) =>
        !OrbitalCruise || lowerFlight && descent == AltitudeSpan;
    public TargetCategories AirborneCategories(int descent) =>
        InOrbit(descent) ? TargetCategories.Orbital : Flight!.Categories;
    public AirbaseDefinition? Airbase => Definition.Airbase;
    public DroneEscortDefinition? DroneEscort => Definition.DroneEscort;
    public bool CanSwitchDrones => DefaultUpgrade?.DroneEscort is not null;
    public DroneEscortDefinition? EscortFor(string? upgrade) =>
        DroneEscort ?? (CanSwitchDrones && upgrade is not null ? EscortFor(UpgradeIndex(upgrade)) : null);
    internal DroneEscortDefinition? EscortFor(int upgrade) => upgrade >= 0 ? Upgrades[upgrade].DroneEscort ?? DroneEscort : DroneEscort;
    public int? GuardRadius => Definition.GuardRadius;
    public string Id => Definition.Id;
    public int MaxHealth => Definition.Health!.MaxHealth;
    public string? Armor => Definition.Health!.Armor;
    public ReadOnlyCollection<string> Animations => Definition.Presentation!.Animations;
    public ReadOnlyCollection<string> States => Definition.Presentation!.States;
    public int IdleAnimation { get; }
    public int MoveAnimation { get; }
    public Locomotor Locomotor => Definition.Spatial!.Locomotor;
    public bool Movable => Definition.Spatial!.Movable;
    public BodyShape Body => Definition.Spatial!.Body;
    public FootprintDefinition? Footprint { get; private init; }
    private readonly Lazy<UnitDefinition[]>? _orientations;
    private int QuarterTurns { get; init; }

    public UnitDefinition WithRotation(int quarterTurns)
    {
        if ((uint)quarterTurns > 3 || quarterTurns != 0 && _orientations is null)
            throw new ArgumentOutOfRangeException(nameof(quarterTurns));
        return quarterTurns == QuarterTurns ? this : _orientations!.Value[quarterTurns];
    }
    public ReadOnlyCollection<WeaponMountDefinition> Weapons => (Definition.Armament ?? ArmamentDefinition.Empty).Weapons;
    public WeaponDefinition? Weapon => Weapons.Count == 0 ? null : Weapons[0].Weapon;
    public WeaponDefinition? TerrainSeeker => Weapons.Count == 1 && Weapons[0].Weapon.SeeksOnTerrain ? Weapons[0].Weapon : null;
    public ReadOnlyCollection<AbilityDefinition> Abilities => (Definition.Armament ?? ArmamentDefinition.Empty).Abilities;
    public ReadOnlyCollection<TaskQueueDefinition> TaskQueues => (Definition.Production ?? ProducerDefinition.Empty).Queues;
    public ReadOnlyCollection<ProductionDefinition> Products => (Definition.Production ?? ProducerDefinition.Empty).Products;
    public BuildDefinition? Build => Definition.Build;
    public int ConstructionRange => Definition.ConstructionRange;
    public int WorkInterval => Definition.WorkInterval;
    internal bool WorksAt(long tick, EntityId id) => (tick + id.Value) % WorkInterval == 0;
    public SupplyDefinition? Supply => Definition.Supply;
    public IReadOnlyList<UpgradeDefinition> Upgrades => Definition.Upgrades;
    public UpgradeDefinition? DefaultUpgrade { get; }
    private readonly int _baseMounts;
    private readonly ulong _baseProducts;
    private readonly int[] _variantMounts = [];
    private readonly ulong[] _variantProducts = [];
    private readonly TransportDefinition?[] _variantTransport = [];
    public EconomyDefinition? Economy => Definition.Economy;
    public CapturableDefinition? Capturable => Definition.Capturable;
    public PassengerDefinition? Passenger => Definition.Passenger;
    public TransportDefinition? Transport => Definition.Transport;
    public DestructionPolicy Destruction => Definition.Health!.Destruction;
    internal bool DisableWeaponsOnLowPower { get; }
    internal uint LowPowerVisualMask { get; }
    internal uint WeaponDisableVisualMask { get; }

    public UnitDefinition(EntityDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Health is null || definition.Spatial is null || definition.Presentation is null)
            throw new ArgumentException("The current unit simulation requires health, spatial and semantic presentation capabilities.", nameof(definition));
        Definition = definition;
        if (Abilities.FirstOrDefault(a => a.Kind == AbilityKind.ChangeAltitude) is { LowerAltitude: int lower } change)
        {
            if (Flight is not { Mode: FlightMode.Hover } flight || lower >= flight.CruiseAltitude)
                throw new ArgumentException("ChangeAltitude requires hover flight and a level below cruise altitude.");
            AltitudeSpan = flight.CruiseAltitude - lower;
            OrbitalCruise = change.OrbitalCruise;
        }
        Footprint = definition.Spatial.Footprint;
        if (Footprint is { } footprint)
            _orientations = new(() =>
            {
                var variants = new UnitDefinition[4];
                variants[0] = this;
                for (int turn = 1; turn < variants.Length; turn++)
                {
                    footprint = footprint.TurnClockwise();
                    variants[turn] = this with { Footprint = footprint, QuarterTurns = turn };
                }
                return variants;
            });
        DefaultUpgrade = Upgrades.FirstOrDefault(u => u.Default) ?? (Upgrades.Count == 1 ? Upgrades[0] : null);
        if (Upgrades.Any(upgrade => upgrade.DroneEscort is not null) &&
            (!CanSwitchDrones || DroneEscort is not null || Upgrades.Any(upgrade => upgrade.DroneEscort is null)))
            throw new ArgumentException("Switchable drone upgrades require a default drone and must be the unit's only upgrades.");
        _baseMounts = (1 << Weapons.Count) - 1;
        _baseProducts = Products.Count == 64 ? ulong.MaxValue : (1ul << Products.Count) - 1;
        if (Upgrades.Count > 0)
        {
            _variantMounts = new int[Upgrades.Count];
            _variantProducts = new ulong[Upgrades.Count];
            _variantTransport = new TransportDefinition?[Upgrades.Count];
            for (int u = 0; u < Upgrades.Count; u++)
            {
                for (int m = 0; m < Weapons.Count; m++)
                    if (Upgrades[u].Mounts.Contains(Weapons[m].Id)) _variantMounts[u] |= 1 << m;
                for (int p = 0; p < Products.Count; p++)
                    if (Upgrades[u].Products.Contains(Products[p].Id)) _variantProducts[u] |= 1ul << p;
                if (Transport is { } transport)
                    _variantTransport[u] = new(transport.Accepts, Upgrades[u].Seats ?? transport.Slots,
                        Upgrades[u].PassengerFire ?? transport.FireFromInside, transport.UnloadDistance, transport.External,
                        transport.Loading, transport.Unloading);
                _baseMounts &= ~_variantMounts[u];
                _baseProducts &= ~_variantProducts[u];
            }
        }
        int weaponDisableState = definition.Presentation.States.IndexOf("weapons-disabled");
        if (weaponDisableState >= 0) WeaponDisableVisualMask = 1u << weaponDisableState;
        if (definition.Economy is { } economy)
        {
            DisableWeaponsOnLowPower = economy.DisableWeapons;
            LowPowerVisualMask = definition.Presentation.StateMask(economy.LowPowerState);
        }
        IdleAnimation = definition.Presentation.IdleAnimation;
        MoveAnimation = definition.Presentation.MoveAnimation;
        if (!Movable && MoveAnimation < 0) MoveAnimation = IdleAnimation;
        if (IdleAnimation < 0 || MoveAnimation < 0) throw new ArgumentException("Units require idle and move semantic animations.", nameof(definition));
    }

    public UnitDefinition(string id, int maxHealth, IEnumerable<string>? animations = null, IEnumerable<string>? states = null, Locomotor? locomotor = null, WeaponDefinition? weapon = null, IEnumerable<WeaponMountDefinition>? weapons = null, string? armor = null, bool movable = true, BodyShape? body = null, FootprintDefinition? footprint = null, IEnumerable<AbilityDefinition>? abilities = null, IEnumerable<TaskQueueDefinition>? taskQueues = null, IEnumerable<ProductionDefinition>? products = null, BuildDefinition? build = null, EconomyDefinition? economy = null, CapturableDefinition? capturable = null, DestructionPolicy destruction = DestructionPolicy.Destroy, PassengerDefinition? passenger = null, TransportDefinition? transport = null, int constructionRange = 0, SupplyDefinition? supply = null, IEnumerable<UpgradeDefinition>? upgrades = null, TargetCategories? targetCategories = null, FlightDefinition? flight = null, AirbaseDefinition? airbase = null, int visionRadius = 0, SensorDefinition? sensors = null, int workInterval = 1, TransitDefinition? transit = null, TerrainConditionDefinition? terrainConditions = null, IEnumerable<ConditionalPresentation>? conditionalStates = null, DroneEscortDefinition? droneEscort = null, int? guardRadius = null, int turnRate = 0,
        AmmoDefinition? ammo = null, AmmoDepletion onAmmoDepleted = AmmoDepletion.None, AmmoSupplierDefinition? ammoSupplier = null,
        VeterancyDefinition? veterancy = null, IEnumerable<DamageModifier>? damageModifiers = null)
        : this(Compose(id, maxHealth, animations, states, locomotor, weapon, weapons, armor, movable, body, footprint, abilities, taskQueues, products, build, economy, capturable, destruction, passenger, transport, constructionRange, supply, upgrades, targetCategories, flight, airbase, visionRadius, sensors, workInterval, transit, terrainConditions, conditionalStates, droneEscort, guardRadius, turnRate, ammo, onAmmoDepleted, ammoSupplier, veterancy, damageModifiers)) { }

    private static EntityDefinition Compose(string id, int maxHealth, IEnumerable<string>? animations, IEnumerable<string>? states,
        Locomotor? locomotor, WeaponDefinition? weapon, IEnumerable<WeaponMountDefinition>? weapons, string? armor, bool movable,
        BodyShape? body, FootprintDefinition? footprint, IEnumerable<AbilityDefinition>? abilities,
        IEnumerable<TaskQueueDefinition>? taskQueues, IEnumerable<ProductionDefinition>? products, BuildDefinition? build, EconomyDefinition? economy, CapturableDefinition? capturable, DestructionPolicy destruction, PassengerDefinition? passenger, TransportDefinition? transport, int constructionRange, SupplyDefinition? supply, IEnumerable<UpgradeDefinition>? upgrades, TargetCategories? targetCategories, FlightDefinition? flight, AirbaseDefinition? airbase, int visionRadius, SensorDefinition? sensors, int workInterval, TransitDefinition? transit, TerrainConditionDefinition? terrainConditions, IEnumerable<ConditionalPresentation>? conditionalStates, DroneEscortDefinition? droneEscort, int? guardRadius, int turnRate,
        AmmoDefinition? ammo, AmmoDepletion onAmmoDepleted, AmmoSupplierDefinition? ammoSupplier,
        VeterancyDefinition? veterancy, IEnumerable<DamageModifier>? damageModifiers)
    {
        if (weapon is not null && weapons is not null) throw new ArgumentException("Use either a single weapon or mounts.");
        return new(id, new(maxHealth, armor, destruction), new(locomotor, movable, body, footprint, turnRate), new(animations, states, conditionalStates),
            new(weapons ?? (weapon is null ? [] : [new WeaponMountDefinition("main", weapon)]), abilities), new(taskQueues, products), build, economy, capturable, passenger, transport, constructionRange, supply, upgrades, targetCategories, flight, airbase, visionRadius, sensors, workInterval, transit, terrainConditions, droneEscort, guardRadius, ammo, onAmmoDepleted, ammoSupplier, veterancy, damageModifiers);
    }

    public void WriteState(BinaryWriter writer)
    {
        if (DroneEscort is { } escort)
        {
            writer.Write(-41); writer.Write(escort.Unit); writer.Write(escort.Count); writer.Write(escort.Radius);
            if (escort.ReloadTicks != 0) { writer.Write(-43); writer.Write(escort.ReloadTicks); }
            if (escort.RespawnTicks != 0) { writer.Write(-44); writer.Write(escort.RespawnTicks); }
            if (escort.Role != DroneEscortRole.Combat) { writer.Write(-45); writer.Write((int)escort.Role); }
            if (escort.Deployment != DroneDeployment.Airborne) { writer.Write(-46); writer.Write((int)escort.Deployment); }
        }
        if (Definition.Spatial!.TurnRate != 0) { writer.Write(-47); writer.Write(Definition.Spatial.TurnRate); }
        if (GuardRadius is int radius) { writer.Write(-42); writer.Write(radius); }
        var conditions = Definition.Presentation!.ConditionalStates;
        if (Definition.TerrainConditions is not null || conditions.Length != 0)
        {
            writer.Write(-40);
            writer.Write(Definition.TerrainConditions is not null);
            Definition.TerrainConditions?.Write(writer);
            writer.Write(conditions.Length);
            foreach (var (mask, condition, idle, move) in conditions)
            {
                writer.Write(mask);
                condition.Write(writer);
                writer.Write(idle);
                writer.Write(move);
            }
        }
        if (Transport?.External == true) { writer.Write(-37); writer.Write(TransportDefinition.ExternalTransferClearance); }
        if (Transport is { } cargo && (cargo.Loading is not null || cargo.Unloading is not null))
        {
            writer.Write(-38);
            writer.Write(cargo.Loading is not null); cargo.Loading?.Write(writer);
            writer.Write(cargo.Unloading is not null); cargo.Unloading?.Write(writer);
        }
        if (Transit is { } transit) { writer.Write(-39); transit.Write(writer); }
        if (WorkInterval != 1) { writer.Write(-36); writer.Write(WorkInterval); }
        if (Sensors is { } sensors) { writer.Write(-30); sensors.WriteState(writer); }
        if (VisionRadius > 0) { writer.Write(-29); writer.Write(VisionRadius); }
        TargetCategories.Write(writer); writer.Write(Flight is not null); Flight?.Write(writer);
        if (Ammo is not null)
        {
            writer.Write(-59); writer.Write(Ammo.Pools.Count);
            foreach (var pool in Ammo.Pools) { writer.Write(pool.Id); writer.Write(pool.Capacity); }
            writer.Write((int)OnAmmoDepleted);
        }
        if (Veterancy != null) { writer.Write(-90); Veterancy.Write(writer); }
        if (Definition.DamageModifiers.Length != 0)
        {
            writer.Write(-91);
            writer.Write(Definition.DamageModifiers.Length);
            foreach (var modifier in Definition.DamageModifiers)
            {
                writer.Write(modifier.Dealt); writer.Write(modifier.Received);
                writer.Write(modifier.Condition != null); modifier.Condition?.Write(writer);
            }
        }
        if (AmmoSupplier is { } supplier)
        { writer.Write(-60); writer.Write(supplier.Radius); writer.Write(supplier.IntervalTicks); writer.Write(supplier.Amount); writer.Write(supplier.ResponseRadius); }
        writer.Write(Airbase is not null); Airbase?.Write(writer);
        if (Weapons.Any(m => m.SurfaceOnly))
        { writer.Write(-48); foreach (var mount in Weapons) writer.Write(mount.SurfaceOnly); }
        writer.Write(Id); writer.Write(ConstructionRange); writer.Write((int)Destruction); writer.Write(Economy is not null);
        if (Economy is { } e) { writer.Write(e.Energy); writer.Write(e.Income); writer.Write(e.Interval); writer.Write(e.LowPowerState); writer.Write(e.DisableWeapons); }
        writer.Write(Capturable is not null); if (Capturable is { } c) writer.Write(c.Ticks ?? 0);
        writer.Write(Passenger is not null);
        if (Passenger is { } passenger) { writer.Write(passenger.Type); writer.Write(passenger.Slots); }
        writer.Write(Transport is not null);
        if (Transport is { } transport)
        {
            writer.Write(transport.Slots); writer.Write(transport.FireFromInside); writer.Write(transport.UnloadDistance);
            writer.Write(transport.Accepts.Count);
            foreach (var type in transport.Accepts) writer.Write(type);
        }
        writer.Write(MaxHealth); Locomotor.WriteState(writer); writer.Write(Armor ?? ""); writer.Write(Movable);
        writer.Write(Footprint is not null); Footprint?.WriteState(writer);
        writer.Write(Weapons.Count);
        foreach (var mount in Weapons)
        {
            writer.Write(mount.Id); writer.Write(mount.Animation); writer.Write(mount.FireWhileMoving); writer.Write(mount.FireFromTransport);
            if (mount.AmmoPool is not null)
            { writer.Write(-58); writer.Write(mount.AmmoPool); writer.Write((int)mount.AmmoConsumption); writer.Write(mount.AmmoCost); }
            if (mount.TurnRate != 0) { writer.Write(-38); writer.Write(mount.TurnRate); }
            if (mount.Outlets is { Count: > 0 } outlets)
            {
                writer.Write(-54); writer.Write(outlets.Count);
                foreach (var outlet in outlets)
                {
                    writer.Write(outlet.Right); writer.Write(outlet.Forward); writer.Write(outlet.Height);
                    writer.Write(outlet.Animation ?? ""); writer.Write(outlet.BodyRelative);
                }
                if (mount.OutletCycle != OutletCycle.PerShot) { writer.Write(-55); writer.Write((int)mount.OutletCycle); }
                if (mount.OutletPivot != default)
                {
                    writer.Write(-56); writer.Write(mount.OutletPivot.X);
                    writer.Write(mount.OutletPivot.Y); writer.Write(mount.OutletPivot.Elevation);
                }
            }
            mount.Weapon.WriteState(writer);
        }
        writer.Write(Build is not null); Build?.Write(writer);
        writer.Write(Abilities.Count); foreach (var a in Abilities)
        {
            writer.Write(a.Id); writer.Write(a.Mount); writer.Write(a.GroundTarget); writer.Write(a.AutoCast); writer.Write((int)a.Kind); writer.Write(a.Range);
            if (a.AmmoPool is not null) { writer.Write(-61); writer.Write(a.AmmoPool); writer.Write(a.AmmoCost); }
            if (a.Kind == AbilityKind.ChangeAltitude) writer.Write(a.OrbitalCruise ? -a.LowerAltitude!.Value : a.LowerAltitude!.Value);
            if (a.Kind == AbilityKind.Deploy) { writer.Write(a.DeployUnit!); writer.Write(a.Cost); }
            if (a.Kind == AbilityKind.Recon) { writer.Write(a.DurationTicks); writer.Write(a.CooldownTicks); }
            if (a.Kind == AbilityKind.Submerge) { writer.Write(a.SubmergeTerrain!.Value); writer.Write(a.DurationTicks); }
        }
        writer.Write(TaskQueues.Count);
        foreach (var q in TaskQueues)
        {
            writer.Write(q.Id);
            // Capacity is positive. Keep existing fingerprints byte-identical for ordinary queues.
            if (q.DeliveryAircraft != null) { writer.Write(int.MinValue); writer.Write(q.DeliveryAircraft); }
            if (q.DeliveryTicks > 0) writer.Write(-q.DeliveryTicks);
            writer.Write(q.Capacity); writer.Write((int)q.Payment);
            writer.Write(q.Exit.X); writer.Write(q.Exit.Y); writer.Write(q.ExitSearchRadius);
            writer.Write(q.WorkingState is not null); if (q.WorkingState is not null) writer.Write(q.WorkingState);
            writer.Write(q.ExitAnimation is not null); if (q.ExitAnimation is not null) writer.Write(q.ExitAnimation);
            writer.Write(q.ExitAnimationTicks);
        }
        writer.Write(Products.Count); foreach (var p in Products) { writer.Write(p.Id); writer.Write(p.Unit); writer.Write(p.Queue); writer.Write(p.Override is not null); p.Override?.Write(writer); writer.Write(p.OnSite); }
        writer.Write(Animations.Count); foreach (var name in Animations) writer.Write(name);
        writer.Write(States.Count); foreach (var name in States) writer.Write(name);
        writer.Write(Upgrades.Count); foreach (var upgrade in Upgrades) upgrade.Write(writer);
        writer.Write(Supply is not null);
        if (Supply is { } supply)
        {
            // Keep the original bytes for definitions that use the default stock and depletion policy.
            bool extended = supply.RemoveWhenEmpty || supply.InitialAmount != supply.Capacity;
            writer.Write((int)supply.Role | (extended ? 0x100 : 0) |
                (supply.Container != null ? 0x200 : 0) | (supply.DropUnit != null ? 0x400 : 0) | (supply.Lane != null ? 0x800 : 0));
            writer.Write(supply.Capacity);
            if (extended)
            {
                writer.Write(supply.InitialAmount);
                writer.Write(supply.RemoveWhenEmpty);
            }
            if (supply.Container is { } container)
            {
                writer.Write(container.Size); writer.Write(container.ProductionTicks);
                writer.Write(container.LoadTicks); writer.Write(container.LifetimeTicks);
            }
            if (supply.DropUnit != null) writer.Write(supply.DropUnit);
            if (supply.Lane is { } lane)
            {
                writer.Write(lane.PickupX); writer.Write(lane.OffsetY); writer.Write(lane.CycleTicks);
            }
        }
    }
    internal TransportDefinition? TransportFor(int upgrade) => upgrade < 0 ? Transport : _variantTransport[upgrade];
    public TransportDefinition? TransportFor(string? upgrade) => TransportFor(UpgradeIndex(upgrade));
    public bool MountEnabled(int mount, string? upgrade) => (EnabledMounts(UpgradeIndex(upgrade)) & (1 << mount)) != 0;
    public bool MountEnabled(int mount, in EntityPose pose) =>
        FlightWeaponsEnabled(pose.Flight.Descent, pose.Flight.LowerFlight) &&
        MountEnabled(mount, pose.Upgrade, pose.Submergence.Depth >= 0.75f);
    public bool MountEnabled(int mount, UpgradePose upgrade, bool submerged = false) =>
        (!submerged || !Weapons[mount].SurfaceOnly) &&
        (EnabledMounts(upgrade.Equipment == 0 ? UpgradeIndex(upgrade.Completed) : EncodeEquipment(upgrade.Equipment)) & (1 << mount)) != 0;

    // Negative values below -1 encode independent equipment slots in the existing snapshot field.
    internal static int EncodeEquipment(int mask) => -2 - mask;
    internal static int EquipmentOf(int completed) => completed < -1 ? -2 - completed : 0;

    public bool HasEquipment(string id, UpgradePose pose) =>
        UpgradeIndex(id) is >= 0 and var i && (pose.Equipment & (1 << i)) != 0;
    public bool CanInstall(UpgradeDefinition upgrade, UpgradePose pose) => upgrade.Group is { } group
        ? !Upgrades.Where((_, i) => (pose.Equipment & (1 << i)) != 0).Any(u => u.Group == group)
        : pose.Completed is null || upgrade.DroneEscort is not null && pose.Completed != upgrade.Id;

    internal int EnabledMounts(int upgrade)
    {
        if (upgrade >= 0) return _variantMounts[upgrade] | (Upgrades[upgrade].ReplaceWeapons ? 0 : _baseMounts);
        int equipment = EquipmentOf(upgrade);
        if (equipment == 0) return _baseMounts;
        int extra = 0;
        bool replace = false;
        for (int i = 0; i < Upgrades.Count; i++)
            if ((equipment & (1 << i)) != 0)
            {
                extra |= _variantMounts[i];
                replace |= Upgrades[i].ReplaceWeapons;
            }
        return extra | (replace ? 0 : _baseMounts);
    }

    internal bool ProductEnabled(int product, int upgrade)
    {
        ulong bit = 1ul << product;
        if ((_baseProducts & bit) != 0) return true;
        if (upgrade >= 0) return (_variantProducts[upgrade] & bit) != 0;
        int equipment = EquipmentOf(upgrade);
        for (int i = 0; equipment != 0 && i < _variantProducts.Length; i++, equipment >>= 1)
            if ((equipment & 1) != 0 && (_variantProducts[i] & bit) != 0) return true;
        return false;
    }

    public bool ProductEnabled(string product, string? upgrade) => ProductEnabled(product, UpgradeIndex(upgrade));

    public bool ProductEnabled(string product, UpgradePose upgrade) =>
        ProductEnabled(product, upgrade.Equipment == 0 ? UpgradeIndex(upgrade.Completed) : EncodeEquipment(upgrade.Equipment));

    private bool ProductEnabled(string product, int upgrade)
    {
        int index = 0;
        while (index < Products.Count && Products[index].Id != product) index++;
        return index < Products.Count && ProductEnabled(index, upgrade);
    }

    internal int UpgradeIndex(string? id)
    {
        for (int i = 0; i < Upgrades.Count; i++) if (Upgrades[i].Id == id) return i;
        return -1;
    }

    public int AnimationIndex(string name) => Definition.Presentation!.AnimationIndex(name);
    public bool IsMovementAnimation(int animation)
    {
        if (animation == MoveAnimation) return true;
        if (animation >= 0)
            foreach (var rule in Definition.Presentation!.ConditionalStates)
                if (rule.Move == animation) return true;
        return false;
    }
    public uint StateMask(string name) => Definition.Presentation!.StateMask(name);
    public uint AllowedStateMask => Definition.Presentation!.AllowedStateMask;
}
