using System.ComponentModel.DataAnnotations;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Content;

public sealed partial class UnitCatalog
{
    private sealed class BuildOptions
    {
        [Range(1, 1000000)] public int Ticks { get; set; } = 100;
        [Range(0, 1000000000)] public int Cost { get; set; }
        public ProductionKind Kind { get; set; }
        [Range(0, WorldPosition.MaximumExtent)] public int PlacementRadius { get; set; } = 102400;
        [Range(1, 100)] public int InitialHealthPercent { get; set; } = 20;
        public BuildDefinition Compile() => new(Ticks, Cost, Kind, PlacementRadius, InitialHealthPercent);
    }
    private sealed class BuilderOptions
    {
        [Range(1, WorldPosition.MaximumExtent)] public int Range { get; set; } = 1024;
        [Range(1, 256)] public int WorkInterval { get; set; } = 1;
    }
    private sealed class QueueOptions { public Dictionary<string, QueueSettings> Queues { get; set; } = new(); }
    private sealed class ProductionOptions
    {
        public QueueSettings? Queue { get; set; }
        public Dictionary<string, ProductOptions> Products { get; set; } = new();
        public Dictionary<string, UpgradeOptions> Upgrades { get; set; } = new();
    }
    private sealed class QueueSettings
    {
        [Range(1, 256)] public int Capacity { get; set; } = 20;
        public PaymentPolicy Payment { get; set; }
        public int[] Exit { get; set; } = [0, 2048];
        [Range(0, 8192)] public int ExitSearchRadius { get; set; } = 2048;
        public string? WorkingState { get; set; }
        public string? ExitAnimation { get; set; }
        [Range(1, 1000000)] public int ExitAnimationTicks { get; set; } = 40;
        [Range(0, 1000000)] public int DeliveryTicks { get; set; }
        public string? DeliveryAircraft { get; set; }
        public TaskQueueDefinition Compile(string id) => Exit.Length == 2 ? new(id, Capacity, Payment, new(Exit[0], Exit[1]), ExitSearchRadius, WorkingState, ExitAnimation, ExitAnimationTicks, DeliveryTicks, DeliveryAircraft) : throw new ArgumentException("Exit requires two world coordinates.");
    }
    private sealed class ActionsOptions
    {
        public Dictionary<string, GameplayActionOptions> Definitions { get; set; } = new();
        public Dictionary<string, LegacyActionOptions> Buttons { get; set; } = new();
    }
    private class GameplayActionOptions
    {
        public string? Mount { get; set; }
        public string? AmmoPool { get; set; }
        public int AmmoCost { get; set; } = 1;
        public bool Capture { get; set; }
        public bool Build { get; set; }
        public bool Harvest { get; set; }
        public bool OnSite { get; set; }
        public int Range { get; set; } = 1024;
        public bool GroundTarget { get; set; }
        public bool AutoCast { get; set; }
        public ReconOptions? Recon { get; set; }
        public string? Submerge { get; set; }
        public int? SubmergeTicks { get; set; }
        public bool ActiveSonar { get; set; }
        public int? LowerAltitude { get; set; }
        public bool OrbitalCruise { get; set; }
        public string? Deploy { get; set; }
        public string? Unit { get; set; }
        public string? Queue { get; set; }
        [Range(1, 1000000)] public int? Ticks { get; set; }
        [Range(0, 1000000000)] public int? Cost { get; set; }
        [Range(0, WorldPosition.MaximumExtent)] public int? PlacementRadius { get; set; }
        [Range(1, 100)] public int? InitialHealthPercent { get; set; }
    }
    private sealed class ProductOptions : ButtonOptions
    {
        public string Unit { get; set; } = "";
        public bool OnSite { get; set; }
        [Range(1, 1000000)] public int? Ticks { get; set; }
        [Range(0, 1000000000)] public int? Cost { get; set; }
        [Range(0, WorldPosition.MaximumExtent)] public int? PlacementRadius { get; set; }
        [Range(1, 100)] public int? InitialHealthPercent { get; set; }
    }
    private sealed class LegacyActionOptions : GameplayActionOptions
    {
        public string? Label { get; set; }
        public string? Icon { get; set; }
        public string? Hotkey { get; set; }
        public string? Shortcut { get; set; }
        public string Cursor { get; set; } = "ability";
        public int Order { get; set; }
        public bool Hidden { get; set; }
    }
    private sealed class ReconOptions
    {
        public int Radius { get; set; }
        public int DurationTicks { get; set; }
        public int CooldownTicks { get; set; }
    }
    private sealed class ActionPanelOptions { public Dictionary<string, ButtonOptions> Buttons { get; set; } = new(); }
    private sealed class GlobalActionPanelOptions { public Dictionary<string, ButtonOptions> Buttons { get; set; } = new(); }
    private class ButtonOptions
    {
        public string? Label { get; set; }
        public string? Icon { get; set; }
        public string? Hotkey { get; set; }
        public string? Shortcut { get; set; }
        public string Cursor { get; set; } = "ability";
        public int Order { get; set; }
        public bool Hidden { get; set; }
    }

