using System;
using System.Collections.Generic;
using System.Linq;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal readonly record struct UpgradeCard(UpgradeDefinition Definition, ActionButtonBinding? Binding)
{
    internal static IEnumerable<UpgradeCard> ForTypes(UnitCatalog catalog, IEnumerable<int> types)
    {
        var selectedTypes = types.ToArray();
        var bindings = selectedTypes.SelectMany(type => catalog.Presentations[type].UpgradeButtons)
            .DistinctBy(binding => binding.Id).ToDictionary(binding => binding.Id, StringComparer.Ordinal);
        foreach (var upgrade in selectedTypes.SelectMany(type => catalog.Units[type].Upgrades).DistinctBy(upgrade => upgrade.Id))
            yield return new(upgrade, bindings.GetValueOrDefault(upgrade.Id));
    }

    internal static bool CanStart(UnitDefinition type, EntityPose target, UpgradeDefinition upgrade, uint owner) =>
        owner != 0 && !target.Construction.Active && target.Carrier == default && target.Upgrade.Project is null &&
        type.CanInstall(upgrade, target.Upgrade) && (upgrade.ClaimNeutral
            ? target.Presentation.Owner == 0 && (type.Supply?.Role != SupplyRole.Mine || target.Supply.Amount > 0)
            : target.Presentation.Owner == owner);

    internal static bool CanCancel(EntityPose target, uint owner) =>
        owner != 0 && target.Upgrade.Payer == owner && target.Upgrade.Project is not null;

    internal static bool Installed(UnitDefinition type, UpgradePose pose, string id) =>
        pose.Completed == id || type.HasEquipment(id, pose);

    internal static double Progress(UpgradePose pose) =>
        pose.Required > 0 ? Math.Clamp(100.0 * pose.Work / pose.Required, 0, 100) : 0;

    internal static WorldCommand StartCommand(EntityId actor, EntityId target, string variant, uint owner, bool queued = false) =>
        new(0, 0, 0, CommandKind.StartUpgrade, actor, Owner: owner, TargetEntity: target, Action: variant, Queued: queued);

    internal static WorldCommand CancelCommand(EntityId target, uint payer) =>
        new(0, 0, 0, CommandKind.CancelUpgrade, Owner: payer, TargetEntity: target);
}
