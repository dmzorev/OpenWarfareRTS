using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private readonly Dictionary<string, Button> _upgradeButtons = new();
    private uint UpgradeOwner => CommandOwner != 0 ? CommandOwner : _constructionViewer;
    private IEnumerable<EntityPose> UpgradeTargets() => _selection.Ids.ToArray()
        .Where(id => _selectionPoses.ContainsKey(id) && _selectionPoses[id].UnitType == _activeType).Select(id => _selectionPoses[id]);

    private static string UpgradeLabel(string id) => id switch
    {
        "owned" => "Оборудовать шахту",
        "rockets" => "Ракетная установка",
        "cannon" => "Пушка",
        "firing-ports" => "Бойницы для пехоты",
        "expanded" => "Гарнизон на 8 мест",
        "mixed" => "Пулемёт и ракеты",
        "air-defense" => "Зенитная установка",
        "heavy" => "Тяжёлое производство",
        "drone-machinegun" => "Пулемётный дрон",
        "drone-grenade" => "Гранатный дрон",
        "drone-kamikaze" => "Дрон-камикадзе",
        _ => id
    };

    private bool UpgradeAvailable(EntityPose target, UpgradeDefinition upgrade, uint owner) =>
        owner != 0 && !target.Construction.Active && target.Upgrade.Project is null &&
        (target.Upgrade.Completed is null || upgrade.DroneEscort is not null && target.Upgrade.Completed != upgrade.Id) &&
        (upgrade.ClaimNeutral ? target.Presentation.Owner == 0 &&
            (_catalog!.Units[target.UnitType].Supply?.Role != SupplyRole.Mine || target.Supply.Amount > 0) : target.Presentation.Owner == owner);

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
        var upgrade = _catalog!.Units[target.UnitType].DefaultUpgrade;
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
        _session!.Submit(CommandKind.StartUpgrade, entity: actor, targetEntity: target, action: variant, queued: queued, owner: owner);

    private void ActivateUpgrade(UpgradeDefinition variant)
    {
        foreach (var target in UpgradeTargets())
        {
            uint owner = UpgradeOwner;
            if (!UpgradeAvailable(target, variant, owner)) continue;
            SubmitUpgrade(target.Id, target.Id, variant.Id, owner: owner);
            return;
        }
        _notice = "Апгрейд недоступен для выбранных юнитов.";
    }

    private void AddUpgradeButtons()
    {
        var row = (Container?)_terminalBuildCards ?? _customRow!;
        foreach (var upgrade in _catalog!.Units[_activeType].Upgrades)
        {
            var button = _terminal is null ? IconButton(UpgradeLabel(upgrade.Id), null, 120)
                : CatalogueTile($"{UpgradeLabel(upgrade.Id)}\n{upgrade.Cost:N0}", HudGlyph("action-upgrade"));
            button.Pressed += () => ActivateUpgrade(upgrade);
            button.TooltipText = $"{UpgradeLabel(upgrade.Id)} · {upgrade.Cost:N0} кр.\n" +
                (upgrade.DroneEscort is not null ? "Оператор заменяет дрон. Время подготовки равно времени производства дрона." :
                    upgrade.Support ? "Разместить оплаченный проект. Свободный инженер подъедет автоматически; другого можно назначить по проекту." : "Выполняется самостоятельно.");
            row.AddChild(button);
            _upgradeButtons.Add(upgrade.Id, button);
        }
        var cancel = _terminal is null ? IconButton("Отменить апгрейд", null, 120)
            : CatalogueTile("Отменить", HudGlyph("action-cancel"));
        cancel.TooltipText = "Отменить текущий апгрейд";
        cancel.Visible = false;
        cancel.Pressed += () =>
        {
            if (Selected() is { } pose && pose.Upgrade.Project is not null && Controls(pose.Upgrade.Payer))
                CancelUpgrade(pose.Id, pose.Upgrade.Payer);
        };
        row.AddChild(cancel);
        _upgradeButtons.Add("", cancel);
    }

    private void UpdateUpgradeButtons(UnitDefinition type, EntityId[] ids)
    {
        foreach (var upgrade in type.Upgrades)
        {
            if (!_upgradeButtons.TryGetValue(upgrade.Id, out var button)) continue;
            var poses = UpgradeTargets();
            button.Disabled = !poses.Any(p => UpgradeAvailable(p, upgrade, UpgradeOwner));
            var building = poses.FirstOrDefault(p => p.Upgrade.Project == upgrade.Id);
            string label = UpgradeLabel(upgrade.Id);
            button.Text = _terminal is not null
                ? $"{label}\n{(building.Id == default ? upgrade.Cost.ToString("N0") : $"{100 * building.Upgrade.Work / building.Upgrade.Required}%")}"
                : building.Id == default ? label : $"{label} {100 * building.Upgrade.Work / building.Upgrade.Required}%";
            if (upgrade.DroneEscort is not null)
                button.Modulate = poses.Any(p => p.Upgrade.Completed == upgrade.Id || p.Upgrade.Project == upgrade.Id)
                    ? ActiveButtonColor : Colors.White;
        }
        if (_upgradeButtons.TryGetValue("", out var cancel))
            cancel.Visible = Selected() is { } pose && pose.Upgrade.Project is not null && Controls(pose.Upgrade.Payer);
    }

    private void CancelUpgrade(EntityId target, uint owner) =>
        _session!.Submit(CommandKind.CancelUpgrade, owner: owner, targetEntity: target);

    private ConstructionProjectPose? UpgradePreview()
    {
        if (_activeType < 0 || _activeRecipients.Length == 0 || _catalog!.Units[_activeType].ConstructionRange <= 0 ||
            _sitePlacement is not null || _placing || _armedAction is not null || _armedCustom is not null ||
            CommandPoint(_pointer) is not { } point || Pick(point) is not { } target ||
            ContextUpgrade(target) is not { } command) return null;
        return UpgradeGhost(target, command.Upgrade.Id, CommandOwner);
    }

    private static ConstructionProjectPose UpgradeGhost(EntityPose target, string variant, uint owner) =>
        new(target.Id, owner, target.UnitType, target.Current, false, variant, target.Presentation.BodyFacing)
        { QuarterTurns = target.QuarterTurns };
}
