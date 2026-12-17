using OpenWarfareRTS.Core.Visibility;
namespace OpenWarfareRTS.Core;

/// <summary>Immutable, typed recipe. Capabilities are optional; this is not an actor's runtime state.</summary>
public sealed record EntityDefinition
{
    public string Id { get; }
    public int VisionRadius { get; }
    public TransitDefinition? Transit { get; }
    public SensorDefinition? Sensors { get; }
    public TerrainConditionDefinition? TerrainConditions { get; }
    public TargetCategories TargetCategories { get; }
    public AmmoDefinition? Ammo { get; }
    public AmmoDepletion OnAmmoDepleted { get; }
    public AmmoSupplierDefinition? AmmoSupplier { get; }
    public VeterancyDefinition? Veterancy { get; }
    internal DamageModifier[] DamageModifiers { get; }
    public FlightDefinition? Flight { get; }
    public AirbaseDefinition? Airbase { get; }
    public DroneEscortDefinition? DroneEscort { get; }
    public int? GuardRadius { get; }
    public HealthDefinition? Health { get; }
    public SpatialDefinition? Spatial { get; }
    public PresentationDefinition? Presentation { get; }
    public ArmamentDefinition? Armament { get; }
    public ProducerDefinition? Production { get; }
    public BuildDefinition? Build { get; }
    public EconomyDefinition? Economy { get; }
    public CapturableDefinition? Capturable { get; }
    public PassengerDefinition? Passenger { get; }
    public TransportDefinition? Transport { get; }
    public int ConstructionRange { get; }
    public int WorkInterval { get; }
    public SupplyDefinition? Supply { get; }
    public IReadOnlyList<UpgradeDefinition> Upgrades { get; }

    public EntityDefinition WithMaxHealth(string id, int maxHealth)
    {
        var health = Health ?? throw new InvalidOperationException("A health variant requires a Health capability.");
        return new(id, new(maxHealth, health.Armor, health.Destruction), Spatial, Presentation, Armament,
            Production, Build, Economy, Capturable, Passenger, Transport, ConstructionRange, Supply, Upgrades,
            TargetCategories, Flight, Airbase, VisionRadius, Sensors, WorkInterval, Transit, TerrainConditions, DroneEscort, GuardRadius, Ammo, OnAmmoDepleted, AmmoSupplier, Veterancy, DamageModifiers);
    }

