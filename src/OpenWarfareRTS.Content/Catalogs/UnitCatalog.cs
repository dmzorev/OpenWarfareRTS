using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DeclarativeContent;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Content;

public enum QuickSelectorType { None, Builders, Supply, Barracks, Factory, Airfields }

public sealed record ActionButtonBinding(string Id, string Label, string? Icon, string Hotkey, string Cursor, bool Hidden = false, int Order = 0)
{
    /// <summary>Client action ID. Hotkey remains available for legacy SDK declarations.</summary>
    public string Shortcut { get; init; } = "";
    public int PanelSlot { get; init; }
}
public sealed record UnitPresentationBinding(string UnitId, string? Model, string Name, ReadOnlyCollection<ActionButtonBinding>? Actions = null,
    bool Selectable = true, int SelectionPriority = 0, string? SelectionType = null, ReadOnlyCollection<RangeOverlaySettings>? Ranges = null)
{
    public QuickSelectorType QuickSelector { get; init; }
    /// <summary>Maximum visual draft in world cells. Independent of navigation and diving.</summary>
    public double WaterDraft { get; init; }
    public ReadOnlyCollection<ActionButtonBinding> Production { get; init; } = Array.AsReadOnly(Array.Empty<ActionButtonBinding>());
    public ReadOnlyCollection<ActionButtonBinding> GlobalActions { get; init; } = Array.AsReadOnly(Array.Empty<ActionButtonBinding>());
    public ReadOnlyCollection<ActionButtonBinding> UpgradeButtons { get; init; } = Array.AsReadOnly(Array.Empty<ActionButtonBinding>());
    public IReadOnlyDictionary<string, uint?> OrderLines { get; init; } = ReadOnlyDictionary<string, uint?>.Empty;
}

public sealed record CatalogSummary(int DefinitionCount, string Fingerprint);

/// <summary>Loads and validates definitions once, before creating the gameplay world.</summary>
public sealed partial class UnitCatalog
{
    public ReadOnlyCollection<UnitDefinition> Units { get; }
    public ReadOnlyCollection<EntityDefinition> Definitions { get; }
    public UnitTraits Traits { get; }
    public CatalogSummary Summary { get; }
    public ReadOnlyCollection<UnitPresentationBinding> Presentations { get; }
    public LocomotionCatalog? Locomotion { get; }

