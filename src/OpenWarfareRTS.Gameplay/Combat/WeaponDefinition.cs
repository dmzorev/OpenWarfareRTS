using System.Text.Json.Serialization;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core.Combat;

public enum ProjectileKind { Hitscan, Cannon, Missile, Grenade }
public enum ProjectileTrajectory { Planar, Direct, Arc, Ballistic, Cruise }
public enum WeaponEffect { Damage, Repair, Designate }
public enum OutletCycle { PerShot, PerBurst }

public sealed record InterceptableProjectile(int Health, string Armor, TargetCategories Categories, int Radius, string RadarSignature);

/// <summary>Gameplay only. Distances are fixed world units, durations are simulation ticks, modifiers are percent.</summary>
public sealed record WeaponDefinition
{
    public const int MaximumRange = WorldPosition.MaximumExtent;
    public const int MaximumTravelLimit = 2 * MaximumRange;
    public string Id { get; }
    public IReadOnlyList<WeaponBonus> Bonuses { get; }
    private readonly int _rangeIncrease;
    internal bool ModifiesRange { get; }
    internal int SearchRadius(int range) => _rangeIncrease == 0 ? range :
        WeaponModifiers.Scale(range, _rangeIncrease, MaximumRange);
    public InterceptableProjectile? Interceptable { get; }
    public bool TrackRadar { get; }
    public byte? RequiredTerrain { get; }
    public TargetCategories Targets { get; }
    public TargetCategories? ExcludedTargets { get; }
    public ProjectileTrajectory Trajectory { get; }
    public bool SpatialTrajectory => Trajectory != ProjectileTrajectory.Planar;
    public bool HasFlightProfile => Trajectory is ProjectileTrajectory.Arc or ProjectileTrajectory.Ballistic or ProjectileTrajectory.Cruise;
    public int TrajectoryHeight { get; }
    /// <summary>Initial tangent of a direct or arcing shot, in world axes.</summary>
    public WorldPosition LaunchTangent(WorldPosition from, WorldPosition to) =>
        new(to.X - from.X, to.Y - from.Y, to.Elevation - from.Elevation +
            (Trajectory == ProjectileTrajectory.Arc ? 4 * TrajectoryHeight : 0));
    public int VerticalLaunchTicks { get; }
    public bool SeeksOnTerrain { get; }
    public bool BowLaunch { get; }
    public bool Homing { get; }
    public int StrafeLength { get; }
    public int ScatterRadius { get; }
    public int LaunchFan { get; }
    public SensorDisplay MinimumContact { get; }
    public int Range { get; }
    public int MinRange { get; }
    public int AcquireRange { get; }
    public int Damage { get; }
    public int CooldownTicks { get; }
    public int WindupTicks { get; }
    public int Burst { get; }
    public int BurstIntervalTicks { get; }
    public int AnimationTicks { get; }
    public ProjectileKind Projectile { get; }
    public WeaponEffect Effect { get; }
    public int ProjectileSpeed { get; }
    public int TravelLimit { get; }
    public int SplashRadius { get; }
    public bool ConsumesSource { get; }
    private readonly SortedList<string, int> _modifiers = new(StringComparer.Ordinal);
    public bool FriendlyFire { get; }
    public int PassengerDamage { get; }
    public bool PassengerDamageSpill { get; }
    public WeaponDefinition(int range, int acquireRange, int damage, int cooldownTicks, int windupTicks = 2,
        string id = "weapon", ProjectileKind projectile = ProjectileKind.Hitscan, WeaponEffect effect = WeaponEffect.Damage,
        int projectileSpeed = 256, int? travelLimit = null, int splashRadius = 0,
        int burst = 1, int burstIntervalTicks = 2, int animationTicks = 4,
        bool friendlyFire = false, int passengerDamage = 0, bool passengerDamageSpill = false, TargetCategories? targets = null, bool spatialTrajectory = false, TargetCategories? excludedTargets = null,
        SensorDisplay? minimumContact = null, ProjectileTrajectory? trajectory = null,
        int? trajectoryHeight = null, bool? homing = null, int scatterRadius = 0, int launchFan = 0,
        int minRange = 0, bool consumesSource = false, IReadOnlyDictionary<string, int>? modifiers = null,
        InterceptableProjectile? interceptable = null, bool trackRadar = false, byte? requiredTerrain = null,
        int verticalLaunchTicks = 0, bool seeksOnTerrain = false, bool bowLaunch = false, int strafeLength = 0, IEnumerable<WeaponBonus>? bonuses = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Targets = targets ?? TargetCategories.Ground; ExcludedTargets = excludedTargets;
        Trajectory = trajectory ?? (spatialTrajectory ? ProjectileTrajectory.Direct : ProjectileTrajectory.Planar);
        TrajectoryHeight = trajectoryHeight ?? (Trajectory switch
        {
            ProjectileTrajectory.Arc => 2048,
            ProjectileTrajectory.Ballistic => 4096,
            ProjectileTrajectory.Cruise => 1536,
            _ => 0,
        });
        Homing = homing ?? projectile == ProjectileKind.Missile;
        if (strafeLength is < 0 or > 16384 || strafeLength > 0 &&
            (burst < 2 || projectile != ProjectileKind.Hitscan || effect != WeaponEffect.Damage || !SpatialTrajectory))
            throw new ArgumentOutOfRangeException(nameof(strafeLength), "StrafeLength requires a spatial hitscan burst.");
        StrafeLength = strafeLength;
        if (scatterRadius is < 0 or > 8192 || scatterRadius > 0 && effect != WeaponEffect.Damage)
            throw new ArgumentOutOfRangeException(nameof(scatterRadius), "ScatterRadius requires a damage weapon and a radius in 0..8192.");
        if (launchFan is < 0 or > 1000 || launchFan > 0 && (projectile == ProjectileKind.Hitscan || burst < 2 || bowLaunch))
            throw new ArgumentOutOfRangeException(nameof(launchFan), "LaunchFan requires a projectile burst with a spread in 0..1000 and no bow launch.");
        if (verticalLaunchTicks is < 0 or > 16 || verticalLaunchTicks > 0 &&
            (projectile == ProjectileKind.Hitscan || !SpatialTrajectory || requiredTerrain.HasValue))
            throw new ArgumentException("VerticalLaunchTicks requires a spatial projectile that can leave the surface.");
        VerticalLaunchTicks = verticalLaunchTicks;
        ScatterRadius = scatterRadius; LaunchFan = launchFan;
        MinimumContact = minimumContact ?? DefaultContact(effect);
        if (range is < 512 or > MaximumRange) throw new ArgumentOutOfRangeException(nameof(range), $"Weapon range must be in 512..{MaximumRange}.");
        if (minRange < 0 || minRange > range)
            throw new ArgumentOutOfRangeException(nameof(minRange), $"Minimum range must be in 0..{range}.");
        if (acquireRange < range || acquireRange > MaximumRange)
            throw new ArgumentOutOfRangeException(nameof(acquireRange), $"Acquisition range must be in {range}..{MaximumRange}.");
        var rules = bonuses?.OrderBy(b => b.Id, StringComparer.Ordinal).ToArray() ?? [];
        if (rules.Length > 32 || rules.Length != 0 && effect != WeaponEffect.Damage)
            throw new ArgumentException("At most 32 bonuses are supported on damage weapons.");
        for (int i = 0; i < rules.Length; i++)
        {
            var bonus = rules[i];
            bonus.Validate();
            if (i > 0 && bonus.Id == rules[i - 1].Id) throw new ArgumentException("Duplicate weapon bonus " + bonus.Id);
            ModifiesRange |= bonus.RangePercent != 100;
            _rangeIncrease += Math.Max(0, bonus.RangePercent - 100);
        }
        Bonuses = Array.AsReadOnly(rules);
        // Keep explicit fuel limits independent. Default projectiles must reach boosted targets.
        int travel = travelLimit ?? Math.Max(16384, 2 * SearchRadius(range));
        if (travel < range || travel > MaximumTravelLimit)
            throw new ArgumentOutOfRangeException(nameof(travelLimit), $"Projectile travel limit must be in {range}..{MaximumTravelLimit}.");
        if (damage is < 0 or > 1000000 || damage == 0 && passengerDamage == 0 && effect != WeaponEffect.Designate ||
            cooldownTicks is < 1 or > 1000000 || windupTicks is < 0 or > 1000 || burst is < 1 or > 64 ||
            burstIntervalTicks is < 1 or > 10000 || animationTicks is < 1 or > 1000 ||
            projectileSpeed is < 1 or > 4096 || splashRadius is < 0 or > 8192 ||
            passengerDamage is < 0 or > 1000000 || passengerDamageSpill && passengerDamage == 0 ||
            !Enum.IsDefined(projectile) || !Enum.IsDefined(Trajectory) || spatialTrajectory && Trajectory != ProjectileTrajectory.Direct ||
            Homing && projectile != ProjectileKind.Missile ||
            (HasFlightProfile ? projectile == ProjectileKind.Hitscan || TrajectoryHeight is < 1 or > 16384 : trajectoryHeight.HasValue) ||
            !Enum.IsDefined(effect) || !Enum.IsDefined(MinimumContact) ||
            effect == WeaponEffect.Designate && (damage != 0 || passengerDamage != 0 || minRange != 0 || projectile != ProjectileKind.Hitscan) ||
            effect == WeaponEffect.Repair && (projectile != ProjectileKind.Hitscan || splashRadius != 0 || friendlyFire || passengerDamage != 0 || MinimumContact != SensorDisplay.Visible))
            throw new ArgumentException("Invalid weapon range, timing, projectile or effect parameters.");
        Id = id; Range = range; MinRange = minRange; AcquireRange = acquireRange; Damage = damage; CooldownTicks = cooldownTicks; WindupTicks = windupTicks;
        Projectile = projectile; Effect = effect; ProjectileSpeed = projectileSpeed; TravelLimit = travel; SplashRadius = splashRadius;
        Burst = burst; BurstIntervalTicks = burstIntervalTicks; AnimationTicks = animationTicks;
        FriendlyFire = friendlyFire; PassengerDamage = passengerDamage; PassengerDamageSpill = passengerDamageSpill;
        if (consumesSource && (effect != WeaponEffect.Damage || projectile != ProjectileKind.Hitscan || burst != 1))
            throw new ArgumentException("ConsumesSource requires a single hitscan damage effect.", nameof(consumesSource));
        ConsumesSource = consumesSource;
        if (interceptable is not null && (projectile == ProjectileKind.Hitscan || interceptable.Health is <= 0 or > 1000000 ||
            interceptable.Radius is <= 0 or > 4096 || string.IsNullOrWhiteSpace(interceptable.Armor) || string.IsNullOrWhiteSpace(interceptable.RadarSignature)))
            throw new ArgumentException("Interceptable projectiles need health, armor, a collision radius and a radar signature.", nameof(interceptable));
        if (trackRadar && (Effect != WeaponEffect.Damage || projectile != ProjectileKind.Missile || !Homing || !SpatialTrajectory ||
            HasFlightProfile || interceptable is not null))
            throw new ArgumentException("Radar tracking requires a guided spatial missile capable of attacking contacts.", nameof(trackRadar));
        Interceptable = interceptable;
        TrackRadar = trackRadar;
        if (seeksOnTerrain && (!requiredTerrain.HasValue || !ConsumesSource || WindupTicks != 0))
            throw new ArgumentException("Terrain seekers require a terrain and an immediate consumable weapon.");
        if (requiredTerrain.HasValue && !seeksOnTerrain &&
            (Projectile != ProjectileKind.Cannon || Trajectory != ProjectileTrajectory.Direct || Effect != WeaponEffect.Damage))
            throw new ArgumentException("Terrain-bound weapons require a direct cannon projectile.", nameof(requiredTerrain));
        SeeksOnTerrain = seeksOnTerrain;
        if (bowLaunch && (!requiredTerrain.HasValue || Projectile != ProjectileKind.Cannon || Trajectory != ProjectileTrajectory.Direct))
            throw new ArgumentException("BowLaunch requires a terrain-bound direct projectile.", nameof(bowLaunch));
        BowLaunch = bowLaunch;
        RequiredTerrain = requiredTerrain;
        if (modifiers is not null)
            foreach (var (armor, percent) in modifiers)
            {
                if (string.IsNullOrWhiteSpace(armor) || percent is < 0 or > 1000)
                    throw new ArgumentException("Expected an armor name and a modifier in 0..1000.", nameof(modifiers));
                if (percent != 100) _modifiers.Add(armor, percent);
            }
    }
    public int Modifier(string? armor) => armor is not null && _modifiers.TryGetValue(armor, out int percent) ? percent : 100;
    internal bool BelowMinimum(long distanceSquared) => distanceSquared < (long)MinRange * MinRange;
    public bool CanTarget(TargetCategories categories) => Targets.Intersects(categories) && ExcludedTargets?.Intersects(categories) != true;
    private static SensorDisplay DefaultContact(WeaponEffect effect) =>
        effect == WeaponEffect.Repair ? SensorDisplay.Visible : SensorDisplay.Affiliated;

