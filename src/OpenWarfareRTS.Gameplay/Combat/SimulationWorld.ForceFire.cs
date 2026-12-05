using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private WeaponDefinition? ForceFireWeapon(int index, UnitOrder order) =>
        OrderWeapon(index, target: order.Target, forced: true, groundPoint: order.Position);

    private void UpdateForceFire(int index)
    {
        var actor = _entityHandles[index];
        ref var orders = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        ref var visual = ref actor.Get<PresentationState>();
        var order = orders.ActiveOrder;
        var identity = actor.Get<EntityIdentity>();
        var position = actor.Get<SpatialState>().Position;
        int target = -1;
        if (order.Target != default)
        {
            if (!_indices.TryGetValue(order.Target, out target) || !IsOnMap(_entityHandles[target]))
            {
                EndForceFire(index);
                return;
            }
            if (!IsVisible(actor.Get<OwnershipState>().Owner, order.Target))
            {
                if (orders.CombatTarget != default)
                {
                    orders.CombatTarget = default;
                    ClearAutomaticAim(index);
                    if (TypeOf(actor).Movable && SetTarget(index, order.Position, requireMove: true))
                    {
                        orders.OrderPhase = OrderPhase.Approaching;
                        return;
                    }
                    EndForceFire(index);
                }
                else if (!motion.Moving) EndForceFire(index);
                return;
            }
            orders.ActiveOrder = order = order with { Position = _entityHandles[target].Get<SpatialState>().Position };
        }

        var weapon = ForceFireWeapon(index, order);
        if (weapon is null)
        {
            EndForceFire(index);
            return;
        }
        bool ground = target < 0;
        bool tooClose = false;
        bool inRange = ground
            ? ContactInRange(index, order.Position, weapon, out tooClose)
            : InWeaponRange(index, target, weapon.Range, weapon);
        if (!ground) tooClose = TargetBelowMinimum(index, target, weapon);
        orders.CombatTarget = order.Target;
        visual.HasAim = true;
        visual.AimEntity = order.Target;
        visual.AimPoint = order.Position;
        if (inRange && (TypeOf(actor).Footprint is not null || StopAllowed(identity.Type, position)))
        {
            Halt(index);
            orders.OrderPhase = OrderPhase.Engaging;
        }
        else if (tooClose || orders.OrderPhase == OrderPhase.Withdrawing && motion.Moving)
        {
            if (TypeOf(actor).Movable && !IsAircraft(actor) &&
                UpdateWithdrawal(index, target, weapon, orders.OrderStarted == Tick, ground ? order.Position : null))
                orders.OrderPhase = OrderPhase.Withdrawing;
            else
            {
                Halt(index);
                orders.OrderPhase = OrderPhase.Waiting;
            }
        }
        else if (TypeOf(actor).Movable)
        {
            if (orders.OrderStarted == Tick || (Tick + identity.Id.Value) % 4 == 0)
            {
                var goal = ground ? order.Position : AimPoint(index, target);
                if (!motion.Moving || motion.Target != goal) SetTarget(index, goal);
            }
            orders.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
        else orders.OrderPhase = OrderPhase.Waiting;
    }

    private void EndForceFire(int index)
    {
        ref var orders = ref _entityHandles[index].Get<OrderState>();
        orders.HasOrder = false;
        orders.CombatTarget = default;
        orders.OrderPhase = OrderPhase.Idle;
        Halt(index);
        ClearAutomaticAim(index);
        while (!orders.HasOrder && orders.PendingOrders is { Count: > 0 } queue)
            StartOrder(index, queue.Dequeue());
    }
}
