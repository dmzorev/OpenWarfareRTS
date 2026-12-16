using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private readonly Dictionary<string, Button> _upgradeButtons = new();
    private uint UpgradeOwner => _quickProducers.Length > 0 && _selectionPoses.TryGetValue(_quickProducers[0], out var producer)
        ? producer.Presentation.Owner : CommandOwner != 0 ? CommandOwner : _constructionViewer;
    private IEnumerable<EntityPose> UpgradeTargets()
    {
        if (_quickProductionType != QuickSelectorType.None)
            return ProductionRecipients().Select(id => _selectionPoses[id]);
        int type = SelectionProductionType();
        return _selection.Snapshot().Where(id => _selectionPoses.TryGetValue(id, out var pose) && pose.UnitType == type)
            .Select(id => _selectionPoses[id]);
    }

    private static string UpgradeLabel(string id) => id switch
    {
        "owned" => Loc.Text("upgrades.equip-mine"),
        "rockets" => Loc.Text("upgrades.missile-launcher"),
        "cannon" => Loc.Text("hud.cannon"),
        "firing-ports" => Loc.Text("upgrades.infantry-firing-ports"),
        "expanded" => Loc.Text("upgrades.8-garrison-slots"),
        "mixed" => Loc.Text("upgrades.machine-gun-and-missiles"),
        "air-defense" => Loc.Text("upgrades.anti-air-turret"),
        "heavy" => Loc.Text("upgrades.heavy-production"),
        "drone-machinegun" => Loc.Text("upgrades.machine-gun-drone"),
        "drone-grenade" => Loc.Text("upgrades.grenade-drone"),
        "drone-kamikaze" => Loc.Text("upgrades.kamikaze-drone"),
        _ => id
    };

    private bool UpgradeAvailable(EntityPose target, UpgradeDefinition upgrade, uint owner) =>
        UpgradeCard.CanStart(_catalog!.Units[target.UnitType], target, upgrade, owner);

    private bool CanSupportUpgrade(EntityPose actor, EntityPose target)
    {
        var type = _catalog!.Units[actor.UnitType].WithRotation(actor.QuarterTurns);
        if (actor.Id == target.Id || type.ConstructionRange <= 0 || actor.Construction.Active ||
            actor.Upgrade.Active || actor.TerrainStranded) return false;
        return type.Movable || ObjectGeometry.DistanceSquared(type, actor.Current, _catalog.Units[target.UnitType].WithRotation(target.QuarterTurns),
            target.Current, out _, out _) <= (long)type.ConstructionRange * type.ConstructionRange;
    }

    private (EntityId Actor, UpgradeDefinition Upgrade)? ContextUpgrade(EntityPose target)
    {
        var type = _catalog!.Units[target.UnitType];
        var upgrade = target.Upgrade.Project is { } project
            ? type.Upgrades.FirstOrDefault(u => u.Id == project)
            : type.DefaultUpgrade;
        if (upgrade is not { Support: true } || !(UpgradeAvailable(target, upgrade, CommandOwner) ||
            target.Upgrade.Project == upgrade.Id && target.Upgrade.Payer == CommandOwner)) return null;
        foreach (var id in ActiveRecipients())
            if (CanSupportUpgrade(_selectionPoses[id], target)) return (id, upgrade);
        return null;
    }

    private bool TryContextUpgrade(EntityPose target, bool queued = false)
    {
        if (ContextUpgrade(target) is not { } command) return false;
        SubmitUpgrade(command.Actor, target.Id, command.Upgrade.Id, queued: queued);
        return true;
    }

    private void SubmitUpgrade(EntityId actor, EntityId target, string variant, bool queued = false, uint owner = 0) =>
        _session!.Submit(UpgradeCard.StartCommand(actor, target, variant, owner, queued));

    private void ActivateUpgrade(UpgradeDefinition variant)
    {
        foreach (var target in UpgradeTargets())
        {
            uint owner = UpgradeOwner;
            var recipe = _catalog!.Units[target.UnitType].Upgrades.FirstOrDefault(u => u.Id == variant.Id);
            if (recipe is null || !UpgradeAvailable(target, recipe, owner)) continue;
            SubmitUpgrade(target.Id, target.Id, recipe.Id, owner: owner);
            return;
        }
        _notice = "upgrades.upgrade-unavailable-for-selected-units";
    }

    private ActionButtonBinding? UpgradeBinding(string id) =>
        ProductionTypes().SelectMany(type => _catalog!.Presentations[type].UpgradeButtons).FirstOrDefault(b => b.Id == id);

    private IEnumerable<UpgradeCard> PanelUpgrades() => UpgradeCard.ForTypes(_catalog!, ProductionTypes());

    private EntityPose? PendingPanelUpgrade()
    {
        if (_quickProductionType == QuickSelectorType.None && Selected() is { } selected && selected.UnitType == SelectionProductionType())
                return selected.Upgrade.Project is not null && Controls(selected.Upgrade.Payer) ? selected : null;
        var running = UpgradeTargets().FirstOrDefault(pose => pose.Upgrade.Project is not null && Controls(pose.Upgrade.Payer));
        return running.Id == default ? null : running;
    }

    private string UpgradeButtonLabel(string id) =>
        UpgradeBinding(id)?.Label is { Length: > 0 } label ? Loc.Text(label) : UpgradeLabel(id);

    private string UpgradeShortcut(string id, ActionButtonBinding? binding)
    {
        if (binding is { Shortcut.Length: > 0 }) return PanelShortcut(binding);
        if (!_upgradeButtons.ContainsKey(id)) return "";
        return Hotkeys.SlotId("upgrade", _upgradeButtons.Keys.TakeWhile(key => key != id).Count() + 1);
    }

    private void AddUpgradeButtons()
    {
        var row = (Container?)_terminalBuildCards ?? _customRow!;
        foreach (var (upgrade, binding) in PanelUpgrades().OrderBy(card => card.Binding?.Order ?? 0))
        {
            if (binding?.Hidden == true) continue;
            string label = UpgradeButtonLabel(upgrade.Id);
            var icon = binding?.Icon is { } path ? GD.Load<Texture2D>(path) :
                ProductionTypes().Select(type => StateIcon(type, upgrade.Id)).FirstOrDefault(texture => texture is not null)
                ?? HudGlyph("action-upgrade");
            var button = _terminal is null ? IconButton(label, icon, 120)
                : CatalogueTile($"{label}\n{upgrade.Cost:N0}", icon);
            AddHudBadge(button).Name = "UpgradeKey";
            button.Pressed += () => ActivateUpgrade(upgrade);
            row.AddChild(button);
            _upgradeButtons.Add(upgrade.Id, button);
        }
        var cancel = _terminal is null ? IconButton(Loc.Text("upgrades.cancel-upgrade"), null, 120)
            : CatalogueTile(Loc.Text("upgrades.cancel"), HudGlyph("action-cancel"));
        cancel.TooltipText = Loc.Text("upgrades.cancel-current-upgrade");
        cancel.Visible = false;
        cancel.Pressed += () =>
        {
            if (PendingPanelUpgrade() is { } running) CancelUpgrade(running.Id, running.Upgrade.Payer);
        };
        if (_terminalBuildCards is not null)
        {
            var ordered = _productCards.Select(card => (card.Binding.Order, card.Binding.Id, card.Button))
                .Concat(_upgradeButtons.Select(pair => (Order: UpgradeBinding(pair.Key)?.Order ?? 0, Id: pair.Key, Button: pair.Value)))
                .OrderBy(item => item.Order).ThenBy(item => item.Id, StringComparer.Ordinal);
            int index = 0;
            foreach (var item in ordered) row.MoveChild(item.Button, index++);
        }
        row.AddChild(cancel);
        _upgradeButtons.Add("", cancel);
    }

    private void UpdateUpgradeButtons()
    {
        if (_upgradeButtons.Count == 0) return;
        var targets = UpgradeTargets().ToArray();
        foreach (var (upgrade, binding) in PanelUpgrades())
        {
            if (!_upgradeButtons.TryGetValue(upgrade.Id, out var button)) continue;
            var poses = targets.Where(p => _catalog!.Units[p.UnitType].Upgrades.Any(u => u.Id == upgrade.Id));
            button.Disabled = !poses.Any(p => UpgradeAvailable(p, _catalog!.Units[p.UnitType].Upgrades.First(u => u.Id == upgrade.Id), UpgradeOwner));
            var building = poses.FirstOrDefault(p => p.Upgrade.Project == upgrade.Id);
            string label = UpgradeButtonLabel(upgrade.Id);
            string hotkey = Hotkeys.Label(UpgradeShortcut(upgrade.Id, binding));
            button.GetNode<Label>("UpgradeKey").Text = hotkey;
            string shortcut = hotkey.Length == 0 ? "" : $" [{hotkey}]";
            button.TooltipText = Loc.Format("upgrades.upgrade-cost", label, shortcut, upgrade.Cost) +
                (upgrade.DroneEscort is not null ? Loc.Text("upgrades.the-operator-replaces-the-drone-preparation") :
                    upgrade.Support ? Loc.Text("upgrades.place-the-paid-project-a-free") : Loc.Text("upgrades.runs-automatically"));
            int progress = (int)UpgradeCard.Progress(building.Upgrade);
            button.Text = _terminal is not null
                ? $"{label}\n{(building.Id == default ? upgrade.Cost.ToString("N0") : $"{progress}%")}"
                : building.Id == default ? label : $"{label} {progress}%";
            if (upgrade.DroneEscort is not null || upgrade.Group is not null)
                button.Modulate = poses.Any(p => p.Upgrade.Project == upgrade.Id ||
                    UpgradeCard.Installed(_catalog!.Units[p.UnitType], p.Upgrade, upgrade.Id))
                    ? ActiveButtonColor : Colors.White;
        }
        if (_upgradeButtons.TryGetValue("", out var cancel))
            cancel.Visible = PendingPanelUpgrade() is not null;
    }

    private void CancelUpgrade(EntityId target, uint owner) =>
        _session!.Submit(UpgradeCard.CancelCommand(target, owner));

    private ConstructionProjectPose? UpgradePreview()
    {
        if (_activeType < 0 || _activeRecipients.Length == 0 || _catalog!.Units[_activeType].ConstructionRange <= 0 ||
            _sitePlacement is not null || _placing || _armedAction is not null || _armedCustom is not null || _armedGlobal is not null ||
            CommandPoint(_pointer) is not { } point || Pick(point) is not { } target ||
            ContextUpgrade(target) is not { } command) return null;
        return UpgradeGhost(target, command.Upgrade.Id, CommandOwner);
    }

    private static ConstructionProjectPose UpgradeGhost(EntityPose target, string variant, uint owner) =>
        new(target.Id, owner, target.UnitType, target.Current, false, variant, target.Presentation.BodyFacing)
        { QuarterTurns = target.QuarterTurns };
}