    public bool CanAttackContact(SensorDisplay level) => Effect != WeaponEffect.Repair && level >= MinimumContact;

    public bool MatchesContactType(UnitDefinition? type, bool orbital = false) => type is null ||
        type.Destruction != DestructionPolicy.Invulnerable && CanTarget(orbital ? TargetCategories.Orbital : type.Flight?.Categories ?? type.TargetCategories) &&
        Modifier(type.Armor) > 0;

    private static readonly TargetCategories Air = new(["air"]);
    private static readonly TargetCategories Ship = new(["ground", "ship"]);
    private static readonly TargetCategories AirDrone = new(["air", "drone"]);
    private static readonly TargetCategories Helicopter = new(["air", "helicopter"]);
    private static readonly TargetCategories Plane = new(["air", "plane", "airplane"]);
    private static readonly TargetCategories Munition = new(["munition"]);

    public bool CanAttackContact(ContactKnowledge contact)
    {
        if (!CanAttackContact(contact.Level)) return false;
        if (contact.Orbital) return CanTarget(TargetCategories.Orbital);
        if (contact.Class == ContactClass.Munition) return TrackRadar && CanTarget(Munition);
        if (TrackRadar && !contact.Airborne) return false;
        // Exact types are checked against the catalog by MatchesContactType.
        if (contact.UnitType.HasValue) return true;
        return CanTarget(ContactCategories(contact.Class));
    }

