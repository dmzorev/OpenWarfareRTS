using Execution = OpenWarfareRTS.Core.SimulationWorld.OrderExecution;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class EnterOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target)
    {
        if (actor.Transport?.CanStartOrder(actor.Entity, actor.Order) != true) return actor.Reject();
        return actor.CheckBoarding(target) && actor.Halt();
    }
    public override void Advance(in Execution actor) => actor.Transport!.UpdateEnter(actor.Entity, actor.Order);
}

internal sealed class PickupOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target) =>
        actor.Transport?.CanStartOrder(actor.Entity, actor.Order) == true ? actor.Halt() : actor.Reject();
    public override void Advance(in Execution actor) => actor.Transport!.UpdatePickup(actor.Entity, actor.Order);
}

internal sealed class UnloadOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) =>
        actor.Transport?.CanStartOrder(actor.Entity, actor.Order) == true
            ? actor.Transport.PrepareUnloadOrder(actor.Entity, point) : actor.Reject();
    // A targeted drop carries both the passenger ID and the landing point.
    public override bool StartOn(in Execution actor, EntityId target) => StartAt(actor, actor.Order.Position);
    public override void Advance(in Execution actor) => actor.Transport!.UpdateUnload(actor.Entity, actor.Order);
}

internal class ReturnOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) => actor.StartFlight() || actor.Reject();
    public override bool StartOn(in Execution actor, EntityId target) => actor.StartFlight() || actor.Reject();
    public override void Advance(in Execution actor) => actor.SetPhase(OrderPhase.Waiting);
}

// An aircraft can land at a point or on behalf of a boarding passenger.
internal sealed class LandOrder : ReturnOrder
{
    public override bool StartAt(in Execution actor, WorldPosition point) =>
        base.StartAt(actor, point) && actor.ReleaseAmbushDrone();
    public override bool StartOn(in Execution actor, EntityId target) => StartAt(actor, actor.Order.Position);
}
