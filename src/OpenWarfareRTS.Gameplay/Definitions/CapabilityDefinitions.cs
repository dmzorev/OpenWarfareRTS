using System.Collections.ObjectModel;

namespace OpenWarfareRTS.Core;

public sealed record HealthDefinition
{
    public int MaxHealth { get; }
    public string? Armor { get; }
    public DestructionPolicy Destruction { get; }
    public HealthDefinition(int maxHealth, string? armor = null, DestructionPolicy destruction = DestructionPolicy.Destroy)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHealth);
        if (!Enum.IsDefined(destruction)) throw new ArgumentException("Unknown destruction policy.");
        Destruction = destruction;
        if (armor is not null) ArgumentException.ThrowIfNullOrWhiteSpace(armor);
        MaxHealth = maxHealth; Armor = armor;
    }
}

public sealed record SpatialDefinition
{
    public Locomotor Locomotor { get; }
    public bool Movable { get; }
    public BodyShape Body => Locomotor.Body;
    public FootprintDefinition? Footprint { get; }
    public int TurnRate { get; }
    public SpatialDefinition(Locomotor? locomotor = null, bool movable = true, BodyShape? body = null, FootprintDefinition? footprint = null,
        int turnRate = 0)
    {
        if (footprint is not null && movable) throw new ArgumentException("Footprints belong to immobile objects.", nameof(footprint));
        if (turnRate is < 0 or > 512 || turnRate != 0 && !movable) throw new ArgumentOutOfRangeException(nameof(turnRate));
        if (locomotor?.Drive is not null && turnRate != 0)
            throw new ArgumentException("Use the locomotor's Drive.TurnRate for a unit with Drive.", nameof(turnRate));
        TurnRate = turnRate;
        Locomotor = (locomotor ?? Locomotor.Default).WithBody(footprint is not null ? BodyShape.None : body ?? locomotor?.Body ?? BodyShape.Default);
        Movable = movable; Footprint = footprint;
    }
}

public sealed record ConditionalPresentation(string State, ConditionRequirement Condition, string? Idle = null, string? Move = null);