    private static (AbilityDefinition[] Abilities, ProductionDefinition[] Products, ActionButtonBinding[] Buttons,
        ActionButtonBinding[] Production, ActionButtonBinding[] Global) CompileActions(
        ActionsOptions? actions, ActionPanelOptions? panel, GlobalActionPanelOptions? globalPanel,
        (string Id, ProductionOptions Options)[] production, TaskQueueDefinition[] queues,
        IReadOnlyDictionary<string, BuildDefinition?> buildDefaults, LocomotionCatalog? locomotion)
    {
        var declarations = new Dictionary<string, GameplayActionOptions>(StringComparer.Ordinal);
        foreach (var (name, action) in actions?.Definitions ?? new()) declarations.Add(name, action);
        foreach (var (name, action) in actions?.Buttons ?? new())
            if (!declarations.TryAdd(name, action)) throw new ArgumentException("Action declared in both Definitions and legacy Buttons: " + name);
        var productPanels = new Dictionary<string, ButtonOptions>(StringComparer.Ordinal);
        foreach (var (id, block) in production)
            foreach (var (name, product) in block.Products)
            {
                var recipe = new GameplayActionOptions
                {
                    Unit = product.Unit, Queue = product.OnSite ? null : id, OnSite = product.OnSite,
                    Ticks = product.Ticks, Cost = product.Cost, PlacementRadius = product.PlacementRadius,
                    InitialHealthPercent = product.InitialHealthPercent
                };
                if (string.IsNullOrWhiteSpace(product.Unit) || !declarations.TryAdd(name, recipe))
                    throw new ArgumentException("Production requires a unique product ID and Unit: " + name);
                productPanels.Add(name, product);
            }
        var abilities = new List<AbilityDefinition>(); var products = new List<ProductionDefinition>();
        foreach (var (name, action) in declarations.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            int kinds = (action.Mount is not null ? 1 : 0) + (action.Unit is not null ? 1 : 0) +
                (action.Capture ? 1 : 0) + (action.Build ? 1 : 0) + (action.Harvest ? 1 : 0) +
                (action.Recon is not null ? 1 : 0) + (action.Submerge is not null ? 1 : 0) +
                (action.LowerAltitude.HasValue ? 1 : 0) + (action.ActiveSonar ? 1 : 0) + (action.Deploy is not null ? 1 : 0);
            if (string.IsNullOrWhiteSpace(name) || kinds != 1) throw new ArgumentException("An action requires exactly one kind.");
            if ((action.AmmoPool is not null || action.AmmoCost != 1) && action.Recon is null && action.Submerge is null && !action.ActiveSonar)
                throw new ArgumentException("Only instant abilities use AmmoPool directly. Configure weapon costs on the mount.");
            if (action.OrbitalCruise && !action.LowerAltitude.HasValue) throw new ArgumentException("OrbitalCruise requires LowerAltitude.");
            if (action.SubmergeTicks.HasValue && action.Submerge is null) throw new ArgumentException("SubmergeTicks requires Submerge.");
            if (action.Unit is null && (action.OnSite || action.InitialHealthPercent is not null)) throw new ArgumentException("OnSite and InitialHealthPercent require a construction product.");
            if (action.Capture || action.Build || action.Harvest)
            {
                if (action.GroundTarget || action.Capture && action.AutoCast || action.Queue is not null || action.Ticks is not null || action.Cost is not null || action.PlacementRadius is not null) throw new ArgumentException("Capture/build cannot declare incompatible weapon or production settings.");
                var kind = action.Build ? AbilityKind.Build : action.Harvest ? AbilityKind.Harvest :
                    AbilityKind.Capture;
                abilities.Add(new(name, "", AutoCast: action.AutoCast, Kind: kind, Range: action.Range));
            }
            if (action.Mount is { } mount)
            {
                if (action.Queue is not null || action.Ticks is not null || action.Cost is not null || action.PlacementRadius is not null)
                    throw new ArgumentException("An ability cannot specify production settings: " + name);
                abilities.Add(new(name, mount, action.GroundTarget, action.AutoCast));
            }
            if (action.Recon is { } recon)
            {
                if (action.AutoCast || action.Queue is not null || action.Ticks is not null || action.Cost is not null || action.PlacementRadius is not null)
                    throw new ArgumentException("Recon requires explicit activation and cannot specify production settings.");
                abilities.Add(new(name, "", GroundTarget: true, Kind: AbilityKind.Recon, Range: recon.Radius,
                    DurationTicks: recon.DurationTicks, CooldownTicks: recon.CooldownTicks, AmmoPool: action.AmmoPool, AmmoCost: action.AmmoCost));
            }
            if (action.Submerge is { } terrain)
            {
                if (locomotion is null || action.GroundTarget || action.AutoCast || action.Queue is not null ||
                    action.Ticks is not null || action.Cost is not null || action.PlacementRadius is not null)
                    throw new ArgumentException("Submerge requires a terrain catalog and takes no targets.");
                abilities.Add(new(name, "", Kind: AbilityKind.Submerge, DurationTicks: action.SubmergeTicks ?? 24,
                    SubmergeTerrain: locomotion.TerrainIndex(terrain), AmmoPool: action.AmmoPool, AmmoCost: action.AmmoCost));
            }
            if (action.LowerAltitude is int lower)
            {
                if (action.GroundTarget || action.AutoCast || action.Queue is not null || action.Ticks is not null ||
                    action.Cost is not null || action.PlacementRadius is not null)
                    throw new ArgumentException("LowerAltitude takes no targets or production settings.");
                abilities.Add(new(name, "", Kind: AbilityKind.ChangeAltitude) { LowerAltitude = lower, OrbitalCruise = action.OrbitalCruise });
            }
            if (action.ActiveSonar)
            {
                if (action.GroundTarget || action.AutoCast || action.Queue is not null || action.Ticks is not null ||
                    action.Cost is not null || action.PlacementRadius is not null)
                    throw new ArgumentException("Active sonar takes no targets or production settings.");
                abilities.Add(new(name, "", Kind: AbilityKind.ActiveSonar, AmmoPool: action.AmmoPool, AmmoCost: action.AmmoCost));
            }
            if (action.Deploy is { } deploy)
            {
                if (action.AutoCast || action.Queue is not null || action.Ticks is not null ||
                    action.PlacementRadius is not null || !buildDefaults.ContainsKey(deploy))
                    throw new ArgumentException("Deployment requires a known unit and uses no production queue.");
                abilities.Add(new(name, "", GroundTarget: true, Kind: AbilityKind.Deploy, Range: action.Range,
                    DeployUnit: deploy, Cost: action.Cost ?? 0));
            }
            if (action.Unit is { } target)
            {
                if (action.GroundTarget || action.AutoCast) throw new ArgumentException("Production cannot specify weapon ability settings: " + name);
                if (!buildDefaults.TryGetValue(target, out var defaults)) throw new ArgumentException("Unknown product: " + target);
                if (defaults is null) throw new ArgumentException("Product requires Buildable: " + target);
                if (action.OnSite && (defaults.Kind != ProductionKind.PlaceBuilding || action.Queue is not null || action.PlacementRadius is not null))
                    throw new ArgumentException("On-site products require a building, use builder range and do not use task queues.");
                var settings = new BuildDefinition(action.Ticks ?? defaults.Ticks, action.Cost ?? defaults.Cost, defaults.Kind,
                    action.PlacementRadius ?? defaults.PlacementRadius, action.InitialHealthPercent ?? defaults.InitialHealthPercent);
                string queue = action.OnSite ? "" : action.Queue ?? queues.FirstOrDefault()?.Id ?? throw new ArgumentException("A production action requires a task queue.");
                products.Add(new(name, target, queue, settings, action.OnSite));
            }
        }
        var bindings = panel?.Buttons ?? (actions?.Buttons ?? new()).ToDictionary(p => p.Key, p => Binding(p.Value), StringComparer.Ordinal);
        if (bindings.Keys.Any(productPanels.ContainsKey))
            throw new ArgumentException("Products declared in Production already define their own buttons.");
        var selected = Buttons(bindings.Concat(productPanels).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));
        var global = Buttons(globalPanel?.Buttons ?? new(), global: true);
        return (abilities.ToArray(), products.ToArray(), selected.Where(b => declarations[b.Id].Unit is null).ToArray(),
            selected.Where(b => declarations[b.Id].Unit is not null).ToArray(), global);