    internal static TargetCategories ContactCategories(ContactClass category) => category switch
    {
        ContactClass.Orbital or ContactClass.UnknownOrbital => TargetCategories.Orbital,
        ContactClass.Munition => Munition,
        ContactClass.UnknownAir or ContactClass.Aircraft => Air,
        ContactClass.AirDrone => AirDrone,
        ContactClass.Helicopter => Helicopter,
        ContactClass.Plane => Plane,
        ContactClass.Ship => Ship,
        _ => TargetCategories.Ground
    };

    public bool CanDesignateContact(ContactKnowledge mark) =>
        mark.Class != ContactClass.Munition && CanAttackContact(mark) && (!mark.Airborne || CanTarget(mark.Orbital ? TargetCategories.Orbital : Air));

    public void WriteState(BinaryWriter writer)
    {
        if (Bonuses.Count > 0)
        {
            writer.Write(-62); writer.Write(Bonuses.Count);
            foreach (var bonus in Bonuses) bonus.Write(writer);
        }
        if (RequiredTerrain is byte terrain) { writer.Write(-39); writer.Write(terrain); }
        if (TrackRadar) writer.Write(-36);
        if (Interceptable is { } shot)
        {
            writer.Write(-37); writer.Write(shot.Health); writer.Write(shot.Armor); shot.Categories.Write(writer);
            writer.Write(shot.Radius); writer.Write(shot.RadarSignature);
        }
        if (ConsumesSource) writer.Write(-35);
        if (MinRange != 0) { writer.Write(-34); writer.Write(MinRange); }
        if (StrafeLength != 0) { writer.Write(-57); writer.Write(StrafeLength); }
        if (ScatterRadius != 0 || LaunchFan != 0) { writer.Write(-33); writer.Write(ScatterRadius); writer.Write(LaunchFan); }
        if (MinimumContact != DefaultContact(Effect)) { writer.Write(-31); writer.Write((byte)MinimumContact); }
        if (HasFlightProfile || Homing != (Projectile == ProjectileKind.Missile))
        { writer.Write(-32); writer.Write((byte)Trajectory); writer.Write(TrajectoryHeight); writer.Write(Homing); }
        if (VerticalLaunchTicks != 0) { writer.Write(-50); writer.Write(VerticalLaunchTicks); }
        if (SeeksOnTerrain) writer.Write(-51);
        if (BowLaunch) writer.Write(-53);
        Targets.Write(writer); writer.Write(ExcludedTargets is not null); ExcludedTargets?.Write(writer); writer.Write(SpatialTrajectory);
        writer.Write(Id); writer.Write(Range); writer.Write(AcquireRange); writer.Write(Damage); writer.Write(CooldownTicks); writer.Write(WindupTicks);
        writer.Write((int)Projectile); writer.Write((int)Effect); writer.Write(ProjectileSpeed); writer.Write(TravelLimit); writer.Write(SplashRadius);
        writer.Write(Burst); writer.Write(BurstIntervalTicks); writer.Write(AnimationTicks);
        writer.Write(_modifiers.Count);
        foreach (var (armor, percent) in _modifiers) { writer.Write(armor); writer.Write(percent); }
        writer.Write(FriendlyFire); writer.Write(PassengerDamage); writer.Write(PassengerDamageSpill);
    }
}

