using Execution = OpenWarfareRTS.Core.SimulationWorld.OrderExecution;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class AttackOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target) =>
        actor.CanEngage(target, repair: false) || actor.CanSendEscort(target) ? actor.Halt() : actor.Reject();
    public override void Advance(in Execution actor) => actor.Engage();
}

internal sealed class RepairOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target) =>
        actor.CanEngage(target, repair: true) ? actor.Halt() : actor.Reject();
    public override void Advance(in Execution actor) => actor.Engage();
}

internal sealed class ContactOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) => actor.CanTrackContact && actor.Halt();
    public override void Advance(in Execution actor) => actor.AttackContact();
}

internal sealed class ForceFireOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) =>
        actor.CanForceFire ? actor.Halt() : actor.Reject();
    public override bool StartOn(in Execution actor, EntityId target)
    {
        if (!actor.CanForceFire) return actor.Reject();
        actor.RememberTargetPosition(target);
        return actor.Halt();
    }
    public override void Advance(in Execution actor) => actor.ForceFire();
}

internal sealed class AbilityOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) => actor.Halt();
    public override bool StartOn(in Execution actor, EntityId target) => actor.Halt();
    public override void Advance(in Execution actor) => actor.UseAbility();
}

internal sealed class CaptureOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target) =>
        actor.Capture?.CanStart(actor.Entity, target) == true ? actor.Halt() : actor.Reject();
    public override void Advance(in Execution actor) => actor.Capture!.Advance(actor.Entity, actor.Tick);
}

internal sealed class BuildOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target) =>
        actor.CanSupportUpgrade(target) ? actor.DelegateUpgrade() :
        actor.Construction?.CanBuild(actor.Entity, target) == true ? actor.Halt() : actor.Reject();
    public override void Advance(in Execution actor) => actor.Construction!.UpdateOrder(actor.Entity, actor.Order);
}

internal sealed class UpgradeSupportOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target) => actor.CanSupportUpgrade(target) && actor.Halt();
    public override void Advance(in Execution actor) => actor.SupportUpgrade();
}
