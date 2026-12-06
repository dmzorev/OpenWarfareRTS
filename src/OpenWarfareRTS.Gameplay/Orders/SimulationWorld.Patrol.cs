using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int MaximumPatrolPoints = 32;

    private bool AppendPatrolPoint(Entity actor, WorldPosition point)
    {
        ref var orders = ref actor.Get<OrderState>();
        var route = orders.PendingOrders is { Count: > 0 } queue ? queue.Last().PatrolRoute : null;
        if (route is null && orders.HasOrder) route = orders.ActiveOrder.PatrolRoute;
        if (route is null) return false;
        if (route[^1] == point) return true;
        bool pending = !ReferenceEquals(route, orders.ActiveOrder.PatrolRoute);
        if (route.Count >= MaximumPatrolPoints - (pending ? 1 : 0))
            EmitEvent(new(Tick, WorldEventKind.QueueFull, actor.Get<EntityIdentity>().Id));
        else route.Add(point);
        return true;
    }

    private bool SetPatrolLeg(int index, ref UnitOrder order, int firstPoint, out bool waiting)
    {
        var actor = _entityHandles[index];
        var origin = actor.Get<SpatialState>().Position;
        var route = order.PatrolRoute!;
        waiting = false;
        for (int step = 0; step < route.Count; step++)
        {
            int point = (firstPoint + step) % route.Count;
            var goal = route[point];
            if (goal == origin) continue;
            if (TransitMove(index, goal, out waiting))
            {
                order = order with { PatrolPoint = point, Position = goal };
                return true;
            }
            if (ShouldWaitForBridgeMove(index, goal))
            {
                _journeys.Remove(actor.Get<EntityIdentity>().Id.Value);
                WaitForBridgeMove(index, goal);
                waiting = true;
                order = order with { PatrolPoint = point, Position = goal };
                return true;
            }
            if (!SetTarget(index, goal, requireMove: true)) continue;
            _journeys.Remove(actor.Get<EntityIdentity>().Id.Value);
            GroundMovement.AssignCohort(actor, order.Group, order.Cohort);
            order = order with { PatrolPoint = point, Position = actor.Get<MotionState>().Target };
            return true;
        }
        return false;
    }

    private void UpdatePatrolOrder(int index)
    {
        var actor = _entityHandles[index];
        var id = actor.Get<EntityIdentity>();
        ref var orders = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        var position = actor.Get<SpatialState>().Position;
        bool fighting = orders.CombatTarget != default;
        if (!fighting && motion.Moving && orders.OrderPhase == OrderPhase.Waiting) orders.OrderPhase = OrderPhase.Moving;
        if (!fighting && orders.OrderPhase == OrderPhase.Withdrawing)
        {
            if (!motion.Moving) AdvancePatrol(index, orders.ActiveOrder.PatrolPoint, arrived: false);
            return;
        }
        if (!motion.Moving && (orders.OrderPhase == OrderPhase.Moving ||
            orders.OrderPhase == OrderPhase.Engaging && AtPatrolPoint(actor, orders.ActiveOrder.Position)))
        {
            // A rejected route also stops locomotion, but only arrival releases the queue.
            AdvancePatrol(index, orders.ActiveOrder.PatrolPoint + 1,
                arrived: AtPatrolPoint(actor, motion.Target) || AtPatrolPoint(actor, orders.ActiveOrder.Position));
            return;
        }
        if (!fighting && !motion.Moving && orders.OrderPhase == OrderPhase.Waiting) return;
        if (orders.Stance == UnitStance.HoldFire) return;

        var weapon = OrderWeapon(index, target: orders.CombatTarget);
        int target = -1;
        bool pursue = CanPursue(orders.Stance);
        if (weapon is not null)
        {
            var type = TypeOf(actor);
            int guard = RouteGuardRadius(index, weapon);
            int range = orders.Stance switch
            {
                UnitStance.Aggressive => Math.Max(guard, type.VisionRadius),
                UnitStance.Defensive => guard,
                _ => Math.Max(weapon.Range, CombatRange(index))
            };
            if (!ValidTarget(index, orders.CombatTarget, weapon, out target) ||
                !AllowsAutomaticTarget(index, target, weapon) || !(pursue
                    ? orders.Stance == UnitStance.Defensive
                        ? WithinAnchor(target, orders.DefenseOrigin ?? position, 2L * guard)
                        : WithinAnchor(target, position, range)
                    : InWeaponRange(index, target, weapon.Range, weapon)))
                target = -1;

            if (target < 0 && (!fighting || orders.Stance == UnitStance.Aggressive) &&
                (fighting || orders.OrderStarted == Tick || (Tick + id.Id.Value) % 4 == 0))
            {
                WeaponDefinition selected = weapon;
                target = AcquireRouteTarget(index, null, range, pursue, ref selected);
                weapon = selected;
                if (target >= 0 && orders.Stance == UnitStance.Defensive) orders.DefenseOrigin = position;
            }
        }
        if (target < 0)
        {
            if (fighting) ResumePatrolAfterCombat(index, rejoin: orders.Stance == UnitStance.Defensive);
            return;
        }
        var targetId = _entityHandles[target].Get<EntityIdentity>().Id;
        bool sameTarget = orders.CombatTarget == targetId;
        orders.CombatTarget = targetId;
        EngageAutomatic(index, target, weapon!, pursue, keepMoving: !pursue, sameTarget: sameTarget);
        if (orders.OrderPhase == OrderPhase.Waiting && !motion.Moving)
            ResumePatrolAfterCombat(index);
    }

    private void ResumePatrolAfterCombat(int index, bool rejoin = false)
    {
        var actor = _entityHandles[index];
        ref var orders = ref actor.Get<OrderState>();
        orders.CombatTarget = default;
        var origin = orders.DefenseOrigin;
        orders.DefenseOrigin = null;
        ClearAutomaticAim(index);
        if (orders.OrderPhase == OrderPhase.Moving) return;
        bool arrived = AtPatrolPoint(actor, orders.ActiveOrder.Position);
        if (!arrived && rejoin && origin is { } contact && SetTarget(index, contact, requireMove: true))
        {
            orders.OrderPhase = OrderPhase.Withdrawing;
            return;
        }
        AdvancePatrol(index, orders.ActiveOrder.PatrolPoint + (arrived ? 1 : 0), arrived);
    }

    private void AdvancePatrol(int index, int point, bool arrived)
    {
        var actor = _entityHandles[index];
        ref var orders = ref actor.Get<OrderState>();
        if (arrived && orders.PendingOrders is { Count: > 0 } queue)
            while (queue.TryDequeue(out var next))
                if (StartOrder(index, next)) return;

        if (orders.CombatTarget != default) ClearAutomaticAim(index);
        orders.CombatTarget = default;
        orders.DefenseOrigin = null;
        if (SetPatrolLeg(index, ref orders.ActiveOrder, point, out bool waiting))
        {
            orders.OrderPhase = waiting ? OrderPhase.Waiting : OrderPhase.Moving;
            return;
        }
        orders.HasOrder = false;
        orders.ActiveOrder = orders.ActiveOrder with { PatrolRoute = null, PatrolPoint = 0 };
        orders.OrderPhase = OrderPhase.Idle;
        Halt(index);
        var id = actor.Get<EntityIdentity>();
        EmitEvent(new(Tick, WorldEventKind.NoRoute, id.Id, UnitType: id.Type));
    }

    private bool AtPatrolPoint(Entity actor, WorldPosition point)
    {
        var position = actor.Get<SpatialState>().Position;
        if (TypeOf(actor).Flight is { Mode: FlightMode.ForwardFlight })
            return Navigation.AirMovement.Reached(actor.Get<SpatialState>().Previous, position, point, true, actor.Get<FlightState>().Speed);
        return IsAircraft(actor) ? DistanceSquared(position, point) == 0 : position == point;
    }
}
