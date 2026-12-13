using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private bool StartRoute(int index, ref UnitOrder order, WorldPosition[]? groupContinuation, out bool bridgeWaiting)
    {
        bridgeWaiting = false;
        var entity = _entityHandles[index];
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityMotion = ref entity.Get<MotionState>();
        if (groupContinuation is not null)
            GroundMovement.FollowGroupContinuation(entity, _navigation!, groupContinuation, order.Cohort);
        else if (order.GlobalRoute && !UsesGlobalMoveRoutes)
        {
            if (!StopAllowed(entityIdentity.Type, order.Position))
            {
                EmitEvent(new(Tick, WorldEventKind.NoRoute, entityIdentity.Id, order.Position, entityIdentity.Type));
                return false;
            }
            _journeys.Remove(entityIdentity.Id.Value);
            bridgeWaiting = WaitForGlobalRoute(entity, order.Position);
        }
        else
        {
            bool transit = TransitMove(index, order.Position, out bridgeWaiting);
            if (!transit)
            {
                bridgeWaiting = ShouldWaitForBridgeMove(index, order.Position);
                if (bridgeWaiting) WaitForBridgeMove(index, order.Position);
                else if (!SetTarget(index, order.Position, keepGroupSlot: order.GroupAnchor.HasValue)) return false;
                _journeys.Remove(entityIdentity.Id.Value);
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
                    if (order.Kind == UnitActionKind.AttackMove || order.Kind == UnitActionKind.Move && _droneControllers.ContainsKey(entityIdentity.Id))
                        order = order with { Position = entityMotion.Target };
                    GroundMovement.AssignCohort(entity, order.Group, order.Cohort);
                }
            }
        }
        return true;
    }
}