/// <summary>One shot origin in mount-local world units, optionally fixed to the actor's body.</summary>
public readonly record struct WeaponOutlet(int Right, int Forward, int Height, string? Animation = null, bool BodyRelative = false);

public sealed record WeaponMountDefinition(string Id, WeaponDefinition Weapon, string Animation = "fire", bool FireWhileMoving = false, bool FireFromTransport = false, int TurnRate = 0, bool SurfaceOnly = false,
    IReadOnlyList<WeaponOutlet>? Outlets = null, OutletCycle OutletCycle = OutletCycle.PerShot, WorldPosition OutletPivot = default,
    string? AmmoPool = null, AmmoConsumption AmmoConsumption = AmmoConsumption.PerShoot, int AmmoCost = 1)
{
    public WorldPosition OutletPosition(WorldPosition position, FacingDirection body, FacingDirection facing, int index)
    {
        var outlet = Outlets?[index] ?? throw new InvalidOperationException($"Mount {Id} has no outlets.");
        if (OutletPivot != default)
            position = OffsetAtHeading(position, body, OutletPivot.X, OutletPivot.Y, OutletPivot.Elevation);
        return OffsetAtHeading(position, outlet.BodyRelative ? body : facing, outlet.Right, outlet.Forward, outlet.Height);
    }

    private static WorldPosition OffsetAtHeading(WorldPosition position, FacingDirection facing, int right, int forward, int height)
    {
        var direction = AirMovement.Direction(AirMovement.Heading(facing.X, facing.Y));
        return new(
            position.X + (int)(((long)direction.X * forward - (long)direction.Y * right) / 65536),
            position.Y + (int)(((long)direction.Y * forward + (long)direction.X * right) / 65536),
            position.Elevation + height);
    }

    public string OutletAnimation(int index) => Outlets is { Count: > 0 } ? Outlets[index].Animation ?? Animation : Animation;
}
public readonly record struct WeaponPose(EntityId Entity, int Mount, FacingDirection PreviousFacing, FacingDirection Facing,
    AnimationPlayback Animation, long ReadyTick, int BurstRemaining, EntityId Target, bool AutoCast = false, bool Busy = false)
{
    [JsonIgnore] public long WindupEndTick { get; init; }
    [JsonIgnore] public bool Reloading { get; init; }
    [JsonIgnore] public int NextOutlet { get; init; }
    /// <summary>Initial tangent of the planned cannon shot, before any scatter.</summary>
    [JsonIgnore] public WorldPosition? LaunchAim { get; init; }
}
[Flags]
public enum HoverEndpoints { None = 0, Source = 1, Target = 2 }