    private UnitCatalog(UnitDefinition[] units, UnitPresentationBinding[] presentations, LocomotionCatalog? locomotion, UnitTraits traits)
    {
        Traits = traits;
        Units = Array.AsReadOnly(units);
        Definitions = Array.AsReadOnly(units.Select(u => u.Definition).ToArray());
        Locomotion = locomotion;
        Presentations = Array.AsReadOnly(presentations);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(14); // Canonical definition format version, independent of YAML formatting.
            writer.Write(locomotion?.Terrains.Count ?? 0);
            if (locomotion is not null) foreach (var terrain in locomotion.Terrains) writer.Write(terrain);
            if (locomotion?.FlightObstacleHeights.Any(height => height != 0) == true)
            {
                writer.Write(-1);
                foreach (int height in locomotion.FlightObstacleHeights) writer.Write(height);
            }
            writer.Write(units.Length);
            foreach (var unit in units)
            {
                unit.WriteState(writer);
            }
            traits.WriteIdentity(writer);
        }
        Summary = new(units.Length, Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length))));
    }

    public static UnitCatalog Load(IEnumerable<ContentSource> sources, LocomotionCatalog? locomotion = null, WeaponCatalog? weapons = null, ArmorCatalog? armor = null) =>
        Load(sources, locomotion, weapons, armor, null);

    internal static UnitCatalog Load(IEnumerable<ContentSource> sources, LocomotionCatalog? locomotion,
        WeaponCatalog? weapons, ArmorCatalog? armor, UnitTraitRegistry? extensions)
    {
        armor ??= ArmorCatalog.Empty;
        var definitions = DefinitionSet.Load(sources);
        var registry = new TraitRegistry<string>()
            .Register<TransitOptions>("Transit", (_, _, options) => options)
            .Register<VisionOptions>("Vision", (_, _, options) => options)
            .Register<SensorOptions>("Sensors", (_, _, options) => options)
            .Register<VeterancyOptions>("Veterancy", (_, _, options) => options)
            .Register<ExperienceOptions>("Experience", (_, _, options) => options, multiple: true, requires: ["Veterancy"])
            .Register<DamageModifierOptions>("DamageModifier", (_, _, options) => options, multiple: true)
            .Register<TerrainConditionOptions>("TerrainConditions", (_, _, options) => options)
            .Register<HealthOptions>("Health", (_, _, options) => options, required: true)
            .Register<EconomyOptions>("Economy", (_, _, options) => options)
            .Register<PassengerOptions>("Passenger", (_, _, options) => options)
            .Register<TransportOptions>("Transport", (_, _, options) => options)
            .Register<CapturableOptions>("Capturable", (_, _, options) => options)
            .Register<TargetOptions>("Targetable", (_, _, options) => options)
            .Register<AmmoOptions>("Ammo", (_, _, options) => options)
            .Register<DepletionOptions>("OnAmmoDepleted", (_, _, options) => options)
            .Register<AmmoSupplierOptions>("AmmoSupplier", (_, _, options) => options)
            .Register<FlightOptions>("Aircraft", (_, _, options) => options)
            .Register<AirbaseOptions>("Airbase", (_, _, options) => options)
            .Register<DroneEscortOptions>("DroneEscort", (_, _, options) => options)
            .Register<GuardOptions>("Guard", (_, _, options) => options)
            .Register<MovementOptions>("Movement", (_, _, options) => options)
            .Register<BodyOptions>("Body", (_, _, options) => options)
            .Register<FootprintOptions>("Footprint", (_, _, options) => options)
            .Register<ArmamentOptions>("Armaments", (_, _, options) => options)
            .Register<BuildOptions>("Buildable", (_, _, options) => options)
            .Register<UpgradesOptions>("Upgrades", (_, _, options) => options)
            .Register<SupplyOptions>("Supply", (_, _, options) => options)
            .Register<BuilderOptions>("Builder", (_, _, options) => options)
            .Register<QueueOptions>("TaskQueues", (_, _, options) => options)
            .Register<ProductionOptions>("Production", (_, _, options) => options, multiple: true)
            .Register<ActionsOptions>("Actions", (_, _, options) => options)
            .Register<ActionPanelOptions>("ActionPanel", (_, _, options) => options)
            .Register<GlobalActionPanelOptions>("GlobalActionPanel", (_, _, options) => options)
            .Register<QuickSelectorOptions>("QuickSelector", (_, _, options) => options)
            .Register<PresentationOptions>("Presentation", (_, _, options) => options);
        extensions?.Install(registry);
        registry.ValidateTemplates(definitions);
        foreach (var (id, definition) in definitions.All)
            foreach (var (key, trait) in definition.Map(id))
                if ((key == "Health" || key.StartsWith("Health@", StringComparison.Ordinal)) &&
                    trait.Fields?.GetValueOrDefault("Armor") is { } value)
                    armor.Require(value.Scalar ?? "", value, $"{id}.{key}.Armor");

        var entries = definitions.Concrete.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        var compiled = entries.Select(entry =>
        {
            var node = extensions?.OrderOptions(entry.Value) ?? entry.Value;
            var traits = registry.Compile(entry.Key, node).Create(entry.Key);
            try { return (Id: entry.Key, Node: node, Traits: traits, Build: traits.All<BuildOptions>().SingleOrDefault()?.Compile()); }
            catch (ArgumentException error) { throw entry.Value.Error(entry.Key + ".Buildable", error.Message); }
        }).ToArray();
        var buildDefaults = compiled.ToDictionary(e => e.Id, e => e.Build, StringComparer.Ordinal);
        var units = new UnitDefinition[entries.Length];
        var bindings = new UnitPresentationBinding[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            var (id, definition, traits, build) = compiled[i];
            var health = traits.Single<HealthOptions>(); var visual = traits.All<PresentationOptions>().SingleOrDefault();
            var movement = traits.All<MovementOptions>().SingleOrDefault(); Locomotor? profile = null;
            if (movement is not null && (movement.Enabled || movement.Locomotor.Length > 0) && (locomotion is null || !locomotion.Profiles.TryGetValue(movement.Locomotor, out profile)))
                throw definition.Error(id + ".Movement.Locomotor", "Unknown locomotor: " + movement.Locomotor);
            if (movement?.Drive is { } drive)
            {
                string path = id + ".Movement.Drive";
                if (profile is not { Drive: { } defaults })
                    throw definition.Error(path, "Drive overrides require a locomotor with Drive settings.");
                try { profile = profile.WithDrive(drive.Compile(defaults)); }
                catch (ArgumentException error) { throw definition.Error(path, error.Message); }
            }
            var flight = traits.All<FlightOptions>().SingleOrDefault();
            var ammo = traits.All<AmmoOptions>().SingleOrDefault();
            var depletion = traits.All<DepletionOptions>().SingleOrDefault();
            // Compatibility for catalogs authored before Ammo was a separate trait.
            bool legacy = flight?.Ammo > 0;
            if (legacy && ammo is not null) throw definition.Error(id + ".Ammo", "Remove Aircraft.Ammo when defining named pools.");
            var armaments = traits.All<ArmamentOptions>().SingleOrDefault();
            var mounts = new List<WeaponMountDefinition>();
            if (armaments is not null) foreach (var (name, mount) in armaments.Mounts.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (weapons is null || !weapons.Weapons.TryGetValue(mount.Weapon, out var weapon)) throw definition.Error(id + ".Armaments." + name, "Unknown weapon: " + mount.Weapon);
                var outlets = new List<WeaponOutlet>(mount.Outlets.Length);
                foreach (var outlet in mount.Outlets)
                {
                    if (outlet.Offset.Length != 3)
                        throw definition.Error(id + ".Armaments." + name + ".Outlets",
                            "An outlet offset requires [right, forward, height].");
                    outlets.Add(new(outlet.Offset[0], outlet.Offset[1], outlet.Offset[2], outlet.Animation, outlet.BodyRelative));
                }
                if (mount.OutletPivot.Length is not (0 or 3))
                    throw definition.Error(id + ".Armaments." + name + ".OutletPivot", "An outlet pivot requires [right, forward, height].");
                var pivot = mount.OutletPivot.Length == 0 ? default : new WorldPosition(mount.OutletPivot[0], mount.OutletPivot[1], mount.OutletPivot[2]);
                mounts.Add(new(name, weapon, mount.Animation, mount.FireWhileMoving, mount.FireFromTransport, mount.TurnRate, mount.SurfaceOnly,
                    outlets.Count == 0 ? null : outlets, mount.OutletCycle, pivot,
                    mount.AmmoPool ?? (legacy ? "main" : null), mount.AmmoConsumption, mount.AmmoCost));
            }
            var body = traits.All<BodyOptions>().SingleOrDefault(); var footprint = traits.All<FootprintOptions>().SingleOrDefault();
            try
            {
                BodyShape? shape = body is null ? null : body.Kind switch
                {
                    BodyKind.Circle when body.RadiusSubunits.HasValue && body.HalfHeightSubunits.HasValue &&
                        !body.Radius.HasValue && footprint is null =>
                        BodyShape.Cylinder(body.RadiusSubunits.Value, body.HalfHeightSubunits.Value),
                    _ when body.RadiusSubunits.HasValue || body.HalfHeightSubunits.HasValue =>
                        throw new ArgumentException("A cylinder requires RadiusSubunits and HalfHeightSubunits on a circle without Radius or footprint."),
                    BodyKind.Circle => BodyShape.Circle(body.Radius ?? 256),
                    BodyKind.Box when body.HalfSize.Length == 2 => BodyShape.Box(body.HalfSize[0], body.HalfSize[1]),
                    BodyKind.None when movement?.Enabled == false => BodyShape.None,
                    _ => throw new ArgumentException("Body requires Circle/Box with valid dimensions or None on an immobile object.")
                };
                FootprintDefinition? stamp = null;
                if (footprint is not null)
                {
                    if (footprint.Rows.Length == 0 || footprint.Rows[0].Length == 0 || footprint.Rows.Any(r => r.Length != footprint.Rows[0].Length) || footprint.Types.Keys.Any(k => k.Length != 1 || k == ".")) throw new ArgumentException("Footprint requires equal-width rows, single-character types and '.' for absent cells.");
                    var cells = new List<FootprintCell>();
                    for (int y = 0; y < footprint.Rows.Length; y++) for (int x = 0; x < footprint.Rows[y].Length; x++)
                    {
                        string key = footprint.Rows[y][x].ToString(); if (key == ".") continue;
                        if (!footprint.Types.TryGetValue(key, out var cell)) throw new ArgumentException("Undefined footprint symbol: " + key);
                        byte? terrain = cell.Terrain is null ? null : locomotion?.TerrainIndex(cell.Terrain) ?? throw new ArgumentException("Footprint terrain needs a locomotion catalog.");
                        cells.Add(new(x, y, new(cell.Traverse, cell.CanStop, terrain), cell.Targetable));
                    }
                    stamp = new(footprint.Rows[0].Length, footprint.Rows.Length, cells, footprint.CellSize);
                }
                var production = traits.Entries.Where(t => t.Value is ProductionOptions)
                    .Select(t => (Id: t.Key.Contains('@') ? t.Key.Split('@')[1] : "production", Options: (ProductionOptions)t.Value)).ToArray();
                var queues = (traits.All<QueueOptions>().SingleOrDefault()?.Queues ?? new())
                    .Concat(production.Where(p => p.Options.Queue is not null || p.Options.Products.Values.Any(v => !v.OnSite))
                        .Select(p => KeyValuePair.Create(p.Id, p.Options.Queue ?? new QueueSettings())))
                    .OrderBy(q => q.Key, StringComparer.Ordinal).Select(q => q.Value.Compile(q.Key)).ToArray();
                var (abilities, products, buttons, productButtons, globalButtons) = CompileActions(traits.All<ActionsOptions>().SingleOrDefault(),
                    traits.All<ActionPanelOptions>().SingleOrDefault(), traits.All<GlobalActionPanelOptions>().SingleOrDefault(),
                    production, queues, buildDefaults, locomotion);
                var newUpgrades = production.SelectMany(p => p.Options.Upgrades).ToArray();
                var upgradeButtons = newUpgrades.Select(p => new ActionButtonBinding(p.Key, p.Value.Label ?? "",
                        p.Value.Icon, p.Value.Hotkey ?? "", p.Value.Cursor, p.Value.Hidden, p.Value.Order) { Shortcut = p.Value.Shortcut ?? "" })
                    .OrderBy(b => b.Order).ThenBy(b => b.Id, StringComparer.Ordinal).ToArray();
                var selectedHotkeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var button in buttons.Concat(productButtons).Concat(upgradeButtons))
                    if (button.Hotkey.Length > 32 || button.Hotkey.Length > 0 && !selectedHotkeys.Add(button.Hotkey) ||
                        button.Shortcut.Length > 0 && (button.Hotkey.Length > 0 || !selectedHotkeys.Add("id:" + button.Shortcut)))
                        throw new ArgumentException("Selected action and production hotkeys must be unique within a type.");
                var upgrades = (traits.All<UpgradesOptions>().SingleOrDefault()?.Variants ?? new()).Concat(newUpgrades)
                    .Select(p => p.Value.Compile(p.Key));
                var levels = traits.All<VeterancyOptions>().SingleOrDefault();
                units[i] = new(id, health.HP, visual?.Animations, visual?.States, profile, weapons: mounts, armor: health.Armor ?? armor.Default, movable: movement?.Enabled ?? stamp is null, body: shape, footprint: stamp, abilities: abilities, taskQueues: queues, products: products, build: build, economy: traits.All<EconomyOptions>().SingleOrDefault()?.Compile(), capturable: traits.All<CapturableOptions>().SingleOrDefault()?.Compile(), destruction: health.Destruction, passenger: traits.All<PassengerOptions>().SingleOrDefault()?.Compile(), transport: traits.All<TransportOptions>().SingleOrDefault()?.Compile(), constructionRange: traits.All<BuilderOptions>().SingleOrDefault()?.Range ?? 0, supply: traits.All<SupplyOptions>().SingleOrDefault()?.Compile(), upgrades: upgrades, targetCategories: new TargetCategories(traits.All<TargetOptions>().SingleOrDefault()?.Categories ?? ["ground"]), flight: flight?.Compile(), airbase: traits.All<AirbaseOptions>().SingleOrDefault()?.Compile(), visionRadius: traits.All<VisionOptions>().SingleOrDefault()?.Radius ?? 0, sensors: traits.All<SensorOptions>().SingleOrDefault()?.Compile(locomotion), workInterval: traits.All<BuilderOptions>().SingleOrDefault()?.WorkInterval ?? 1, transit: traits.All<TransitOptions>().SingleOrDefault()?.Compile(),
                    terrainConditions: traits.All<TerrainConditionOptions>().SingleOrDefault()?.Compile(locomotion), conditionalStates: visual?.CompileStates(), droneEscort: traits.All<DroneEscortOptions>().SingleOrDefault()?.Compile(), guardRadius: traits.All<GuardOptions>().SingleOrDefault()?.Radius, turnRate: movement?.TurnRate ?? 0,
                    ammo: legacy ? new AmmoDefinition(new AmmoPoolDefinition("main", flight!.Ammo)) : ammo?.Compile(),
                    onAmmoDepleted: depletion?.Action ?? (legacy ? AmmoDepletion.ReturnAndResume : AmmoDepletion.None),
                    ammoSupplier: traits.All<AmmoSupplierOptions>().SingleOrDefault()?.Compile(),
                    veterancy: levels == null ? null : new(levels.Levels, traits.All<ExperienceOptions>().Select(r => r.Rule())),
                    damageModifiers: traits.All<DamageModifierOptions>().Select(m => new DamageModifier(m.Dealt, m.Received, m.Compile())));
                var ranges = visual?.Ranges ?? [];
                foreach (var range in ranges) range.Validate();
                bindings[i] = new(id, visual?.Model, visual?.Name ?? id, Array.AsReadOnly(buttons), visual?.Selectable ?? true,
                    visual?.SelectionPriority ?? 0, visual?.SelectionType, Array.AsReadOnly(ranges))
                {
                    QuickSelector = traits.All<QuickSelectorOptions>().SingleOrDefault()?.Type ?? QuickSelectorType.None,
                    WaterDraft = visual?.WaterDraft ?? 0,
                    Production = Array.AsReadOnly(productButtons), GlobalActions = Array.AsReadOnly(globalButtons),
                    UpgradeButtons = Array.AsReadOnly(upgradeButtons),
                    OrderLines = visual?.CompileOrderLines(abilities) ?? ReadOnlyDictionary<string, uint?>.Empty
                };
            }
            catch (ArgumentException error) { throw definition.Error(id, error.Message); }

        }
        if (units.Length == 0)
            throw new ArgumentException("Каталог должен содержать хотя бы одно конкретное определение юнита.", nameof(sources));
        var targets = units.ToDictionary(u => u.Id, StringComparer.Ordinal);
        for (int i = 0; i < units.Length; i++) foreach (var product in units[i].Products)
        {
            var target = targets[product.Unit];
            if (((product.Override ?? target.Build!).Kind == ProductionKind.PlaceBuilding) != (target.Footprint is not null) || product.OnSite && target.Destruction == DestructionPolicy.Invulnerable)
                throw compiled[i].Node.Error(units[i].Id + ".Production." + product.Id, "PlaceBuilding requires a footprint; Unit production cannot spawn footprints.");
        }
        for (int i = 0; i < units.Length; i++)
            foreach (var escort in units[i].Upgrades.Select(u => u.DroneEscort).Prepend(units[i].DroneEscort).OfType<DroneEscortDefinition>())
                if (!targets.TryGetValue(escort.Unit, out var drone) || !escort.CanUse(drone))
                    throw compiled[i].Node.Error(units[i].Id + ".DroneEscort.Unit", $"The escort unit must match the {escort.Role} role.");
        return new(units, bindings, locomotion, new UnitTraits(registry.OptionTypes, units.Length,
            extensions == null ? null : compiled.Select(e => (e.Id, e.Node, e.Traits))));
    }

    private sealed class QuickSelectorOptions
    {
        [EnumDataType(typeof(QuickSelectorType))] public QuickSelectorType Type { get; set; }
    }

    private sealed class GuardOptions
    {
        public int Radius { get; set; }
    }

    private sealed class DroneEscortOptions
    {
        [Required] public string Unit { get; set; } = "";
        public int Count { get; set; } = 1;
        public int Radius { get; set; } = 8192;
        public int ReloadTicks { get; set; }
        public int RespawnTicks { get; set; }
        public DroneEscortRole Role { get; set; }
        public DroneEscortDefinition Compile(int? productionTicks = null) => new(Unit, Count, Radius, ReloadTicks, productionTicks ?? RespawnTicks, Role, Deployment);
        public DroneDeployment Deployment { get; set; }
    }

    private sealed class PresentationOptions
    {
        [Required] public string Model { get; set; } = "";
        [Range(0.0, float.MaxValue)] public double WaterDraft { get; set; }
        public string? Name { get; set; }
        public bool Selectable { get; set; } = true;
        public int SelectionPriority { get; set; }
        [MinLength(1)] public string? SelectionType { get; set; }
        public RangeOverlaySettings[] Ranges { get; set; } = [];
        public string[] Animations { get; set; } = ["idle", "move"];
        public string[] States { get; set; } = [];
        public Dictionary<string, string> OrderLines { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, ConditionalPresentationOptions> ConditionStates { get; set; } = new();
        public IEnumerable<ConditionalPresentation> CompileStates() => ConditionStates.Select(pair => new ConditionalPresentation(pair.Key,
            pair.Value.Compile() ?? throw new ArgumentException("ConditionStates requires RequiresCondition or UnlessCondition."),
            pair.Value.Idle, pair.Value.Move));

        public IReadOnlyDictionary<string, uint?> CompileOrderLines(AbilityDefinition[] abilities)
        {
            if (OrderLines.Count == 0) return ReadOnlyDictionary<string, uint?>.Empty;
            var result = new Dictionary<string, uint?>(StringComparer.Ordinal);
            foreach (var (action, setting) in OrderLines)
            {
                if (!Enum.GetNames<UnitActionKind>().Contains(action) && !abilities.Any(ability => ability.Id == action) && action != "Rally")
                    throw new ArgumentException($"Presentation.OrderLines references unknown order or ability '{action}'.");
                if (string.Equals(setting, "off", StringComparison.OrdinalIgnoreCase)) result.Add(action, null);
                else if (setting is { Length: 7 } && setting[0] == '#' &&
                    uint.TryParse(setting.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
                    result.Add(action, (rgb << 8) | 0xff);
                else throw new ArgumentException($"Presentation.OrderLines.{action} requires '#RRGGBB' or 'off'.");
            }
            return new ReadOnlyDictionary<string, uint?>(result);
        }
    }

    private sealed class TerrainConditionOptions
    {
        public Dictionary<string, string[]> Grants { get; set; } = new();
        public TerrainConditionDefinition Compile(LocomotionCatalog? locomotion) => new(Grants.Select(pair =>
            new KeyValuePair<byte, string[]>((locomotion ?? throw new ArgumentException("Terrain conditions require a terrain catalog.")).TerrainIndex(pair.Key), pair.Value)));
    }

    private sealed class VeterancyOptions
    {
        public Dictionary<string, int> Levels { get; set; } = new();
    }

    private sealed class ExperienceOptions
    {
        public ExperienceSource? On { get; set; }
        public int Amount { get; set; } = 1;
        public int Every { get; set; } = 1;
        public string? Ability { get; set; }
        public ExperienceRule Rule() => new(On ?? throw new ArgumentException("Experience requires On."), Amount, Every, Ability);
    }

    private sealed class DamageModifierOptions : ConditionOptions
    {
        public int Dealt { get; set; } = 100;
        public int Received { get; set; } = 100;
    }

    private class ConditionOptions
    {
        public string[] RequiresCondition { get; set; } = [];
        public string[] UnlessCondition { get; set; } = [];
        public ConditionRequirement? Compile() => RequiresCondition.Length + UnlessCondition.Length == 0 ? null
            : new(RequiresCondition, UnlessCondition);
    }

    private sealed class ConditionalPresentationOptions : ConditionOptions
    {
        public string? Idle { get; set; }
        public string? Move { get; set; }
    }

    private sealed class HealthOptions
    {
        [Required, Range(1, int.MaxValue)] public int HP { get; set; }
        public string? Armor { get; set; }
        public DestructionPolicy Destruction { get; set; }
    }
    private sealed class EconomyOptions
    {
        public int Energy { get; set; }
        public int Income { get; set; }
        public int Interval { get; set; } = 100;
        public string LowPowerState { get; set; } = "lowpower";
        public bool DisableWeapons { get; set; } = true;
        public EconomyDefinition Compile() => new(Energy, Income, Interval, LowPowerState, DisableWeapons);
    }
    private sealed class UpgradesOptions
    {
        public Dictionary<string, UpgradeOptions> Variants { get; set; } = new();
    }
    private sealed class UpgradeOptions : ButtonOptions
    {
        public int Cost { get; set; }
        public int Ticks { get; set; }
        public bool Support { get; set; }
        public bool Default { get; set; }
        public bool ClaimNeutral { get; set; }
        public bool ReplaceWeapons { get; set; }
        public string? Group { get; set; }
        public int ReloadRate { get; set; } = 100;
        public string[] Mounts { get; set; } = [];
        public string[] Products { get; set; } = [];
        public int? Seats { get; set; }
        public bool? PassengerFire { get; set; }
        public DroneEscortOptions? DroneEscort { get; set; }
        public UpgradeDefinition Compile(string id) => new(id, Cost, Ticks, Support, Default, ClaimNeutral,
            ReplaceWeapons, Mounts, Products, Seats, PassengerFire, DroneEscort?.Compile(Ticks), Group, ReloadRate);
    }
    private sealed class SupplyOptions
    {
        public SupplyRole Role { get; set; }
        public int Capacity { get; set; }
        public int? InitialAmount { get; set; }
        public bool RemoveWhenEmpty { get; set; }
        public ContainerOptions? Container { get; set; }
        public string? DropUnit { get; set; }
        public LaneOptions? Lane { get; set; }
        public SupplyDefinition Compile() => new(Role, Capacity, InitialAmount, RemoveWhenEmpty,
            Container is { } c ? new(c.Size, c.ProductionTicks, c.LoadTicks, c.LifetimeTicks) : null, DropUnit,
            Lane is { } lane ? new(lane.PickupX, lane.OffsetY, lane.CycleTicks) : null);
    }
    private sealed class LaneOptions
    {
        public int PickupX { get; set; }
        public int OffsetY { get; set; }
        public int CycleTicks { get; set; }
    }
    private sealed class ContainerOptions
    {
        public int Size { get; set; }
        public int ProductionTicks { get; set; }
        public int LoadTicks { get; set; }
        public int LifetimeTicks { get; set; }
    }
    private sealed class PassengerOptions
    {
        [Required] public string Type { get; set; } = "";
        public int Slots { get; set; } = 1;
        public PassengerDefinition Compile() => new(Type, Slots);
    }
    private sealed class TransportOptions
    {
        public string[] Accepts { get; set; } = [];
        public int Slots { get; set; }
        public bool FireFromInside { get; set; }
        public int UnloadDistance { get; set; } = -1;
        public bool External { get; set; }
        public CargoTransferOptions? Loading { get; set; }
        public CargoTransferOptions? Unloading { get; set; }
        public TransportDefinition Compile() => new(Accepts, Slots, FireFromInside, UnloadDistance, External, Loading?.Compile(), Unloading?.Compile());
    }
    private sealed class CargoTransferOptions
    {
        [Required] public string Mode { get; set; } = "";
        public int? Ticks { get; set; }
        public int? VerticalSpeed { get; set; }
        public OpenWarfareRTS.Core.Transport.CargoTransferSettings Compile() => new(Mode, Ticks, VerticalSpeed);
    }
    private sealed class CapturableOptions { public int? Ticks { get; set; } public CapturableDefinition Compile() => new(Ticks); }
    private sealed class BodyOptions
    {
        public BodyKind Kind { get; set; } = BodyKind.Circle;
        public int? Radius { get; set; }
        public int? RadiusSubunits { get; set; }
        public int? HalfHeightSubunits { get; set; }
        public int[] HalfSize { get; set; } = [256, 256];
    }
    private sealed class FootprintOptions
    {
        public int CellSize { get; set; } = 1024;
        public string[] Rows { get; set; } = [];
        public Dictionary<string, CellOptions> Types { get; set; } = new();
    }
    private sealed class CellOptions
    {
        public bool? Traverse { get; set; }
        public bool? CanStop { get; set; }
        public string? Terrain { get; set; }
        public bool Targetable { get; set; } = true;
    }
    private sealed class ArmamentOptions { public Dictionary<string, MountOptions> Mounts { get; set; } = new(); }
    private sealed class MountOptions
    {
        [Required] public string Weapon { get; set; } = "";
        public string Animation { get; set; } = "fire";
        public bool FireWhileMoving { get; set; }
        public bool FireFromTransport { get; set; }
        public bool SurfaceOnly { get; set; }
        [Range(0, 512)] public int TurnRate { get; set; }
        public OutletOptions[] Outlets { get; set; } = [];
        public string? AmmoPool { get; set; }
        public AmmoConsumption AmmoConsumption { get; set; }
        public int AmmoCost { get; set; } = 1;
        public OutletCycle OutletCycle { get; set; }
        public int[] OutletPivot { get; set; } = [];
    }
    private sealed class OutletOptions
    {
        public int[] Offset { get; set; } = [];
        public string? Animation { get; set; }
        public bool BodyRelative { get; set; }
    }
    private sealed class TargetOptions { public string[] Categories { get; set; } = ["ground"]; }
    private sealed class TransitOptions
    {
        public string Network { get; set; } = "";
        public TransitKind Kind { get; set; }
        public TransitSpeedMode SpeedMode { get; set; }
        public int Speed { get; set; }
        public TransitDefinition Compile() => new(Network, Kind, SpeedMode, Speed);
    }

    private sealed class VisionOptions
    {
        [Range(0, WorldPosition.MaximumExtent)] public int Radius { get; set; }
    }

    private sealed class SensorOptions
    {
        public int JamRange { get; set; }
        public string? JamEquipment { get; set; }
        public int StealthRange { get; set; }
        public int DeployTicks { get; set; }
        public string[]? Signatures { get; set; }
        public ConcealmentOptions[] Concealments { get; set; } = [];
        public DetectorOptions[] Detectors { get; set; } = [];

        public SensorDefinition Compile(LocomotionCatalog? locomotion) => new(Signatures,
            Concealments.Select(c => new ConcealmentDefinition(c.Channel, c.Counter, c.Terrain is null ? null :
                (locomotion ?? throw new ArgumentException("Terrain concealment requires a terrain catalog.")).TerrainIndex(c.Terrain), c.Compile())),
            Detectors.Select(d => new DetectorDefinition(d.Channel, d.Signature, d.Range, d.Display, d.Counters,
                (d.Health ? LiveObservationFields.Health : LiveObservationFields.None) |
                (d.States ? LiveObservationFields.States : LiveObservationFields.None), d.RequiredEquipment, d.Compile())), JamRange, StealthRange, DeployTicks, JamEquipment);
    }

    private sealed class ConcealmentOptions : ConditionOptions
    {
        public string Channel { get; set; } = SensorDefinition.Optical;
        public string Counter { get; set; } = "";
        public string? Terrain { get; set; }
    }

    private sealed class DetectorOptions : ConditionOptions
    {
        public string Channel { get; set; } = "";
        public string Signature { get; set; } = "";
        public int Range { get; set; }
        public SensorDisplay Display { get; set; }
        public string[] Counters { get; set; } = [];
        public bool Health { get; set; }
        public bool States { get; set; }
        public string? RequiredEquipment { get; set; }
    }

    private sealed class AmmoOptions
    {
        public Dictionary<string, int> Pools { get; set; } = new();
        public AmmoDefinition Compile() => new(Pools.Select(p => new AmmoPoolDefinition(p.Key, p.Value)).ToArray());
    }
    private sealed class DepletionOptions
    {
        public AmmoDepletion Action { get; set; }
    }
    private sealed class AmmoSupplierOptions
    {
        public int Radius { get; set; }
        public int IntervalTicks { get; set; }
        public int Amount { get; set; } = 1;
        public int ResponseRadius { get; set; }
        public AmmoSupplierDefinition Compile() => new(Radius, IntervalTicks, Amount, ResponseRadius);
    }
    private sealed class FlightOptions
    {
        public FlightMode Mode { get; set; }
        public int Speed { get; set; } = 160;
        public int MinimumSpeed { get; set; } = 80;
        public int Acceleration { get; set; } = 16;
        public int TurnRate { get; set; } = 16;
        public int CruiseAltitude { get; set; } = 1536;
        public int? AttackAltitude { get; set; }
        public int? TerrainLookaheadRadius { get; set; }
        public int VerticalSpeed { get; set; } = 96;
        public int HalfHeight { get; set; } = 192;
        [Range(0, 100000)] public int Ammo { get; set; }
        public string ServiceType { get; set; } = "aircraft";
        public string[] Categories { get; set; } = ["air"];
        public bool NeedsRunway { get; set; }
        public bool WorkRoaming { get; set; }
        public FlightDefinition Compile() => new(Mode, Speed, MinimumSpeed, Acceleration, TurnRate, CruiseAltitude, VerticalSpeed,
            HalfHeight, ServiceType, new TargetCategories(Categories), NeedsRunway, WorkRoaming, TerrainLookaheadRadius, AttackAltitude);
    }
    private sealed class AirbaseOptions
    {
        public int[][] Slots { get; set; } = [];
        public string[] Accepts { get; set; } = ["aircraft"];
        public int ReloadTicks { get; set; } = 15;
        public int RepairPerTick { get; set; } = 2;
        public bool KeepsParking { get; set; }
        public int[]? RunwayStart { get; set; }
        public int[]? RunwayEnd { get; set; }
        public bool ReverseLanding { get; set; }
        public string? RequiredEquipment { get; set; }
        public AirbaseDefinition Compile()
        {
            if (Slots.Any(p => p.Length is not (2 or 3)) || RunwayStart is { Length: not 2 } || RunwayEnd is { Length: not 2 })
                throw new ArgumentException("Airbase slots require [X, Y] or [X, Y, Z]; runways require [X, Y].");
            return new(Slots.Select(p => new WorldPosition(p[0], p[1], p.Length == 3 ? p[2] : 0)), Accepts, ReloadTicks, RepairPerTick,
                RunwayStart is null ? null : new(RunwayStart[0], RunwayStart[1]),
                RunwayEnd is null ? null : new(RunwayEnd[0], RunwayEnd[1]), KeepsParking, ReverseLanding, RequiredEquipment);
        }
    }
    private sealed class MovementOptions
    {
        public string Locomotor { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public int TurnRate { get; set; }
        public DriveOptions? Drive { get; set; }
    }
}