    public EntityDefinition(string id, HealthDefinition? health = null, SpatialDefinition? spatial = null,
        PresentationDefinition? presentation = null, ArmamentDefinition? armament = null,
        ProducerDefinition? production = null, BuildDefinition? build = null, EconomyDefinition? economy = null, CapturableDefinition? capturable = null, PassengerDefinition? passenger = null, TransportDefinition? transport = null, int constructionRange = 0, SupplyDefinition? supply = null, IEnumerable<UpgradeDefinition>? upgrades = null, TargetCategories? targetCategories = null, FlightDefinition? flight = null, AirbaseDefinition? airbase = null, int visionRadius = 0, SensorDefinition? sensors = null, int workInterval = 1, TransitDefinition? transit = null, TerrainConditionDefinition? terrainConditions = null, DroneEscortDefinition? droneEscort = null, int? guardRadius = null,
        AmmoDefinition? ammo = null, AmmoDepletion onAmmoDepleted = AmmoDepletion.None, AmmoSupplierDefinition? ammoSupplier = null,
        VeterancyDefinition? veterancy = null, IEnumerable<DamageModifier>? damageModifiers = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (visionRadius < 0 || visionRadius > WorldPosition.MaximumExtent || visionRadius > 0 && spatial is null) throw new ArgumentOutOfRangeException(nameof(visionRadius));
        VisionRadius = visionRadius;
        if (transit is not null && (spatial?.Movable != false || health?.Destruction != DestructionPolicy.Destroy || capturable is not null))
            throw new ArgumentException("Transit requires an immobile destructible endpoint with fixed ownership.", nameof(transit));
        Transit = transit;
        if (sensors is not null && spatial is null) throw new ArgumentException("Sensors require spatial capability.", nameof(sensors));
        Sensors = sensors;
        if (terrainConditions is not null && spatial is null) throw new ArgumentException("Terrain conditions require spatial capability.", nameof(terrainConditions));
        TerrainConditions = terrainConditions;
        Veterancy = veterancy;
        DamageModifiers = damageModifiers?.ToArray() ?? [];
        if (DamageModifiers.Length > 32 || DamageModifiers.Any(m => m.Dealt is < 0 or > 1000 || m.Received is < 0 or > 1000))
            throw new ArgumentException("Expected up to 32 damage modifiers with percentages in 0..1000.");
        if (veterancy != null && veterancy.Rules.Any(r => r.Ability != null &&
            armament?.Abilities.Any(a => a.Id == r.Ability) != true))
            throw new ArgumentException("Experience refers to an unknown ability.");
        if (droneEscort is not null && spatial is null) throw new ArgumentException("Drone escorts require a spatial controller.", nameof(droneEscort));
        DroneEscort = droneEscort;
        if (guardRadius is < 0 or > WorldPosition.MaximumExtent) throw new ArgumentOutOfRangeException(nameof(guardRadius));
        GuardRadius = guardRadius;
        TargetCategories = targetCategories ?? TargetCategories.Ground; Flight = flight; Airbase = airbase;
        AmmoDefinition.Validate(ammo, onAmmoDepleted, ammoSupplier, armament, spatial?.Movable == true);
        Ammo = ammo; OnAmmoDepleted = onAmmoDepleted; AmmoSupplier = ammoSupplier;
        if (flight is not null && (spatial?.Movable != true || spatial.Footprint is not null || spatial.Locomotor.Drive.HasValue || health is null || passenger is not null || airbase is not null ||
            supply is not null && supply.Role != SupplyRole.Truck || flight.Mode != FlightMode.Hover &&
            (supply is not null || constructionRange != 0 || armament?.Abilities.Any(a => a.Kind == AbilityKind.Capture) == true)))
            throw new ArgumentException("Aircraft require a mobile body; only hover aircraft can build, capture or haul supply.");
        if (airbase is not null && (spatial is null || health is null ||
            (spatial.Movable ? spatial.Footprint is not null || airbase.RunwayStart is not null :
                spatial.Footprint is null)))
            throw new ArgumentException("Airbases require a structure footprint or a mobile platform without a runway.");
        if (airbase is not null && spatial!.Footprint is { } airbaseFootprint)
        {
            bool Inside(WorldPosition p) => Math.Abs((long)p.X) < airbaseFootprint.HalfWidth && Math.Abs((long)p.Y) < airbaseFootprint.HalfHeight;
            if (airbase.Slots.Any(p => !Inside(p)) || airbase.RunwayStart is { } start && !Inside(start) || airbase.RunwayEnd is { } end && !Inside(end))
                throw new ArgumentException("Airbase slots and runway endpoints must lie inside its footprint.");
        }
        if (constructionRange is < 0 or > WorldPosition.MaximumExtent ||
            (constructionRange > 0 && spatial is null) ||
            (constructionRange == 0 && (production?.Products.Any(p => p.OnSite) == true ||
                armament?.Abilities.Any(a => a.Kind == AbilityKind.Build) == true)))
            throw new ArgumentException("On-site construction requires a spatial builder and a positive range.");
        ConstructionRange = constructionRange;
        if (workInterval is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(workInterval));
        WorkInterval = workInterval;
        Supply = supply;
        if (supply is not null && (spatial is null || health is null ||
            (supply.Role == SupplyRole.Truck ? !spatial.Movable : spatial.Movable) ||
            supply.Role == SupplyRole.Depot && spatial.Footprint is null ||
            supply.Role == SupplyRole.Mine && (capturable is not null ||
                !supply.RemoveWhenEmpty && (spatial.Footprint is null || health.Destruction == DestructionPolicy.Destroy))))
            throw new ArgumentException("Invalid spatial, capture or health capability for supply.");
        if (armament?.Abilities.Any(a => a.Kind == AbilityKind.Harvest) == true && supply?.Role != SupplyRole.Truck)
            throw new ArgumentException("Harvest requires a supply truck.");
        if (droneEscort is { Role: not DroneEscortRole.Combat } escort && (spatial?.Movable != true || flight is not null ||
            (escort.Role == DroneEscortRole.Engineering ? constructionRange <= 0 : supply?.Role != SupplyRole.Truck)))
            throw new ArgumentException("Utility escorts require a mobile ground builder or supply truck matching their role.");
        var variants = (upgrades ?? []).OrderBy(u => u.Id, StringComparer.Ordinal).ToArray();
        if (variants.Length > 8 || variants.Select(u => u.Id).Distinct(StringComparer.Ordinal).Count() != variants.Length ||
            variants.Count(u => u.Default) > 1 ||
            variants.Any(u => u.Group is not null) && (variants.Any(u => u.Group is null) ||
                variants.Where(u => u.ReplaceWeapons).Select(u => u.Group).Distinct().Count() > 1))
            throw new ArgumentException("Up to eight unique upgrades and one default are allowed.");
        foreach (var variant in variants)
        {
            if (variant.DroneEscort is null && presentation?.States.Contains(variant.Id) != true ||
                variant.Mounts.Any(id => armament?.Weapons.Any(w => w.Id == id) != true) ||
                variant.Products.Any(id => production?.Products.Any(p => p.Id == id) != true) ||
                (variant.Seats is not null || variant.PassengerFire is not null) && transport is null ||
                variant.Seats is { } seats && seats < transport!.Slots ||
                variant.ClaimNeutral && (spatial?.Movable != false || health?.Destruction != DestructionPolicy.Neutralize))
                throw new ArgumentException("Upgrade requires a declared visual state and compatible capability references.");
        }
        bool IsEquipment(string? name) => name is null || variants.Any(v => v.Id == name && v.Group is not null);
        if (!IsEquipment(airbase?.RequiredEquipment) || !IsEquipment(sensors?.JamEquipment) ||
            sensors?.Detectors.Any(detector => !IsEquipment(detector.RequiredEquipment)) == true)
            throw new ArgumentException("Airbase and sensor equipment references must name an equipment upgrade.");
        Upgrades = Array.AsReadOnly(variants);
        Economy = economy; Capturable = capturable; Passenger = passenger; Transport = transport;
        if (passenger is not null && (spatial is null || !spatial.Movable || spatial.Footprint is not null || health is null || health.Destruction != DestructionPolicy.Destroy || production?.Queues.Count > 0))
            throw new ArgumentException("Passenger requires a movable unit without a footprint or production.");
        if (transport is not null && (health is null || spatial is null || !spatial.Movable && transport.UnloadDistance != -1))
            throw new ArgumentException("Transport requires health and spatial capability; static transports unload in place.");
        if (transport is { } cargo && (cargo.UsesPickupOrder || cargo.UsesUnloadTransfer) &&
            (cargo.UnloadDistance < 0 || flight is null || flight.Mode == FlightMode.ForwardFlight &&
                (cargo.UsesPickupOrder || cargo.Unloading?.Mode != "parachute")))
            throw new ArgumentException("Configured transfer requires an unload distance. Forward-flight transports only support parachute unloading.");
        if (economy is not null && (spatial is null || spatial.Movable || presentation is null || !presentation.States.Contains(economy.LowPowerState))) throw new ArgumentException("Economy requires an immobile entity and declared lowpower state.");
        if (capturable is not null && (spatial is null || spatial.Movable || health is null || health.Destruction == DestructionPolicy.Invulnerable)) throw new ArgumentException("Capturable requires an immobile attackable entity with health.");
        if (health?.Destruction == DestructionPolicy.Neutralize && capturable is null && supply?.Role != SupplyRole.Mine) throw new ArgumentException("Neutralize requires Capturable.");
        Id = id; Health = health; Spatial = spatial; Presentation = presentation; Build = build;
        Armament = armament is not null && (armament.Weapons.Count > 0 || armament.Abilities.Count > 0) ? armament : null;
        Production = production is not null && (production.Queues.Count > 0 || production.Products.Count > 0) ? production : null;
        if (Armament is not null)
        {
            if (spatial is null) throw new ArgumentException("Armaments require spatial capability.");
            if (presentation is null || Armament.Weapons.Any(m => presentation.AnimationIndex(m.Animation) < 0 ||
                m.Outlets?.Any(outlet => outlet.Animation is { } clip && presentation.AnimationIndex(clip) < 0) == true))
                throw new ArgumentException("Weapon mounts must reference declared semantic animations.");
        }
        if (Production is not null)
        {
            if (Production.Products.Count > 0 && spatial is null) throw new ArgumentException("Physical production requires spatial capability.");
            if (Production.Queues.Any(q => q.WorkingState is not null && (presentation is null || !presentation.States.Contains(q.WorkingState))))
                throw new ArgumentException("Queue working state must be declared by the entity.");
            if (Production.Queues.Any(q => q.ExitAnimation is not null && (presentation is null || presentation.AnimationIndex(q.ExitAnimation) < 0)))
                throw new ArgumentException("Queue exit animation must be declared by the entity.");
        }
        if (Armament is not null && Production is not null && Armament.Abilities.Any(a => Production.Products.Any(p => p.Id == a.Id)))
            throw new ArgumentException("Ability and production action IDs must be distinct.");
    }
}