public sealed record PresentationDefinition
{
    public ReadOnlyCollection<string> Animations { get; }
    public ReadOnlyCollection<string> States { get; }
    public int IdleAnimation { get; }
    public int MoveAnimation { get; }
    internal (uint Mask, ConditionRequirement Condition, int Idle, int Move)[] ConditionalStates { get; }
    public uint AllowedStateMask => States.Count == 32 ? uint.MaxValue : (1u << States.Count) - 1;
    public PresentationDefinition(IEnumerable<string>? animations = null, IEnumerable<string>? states = null,
        IEnumerable<ConditionalPresentation>? conditionalStates = null)
    {
        Animations = Names(animations ?? ["idle", "move"], 64);
        States = Names(states ?? [], 32);
        IdleAnimation = AnimationIndex("idle");
        MoveAnimation = AnimationIndex("move");
        int Resolve(string? animation) => animation is null ? -1 : AnimationIndex(animation) is var index && index >= 0
            ? index : throw new ArgumentException("Unknown conditional animation: " + animation);
        ConditionalStates = (conditionalStates ?? []).OrderBy(rule => rule.State, StringComparer.Ordinal)
            .Select(rule => (StateMask(rule.State), rule.Condition ?? throw new ArgumentException("Missing presentation condition."),
                Resolve(rule.Idle), Resolve(rule.Move))).ToArray();
        if (ConditionalStates.Select(rule => rule.Mask).Distinct().Count() != ConditionalStates.Length ||
            ConditionalStates.Count(rule => rule.Idle >= 0 || rule.Move >= 0) > 1)
            throw new ArgumentException("Expected unique conditional states and at most one conditional body-animation rule.");
    }
    public int AnimationIndex(string name) => Animations.IndexOf(name);
    public uint StateMask(string name)
    {
        int index = States.IndexOf(name);
        if (index < 0) throw new ArgumentException("Unknown semantic state: " + name, nameof(name));
        return 1u << index;
    }
    private static ReadOnlyCollection<string> Names(IEnumerable<string> source, int maximum)
    {
        var names = source.ToArray();
        if (names.Length > maximum || names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new ArgumentException("Semantic names must be nonempty, unique and within their channel budget.", nameof(source));
        Array.Sort(names, StringComparer.Ordinal);
        return Array.AsReadOnly(names);
    }
}

public sealed record ArmamentDefinition
{
    internal static ArmamentDefinition Empty { get; } = new();
    public ReadOnlyCollection<WeaponMountDefinition> Weapons { get; }
    public ReadOnlyCollection<AbilityDefinition> Abilities { get; }
    public ArmamentDefinition(IEnumerable<WeaponMountDefinition>? weapons = null, IEnumerable<AbilityDefinition>? abilities = null)
    {
        var mounts = (weapons ?? []).ToArray();
        if (mounts.Length > 8 || mounts.Any(m => m is null || m.Weapon is null || string.IsNullOrWhiteSpace(m.Id) || m.TurnRate is < 0 or > 512) || mounts.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != mounts.Length)
            throw new ArgumentException("Entities allow up to eight uniquely named weapon mounts.");
        if (mounts.Any(m => m.Weapon.SeeksOnTerrain) && mounts.Length != 1)
            throw new ArgumentException("A terrain seeker must be the sole weapon on its actor.");
        for (int i = 0; i < mounts.Length; i++)
        {
            if (!Enum.IsDefined(mounts[i].OutletCycle))
                throw new ArgumentException("Unknown weapon outlet cycle.");
            var pivot = mounts[i].OutletPivot;
            if (pivot.X is < -32768 or > 32768 || pivot.Y is < -32768 or > 32768 || pivot.Elevation is < -32768 or > 32768 ||
                pivot != default && mounts[i].Outlets is not { Count: > 0 })
                throw new ArgumentException("A weapon outlet pivot requires outlets and bounded offsets.");
            if (mounts[i].Outlets is not { } outlets) continue;
            if (outlets.Count > 32 || outlets.Any(o => o.Right is < -32768 or > 32768 ||
                o.Forward is < -32768 or > 32768 || o.Height is < -32768 or > 32768 ||
                o.Animation is { } animation && string.IsNullOrWhiteSpace(animation)))
                throw new ArgumentException("Weapon outlets require up to 32 bounded offsets and valid animation names.");
            mounts[i] = mounts[i] with { Outlets = Array.AsReadOnly(outlets.ToArray()) };
        }
        var skills = (abilities ?? []).ToArray();
        if (skills.Any(a => a is null)) throw new ArgumentException("Abilities cannot be null.");
        Array.Sort(skills, (a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
        if (skills.Length > 8 || skills.Any(a => string.IsNullOrWhiteSpace(a.Id) || a.Id.Length > 128 || (a.Kind == AbilityKind.Weapon && !mounts.Any(m => m.Id == a.Mount))) ||
            skills.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() != skills.Length || skills.Where(a => a.Kind == AbilityKind.Weapon).Select(a => a.Mount).Distinct(StringComparer.Ordinal).Count() != skills.Count(a => a.Kind == AbilityKind.Weapon))
            throw new ArgumentException("Abilities require unique IDs, known distinct mounts and bounded counts.");
        if (skills.Count(a => a.Kind == AbilityKind.ChangeAltitude) > 1)
            throw new ArgumentException("Only one pair of flight levels is supported.");
        foreach (var a in skills)
        {
            if (a.Kind == AbilityKind.ChangeAltitude)
            {
                if (a.GroundTarget || a.AutoCast || a.Mount != "" || a.LowerAltitude is null or <= SimulationWorld.FlightGroundContactHeight)
                    throw new ArgumentException("ChangeAltitude requires a lower flight level and takes no targets.");
                continue;
            }
            if (a.LowerAltitude.HasValue || a.OrbitalCruise) throw new ArgumentException("Flight levels require a change altitude ability.");
            if (a.Kind == AbilityKind.Submerge)
            {
                if (a.GroundTarget || a.AutoCast || a.Mount != "" || !a.SubmergeTerrain.HasValue || a.DurationTicks is < 1 or > 1000)
                    throw new ArgumentException("Submerge requires a terrain and a duration of 1..1000 ticks.");
                continue;
            }
            if (a.SubmergeTerrain.HasValue) throw new ArgumentException("SubmergeTerrain requires a submerge ability.");
            if (a.Kind == AbilityKind.ActiveSonar)
            {
                if (a.GroundTarget || a.AutoCast || a.Mount != "" || !skills.Any(s => s.Kind == AbilityKind.Submerge))
                    throw new ArgumentException("Active sonar requires a submarine and takes no targets.");
                continue;
            }
            if (a.Kind == AbilityKind.Deploy)
            {
                if (!a.GroundTarget || a.AutoCast || a.Mount != "" || string.IsNullOrWhiteSpace(a.DeployUnit) ||
                    a.Range is < 256 or > 8192 || a.Cost is < 0 or > 1000000000)
                    throw new ArgumentException("Deployment requires a unit and a bounded range and cost.");
                continue;
            }
            if (a.Kind == AbilityKind.Recon)
            {
                if (!a.GroundTarget || a.AutoCast || a.Mount != "" ||
                    a.Range is < 1 or > WorldPosition.MaximumExtent ||
                    a.DurationTicks is < 1 or > 1000000 || a.CooldownTicks is < 1 or > 1000000)
                    throw new ArgumentException("Recon requires a ground target and bounded radius, duration and cooldown.");
                continue;
            }
            if (!Enum.IsDefined(a.Kind) || a.Range is < 256 or > 8192) throw new ArgumentException("Invalid ability kind/range.");
            if (a.Kind == AbilityKind.Capture) { if (a.AutoCast || a.GroundTarget || a.Mount is null || a.Mount.Length != 0) throw new ArgumentException("Capture requires an entity target and no mount/autocast."); continue; }
            if (a.Kind is AbilityKind.Build or AbilityKind.Harvest)
            {
                if (a.GroundTarget || a.Mount != "")
                    throw new ArgumentException("Invalid settings for a targeted non-weapon ability.");
                continue;
            }
            var w = mounts.Single(m => m.Id == a.Mount).Weapon;
            if (a.GroundTarget && (w.Effect == WeaponEffect.Repair || w.Projectile == ProjectileKind.Missile || w.SplashRadius == 0))
                throw new ArgumentException("Ground abilities require splash and cannot repair or home.");
        }
        if (skills.Where(a => a.Kind is AbilityKind.Build or AbilityKind.Harvest or AbilityKind.Submerge or AbilityKind.ActiveSonar or AbilityKind.ChangeAltitude).GroupBy(a => a.Kind).Any(group => group.Count() > 1))
            throw new ArgumentException("Only one ability of each construction, supply, flight or submerge kind is supported.");
        Weapons = Array.AsReadOnly(mounts); Abilities = Array.AsReadOnly(skills);
    }
}

public sealed record ProducerDefinition
{
    internal static ProducerDefinition Empty { get; } = new();
    public ReadOnlyCollection<TaskQueueDefinition> Queues { get; }
    public ReadOnlyCollection<ProductionDefinition> Products { get; }
    public ProducerDefinition(IEnumerable<TaskQueueDefinition>? queues = null, IEnumerable<ProductionDefinition>? products = null)
    {
        var tasks = (queues ?? []).ToArray(); var recipes = (products ?? []).ToArray();
        if (tasks.Any(q => q is null) || recipes.Any(p => p is null)) throw new ArgumentException("Queues/products cannot be null.");
        Array.Sort(tasks, (a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id)); Array.Sort(recipes, (a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
        if (tasks.Length > 8 || recipes.Length > 64 || tasks.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != tasks.Length ||
            recipes.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != recipes.Length ||
            recipes.Any(p => string.IsNullOrWhiteSpace(p.Id) || p.Id.Length > 128 || string.IsNullOrWhiteSpace(p.Unit) || (p.OnSite ? p.Queue != "" : !tasks.Any(q => q.Id == p.Queue))))
            throw new ArgumentException("Production requires unique action/queue IDs, known queues and bounded counts.");
        Queues = Array.AsReadOnly(tasks); Products = Array.AsReadOnly(recipes);
    }
}