/// <summary>Physical flight samples used to project the visual path between two sprite anchors.</summary>
public readonly record struct ProjectileProjection(HoverEndpoints Hover, int LaunchElevation, WorldPosition Destination, int Travelled);
/// <summary>Visual launch projection. Origin is available to observers who saw the shot fired.</summary>
public readonly record struct ProjectileLaunchProjection(WorldPosition? Origin, int HeightAboveActor, float PreviousWeight, float CurrentWeight)
{
    /// <summary>Elapsed fraction of a profiled flight, starting after the vertical launch.</summary>
    public float ProfileProgress { get; init; }
    public WorldPosition? LaunchTangent { get; init; }
}

/// <summary>Actor pose at the instant of firing, used to locate its visual muzzle.</summary>
public readonly record struct ProjectileDeparture(long Tick, EntityId Source, WorldPosition Origin,
    FacingDirection BodyFacing, FacingDirection MountFacing);

public readonly record struct ProjectilePose(long Id, int UnitType, int Mount, WorldPosition Previous, WorldPosition Current, FacingDirection Facing)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ProjectileProjection Projection { get; init; }
    [JsonIgnore] public ProjectileLaunchProjection? LaunchProjection { get; init; }
    /// <summary>Source depth at launch, in 0..255 of the visible dive range.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte LaunchSubmergence { get; init; }
    internal ulong LaunchObservers { get; init; }
    [JsonIgnore] public ProjectileDeparture Departure { get; init; }
}
