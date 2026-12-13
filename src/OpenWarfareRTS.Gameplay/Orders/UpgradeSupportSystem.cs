using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class UpgradeSupportSystem(IOrderActors actors, IOrderMovement movement, IOrderActivities activities)
{
    internal void UpdateUpgradeSupport(int index)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        var identity = actor.Get<EntityIdentity>();
        if (!activities.CanSupportUpgradeProject(actor, orders.ActiveOrder.Target) || !actors.TryGetEntity(orders.ActiveOrder.Target, out var target))
        {
            orders.HasOrder = false;
            orders.OrderPhase = OrderPhase.Idle;
            GroundMovement.Halt(actor);
            return;
        }

        var position = actor.Get<SpatialState>().Position;
        if (!activities.PrepareAirWork(actor, target.Get<SpatialState>().Position)) { orders.OrderPhase = OrderPhase.Approaching; return; }
        if (!activities.InUpgradeRange(actor, target) || actors.TypeOf(actor).Movable && !movement.StopAllowed(identity.Type, position))
        {
            if (actors.TypeOf(target).Footprint is not null)
            {
                if (!actor.Get<MotionState>().Moving && (actors.Tick + identity.Id.Value) % 4 == 0)
                    foreach (var point in activities.UpgradeApproaches(actor, target))
                        if (movement.SetTarget(index, point) && actor.Get<MotionState>().Moving) break;
            }
            else if ((actors.Tick + identity.Id.Value) % 4 == 0 || orders.OrderStarted == actors.Tick)
            {
                var goal = ObjectGeometry.ClosestPoint(actors.TypeOf(target), target.Get<SpatialState>().Position, position);
                if (actor.Get<MotionState>().Target != goal || !actor.Get<MotionState>().Moving) movement.SetTarget(index, goal);
            }
            orders.OrderPhase = OrderPhase.Approaching;
            return;
        }
        GroundMovement.Halt(actor);
        orders.OrderPhase = OrderPhase.Engaging;
        activities.SupportUpgrade(target, actor);
    }
}
