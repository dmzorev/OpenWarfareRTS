namespace OpenWarfareRTS.Core.Orders;

internal sealed class EnterOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target)
    {
        if (actor.Systems.Transport?.CanStartOrder(actor.Entity, actor.Order) != true) return actor.Reject();
        return actor.CheckBoarding(target) && actor.Halt();
    }
    public override void Advance(in OrderExecution actor) => actor.Systems.Transport!.UpdateEnter(actor.Entity, actor.Order);
}

internal sealed class PickupOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target) =>
        actor.Systems.Transport?.CanStartOrder(actor.Entity, actor.Order) == true ? actor.Halt() : actor.Reject();
    public override void Advance(in OrderExecution actor) => actor.Systems.Transport!.UpdatePickup(actor.Entity, actor.Order);
}

internal sealed class UnloadOrder : OrderHandler
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) =>
        actor.Systems.Transport?.CanStartOrder(actor.Entity, actor.Order) == true
            ? actor.Systems.Transport.PrepareUnloadOrder(actor.Entity, point) : actor.Reject();
    // A targeted drop carries both the passenger ID and the landing point.
    public override bool StartOn(in OrderExecution actor, EntityId target) => StartAt(actor, actor.Order.Position);
    public override void Advance(in OrderExecution actor) => actor.Systems.Transport!.UpdateUnload(actor.Entity, actor.Order);
}

internal class ReturnOrder : OrderHandler
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) => actor.Systems.Activities.StartFlightOrder(actor.Entity, actor.Order) || actor.Reject();
    public override bool StartOn(in OrderExecution actor, EntityId target) => actor.Systems.Activities.StartFlightOrder(actor.Entity, actor.Order) || actor.Reject();
    public override void Advance(in OrderExecution actor) => actor.SetPhase(OrderPhase.Waiting);
}

// An aircraft can land at a point or on behalf of a boarding passenger.
internal sealed class LandOrder : ReturnOrder
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point)
    {
        if (!base.StartAt(actor, point)) return false;
        if (OrderTraits.IsAmbushDrone(actor.Type)) actor.Systems.Escorts.DetachEscort(actor.Id);
        return true;
    }
    public override bool StartOn(in OrderExecution actor, EntityId target) => StartAt(actor, actor.Order.Position);
}
