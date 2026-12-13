using Execution = OpenWarfareRTS.Core.SimulationWorld.OrderExecution;

namespace OpenWarfareRTS.Core.Orders;

internal class MoveOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) =>
        actor.Type.Movable ? actor.StartRoute() : actor.Reject();
    public override void Advance(in Execution actor) { } // Movement phase owns the route.
}

internal sealed class AttackMoveOrder : MoveOrder
{
    public override bool StartAt(in Execution actor, WorldPosition point) =>
        actor.HasAttack || actor.Type.DroneEscort is { Role: DroneEscortRole.Engineering }
            ? base.StartAt(actor, point) : actor.Reject();
    public override void Advance(in Execution actor) => actor.Engage();
}

internal sealed class PatrolOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) => actor.StartPatrol();
    public override void Advance(in Execution actor) => actor.Patrol();
}

internal class StopOrder : OrderHandler
{
    public override bool StartAt(in Execution actor, WorldPosition point) =>
        actor.Type.Movable ? actor.TryMove(actor.Position) : actor.Halt();
    public override void Advance(in Execution actor)
    {
        if (!actor.Moving) actor.Engage();
    }
}

internal sealed class HoldOrder : StopOrder;

internal class FollowOrder : OrderHandler
{
    public override bool StartOn(in Execution actor, EntityId target) =>
        actor.Type.Movable && actor.CanFollow(target) ? actor.Halt() : actor.Reject();
    public override void Advance(in Execution actor) => actor.TrackAnchor();
}

internal sealed class DefendOrder : FollowOrder
{
    public override bool StartAt(in Execution actor, WorldPosition point)
    {
        if (actor.Type.Movable) return actor.MoveToAnchor(point);
        long radius = actor.Type.GuardRadius ?? actor.CombatRange;
        return actor.HasWeapon && DistanceSquared(actor.Position, point) <= radius * radius;
    }
}
