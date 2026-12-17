using System.Collections.ObjectModel;
using DeclarativeContent;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Content;

/// <summary>Shared named weapon definitions; adapter visuals are loaded by EffectCatalog separately.</summary>
public sealed class WeaponCatalog
{
    public ReadOnlyDictionary<string, WeaponDefinition> Weapons { get; }
    private WeaponCatalog(Dictionary<string, WeaponDefinition> weapons) => Weapons = new(weapons);
    public static WeaponCatalog Load(IEnumerable<ContentSource> sources, ArmorCatalog? armor = null, LocomotionCatalog? locomotion = null)
    {
        armor ??= ArmorCatalog.Empty;
        var definitions = DefinitionSet.Load(sources);
        var registry = new TraitRegistry<string>().Register<WeaponOptions>("Weapon", (_, _, options) => options, required: true);
        registry.ValidateTemplates(definitions);
        foreach (var (id, definition) in definitions.All)
            foreach (var (key, trait) in definition.Map(id))
                if ((key == "Weapon" || key.StartsWith("Weapon@", StringComparison.Ordinal)) &&
                    trait.Fields?.GetValueOrDefault("Versus") is { } versus)
                    foreach (var (name, value) in versus.Map($"{id}.{key}.Versus"))
                        armor.Require(name, value, $"{id}.{key}.Versus.{name}");

        var weapons = new Dictionary<string, WeaponDefinition>(StringComparer.Ordinal);
        foreach (var (id, node) in definitions.Concrete.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var o = registry.Compile(id, node).Create(id).Single<WeaponOptions>();
            if (o.Trajectory is { } trajectory && o.SpatialTrajectory is bool spatial &&
                trajectory != (spatial ? ProjectileTrajectory.Direct : ProjectileTrajectory.Planar))
                throw node.Error(id + ".Weapon.Trajectory", "Trajectory conflicts with SpatialTrajectory.");
            try { weapons.Add(id, new(o.Range, o.AcquireRange ?? Math.Max(8192, o.Range), o.Damage, o.ReloadTicks, o.WindupTicks, id, o.Projectile, o.Effect,
                o.Speed, o.TravelLimit, o.SplashRadius, o.Burst, o.BurstIntervalTicks, o.AnimationTicks,
                o.FriendlyFire, o.PassengerDamage, o.PassengerDamageSpill, new TargetCategories(o.Targets), o.SpatialTrajectory ?? false,
                o.ExcludedTargets.Length == 0 ? null : new TargetCategories(o.ExcludedTargets), o.MinimumContact, o.Trajectory,
                o.TrajectoryHeight, o.Homing, o.ScatterRadius, o.LaunchFan, o.MinRange, o.ConsumesSource, o.Versus,
                o.Interceptable?.Compile(armor, node, id), o.TrackRadar,
                o.RequiredTerrain is { } terrain ? (locomotion ?? throw new ArgumentException("RequiredTerrain needs a terrain catalog.")).TerrainIndex(terrain) : null,
                o.VerticalLaunchTicks, o.SeeksOnTerrain, o.BowLaunch, o.StrafeLength, o.Bonuses.Select(b => b.Value.Compile(b.Key)))); }
            catch (ArgumentException error) { throw node.Error(id + ".Weapon", error.Message); }
        }
        return new(weapons);
    }
    private sealed class WeaponOptions
    {
        public Dictionary<string, BonusOptions> Bonuses { get; set; } = new();
        public string[] Targets { get; set; } = ["ground"];
        public string[] ExcludedTargets { get; set; } = [];
        public bool? SpatialTrajectory { get; set; }
        public ProjectileTrajectory? Trajectory { get; set; }
        public int? TrajectoryHeight { get; set; }
        public int VerticalLaunchTicks { get; set; }
        public bool SeeksOnTerrain { get; set; }
        public bool BowLaunch { get; set; }
        public bool? Homing { get; set; }
        public int StrafeLength { get; set; }
        public int ScatterRadius { get; set; }
        public int LaunchFan { get; set; }
        public SensorDisplay? MinimumContact { get; set; }
        public bool TrackRadar { get; set; }
        public string? RequiredTerrain { get; set; }
        public InterceptableOptions? Interceptable { get; set; }
        public int Range { get; set; } = 4096;
        public int MinRange { get; set; }
        public int? AcquireRange { get; set; }
        public int Damage { get; set; } = 10;
        public int ReloadTicks { get; set; } = 20;
        public int WindupTicks { get; set; } = 2;
        public int Burst { get; set; } = 1;
        public int BurstIntervalTicks { get; set; } = 2;
        public int AnimationTicks { get; set; } = 4;
        public ProjectileKind Projectile { get; set; }
        public WeaponEffect Effect { get; set; }
        public int Speed { get; set; } = 256;
        public int? TravelLimit { get; set; }
        public int SplashRadius { get; set; }
        public bool ConsumesSource { get; set; }
        public bool FriendlyFire { get; set; }
        public int PassengerDamage { get; set; }
        public bool PassengerDamageSpill { get; set; }
        public Dictionary<string, int> Versus { get; set; } = new();
    }

    private sealed class BonusOptions
    {
        public string[]? Targets { get; set; }
        public bool? RadarTracked { get; set; }
        public bool? SourceJammed { get; set; }
        public bool? TargetJammed { get; set; }
        public bool? SourceMoving { get; set; }
        public bool? TargetMoving { get; set; }
        public string[]? SourceRequiresCondition { get; set; }
        public string[]? TargetRequiresCondition { get; set; }
        public int RangePercent { get; set; } = 100;
        public int ScatterPercent { get; set; } = 100;
        public int DamagePercent { get; set; } = 100;
        public int ReloadPercent { get; set; } = 100;

        public WeaponBonus Compile(string id) => new(id, Targets == null ? null : new(Targets),
            RadarTracked, SourceJammed, TargetJammed, SourceMoving, TargetMoving,
            SourceRequiresCondition == null ? null : new ConditionRequirement(SourceRequiresCondition),
            TargetRequiresCondition == null ? null : new ConditionRequirement(TargetRequiresCondition),
            RangePercent, ScatterPercent, DamagePercent, ReloadPercent);
    }

    private sealed class InterceptableOptions
    {
        public int Health { get; set; }
        public string Armor { get; set; } = "";
        public string[] Categories { get; set; } = ["munition"];
        public int Radius { get; set; } = 128;
        public string RadarSignature { get; set; } = "radar.air";

        public InterceptableProjectile Compile(ArmorCatalog armor, ContentNode node, string id)
        {
            armor.Require(Armor, node, id + ".Weapon.Interceptable.Armor");
            return new(Health, Armor, new(Categories), Radius, RadarSignature);
        }
    }
}
