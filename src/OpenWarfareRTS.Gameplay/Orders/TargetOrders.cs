using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class AttackOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target) =>
        actor.Systems.Combat.CanEngage(actor.Index, target, repair: false) || actor.Systems.Escorts.CanEscortAttack(actor.Entity, target) ? actor.Halt() : actor.Reject();
    public override void Advance(in OrderExecution actor) => actor.Systems.Combat.AdvanceCombatOrder(actor.Index, actor.Interrupted);
}

internal sealed class RepairOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target) =>
        actor.Systems.Combat.CanEngage(actor.Index, target, repair: true) ? actor.Halt() : actor.Reject();
    public override void Advance(in OrderExecution actor)
    {
        // Engineering drones receive a delegated repair with an explicit ability slot.
        if (actor.Order.Ability >= 0) actor.Systems.Targets.UpdateAbilityOrder(actor.Index);
        else actor.Systems.Combat.AdvanceCombatOrder(actor.Index, actor.Interrupted);
    }
}

internal sealed class ContactOrder : OrderHandler
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) => actor.Systems.Weapons.TryGetContact(actor.Owner, actor.Order.ContactId, out var contact) &&
        actor.Systems.Weapons.HasContactWeapon(actor.Index, contact) && actor.Halt();
    public override void Advance(in OrderExecution actor) => actor.Systems.Targets.UpdateContactOrder(actor.Index);
}

internal sealed class ForceFireOrder : OrderHandler
{
    private static bool CanStart(in OrderExecution actor) => actor.Owner != 0 &&
        actor.Systems.Weapons.OrderWeapon(actor.Index, target: actor.Order.Target, forced: true, groundPoint: actor.Order.Position) is not null;
    public override bool StartAt(in OrderExecution actor, WorldPosition point) =>
        CanStart(actor) ? actor.Halt() : actor.Reject();
    public override bool StartOn(in OrderExecution actor, EntityId target)
    {
        if (!CanStart(actor) || !actor.Systems.Actors.TryGetEntity(target, out var victim)) return actor.Reject();
        actor.RememberPosition(victim.Get<SpatialState>().Position);
        return actor.Halt();
    }
    public override void Advance(in OrderExecution actor) => actor.Systems.Targets.UpdateForceFire(actor.Index);
}

internal sealed class AbilityOrder : OrderHandler
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) => actor.Halt();
    public override bool StartOn(in OrderExecution actor, EntityId target) => actor.Halt();
    public override void Advance(in OrderExecution actor) => actor.Systems.Targets.UpdateAbilityOrder(actor.Index);
}

internal sealed class CaptureOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target) =>
        actor.Systems.Capture?.CanStart(actor.Entity, target) == true ? actor.Halt() : actor.Reject();
    public override void Advance(in OrderExecution actor) => actor.Systems.Capture!.Advance(actor.Entity, actor.Tick);
}

internal sealed class BuildOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target) =>
        actor.Systems.Activities.CanSupportUpgradeProject(actor.Entity, target) ? actor.DelegateUpgrade() :
        actor.Systems.Construction?.CanBuild(actor.Entity, target) == true ? actor.Halt() : actor.Reject();
    public override void Advance(in OrderExecution actor) => actor.Systems.Construction!.UpdateOrder(actor.Entity, actor.Order);
}

internal sealed class UpgradeSupportOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target) => actor.Systems.Activities.CanSupportUpgradeProject(actor.Entity, target) && actor.Halt();
    public override void Advance(in OrderExecution actor) => actor.Systems.Upgrades.UpdateUpgradeSupport(actor.Index);
}