        static ButtonOptions Binding(LegacyActionOptions value) => new()
        {
            Label = value.Label, Icon = value.Icon, Hotkey = value.Hotkey, Shortcut = value.Shortcut, Cursor = value.Cursor,
            Order = value.Order, Hidden = value.Hidden
        };

        ActionButtonBinding[] Buttons(Dictionary<string, ButtonOptions> source, bool global = false)
        {
            var buttons = new List<ActionButtonBinding>();
            int visible = 0;
            foreach (var (name, button) in source.OrderBy(p => p.Value.Order).ThenBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!declarations.TryGetValue(name, out var action) || global && action.Unit is not null)
                    throw new ArgumentException("Panel references unknown action: " + name);
                string key = button.Hotkey ?? "";
                string shortcut = button.Shortcut ?? "";
                int slot = button.Shortcut == null && button.Hotkey == null && !global && !button.Hidden ? visible + 1 : 0;
                if (shortcut.Length > 0 && (key.Length > 0 || buttons.Any(b => b.Shortcut == shortcut)))
                    throw new ArgumentException($"Duplicate shortcut or legacy hotkey on {name}.");
                if (key.Length > 32 || buttons.Any(b => key.Length > 0 && string.Equals(b.Hotkey, key, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Action hotkeys must be unique within a type.");
                if (!button.Hidden) visible++;
                buttons.Add(new(name, button.Label ?? action.Unit ?? name, button.Icon, key, button.Cursor, button.Hidden, button.Order) { Shortcut = shortcut, PanelSlot = slot });
            }
            return buttons.ToArray();
        }
    }
}
