using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class OrderRoutes(IOrderActors actors, IOrderMovement movement, IOrderEscorts escorts)
{
    internal bool StartRoute(int index, ref UnitOrder order, WorldPosition[]? groupContinuation, out bool bridgeWaiting)
    {
        bridgeWaiting = false;
        var entity = actors[index];
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityMotion = ref entity.Get<MotionState>();
        if (groupContinuation is not null)
            movement.FollowGroupContinuation(entity, groupContinuation, order.Cohort);
        else if (order.GlobalRoute && !movement.UsesGlobalMoveRoutes)
        {
            if (!movement.StopAllowed(entityIdentity.Type, order.Position))
            {
                actors.Emit(new(actors.Tick, WorldEventKind.NoRoute, entityIdentity.Id, order.Position, entityIdentity.Type));
                return false;
            }
            movement.CancelJourney(entityIdentity.Id);
            bridgeWaiting = movement.WaitForGlobalRoute(entity, order.Position);
        }
        else
        {
            bool transit = movement.TransitMove(index, order.Position, out bridgeWaiting);
            if (!transit)
            {
                bridgeWaiting = movement.ShouldWaitForBridgeMove(index, order.Position);
                if (bridgeWaiting) movement.WaitForBridgeMove(index, order.Position);
                else if (!movement.SetTarget(index, order.Position, keepGroupSlot: order.GroupAnchor.HasValue)) return false;
                movement.CancelJourney(entityIdentity.Id);
            }
            // Validate and project regular Move targets using the same rules in either mode.
            // A closed bridge keeps its normal waiting order until the bridge can be used.
            if (order.GlobalRoute && !bridgeWaiting)
            {
                if (!transit) order = order with { Position = entityMotion.Target };
                bridgeWaiting = entityMotion.Moving;
                entityMotion.Moving = false;
            }
            else
            {
                order = order with { GlobalRoute = false };
                if (!transit && !bridgeWaiting)
                {
                    if (order.Kind == UnitActionKind.AttackMove || order.Kind == UnitActionKind.Move && escorts.IsDrone(entityIdentity.Id))
                        order = order with { Position = entityMotion.Target };
                    GroundMovement.AssignCohort(entity, order.Group, order.Cohort);
                }
            }
        }
        return true;
    }
}
