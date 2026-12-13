using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class PatrolSystem(IOrderActors actors, IOrderMovement movement, IOrderWeapons weapons,
    StanceSystem stances, OrderCombat combat, IOrderActivation activation)
{
    private const int MaximumPatrolPoints = 32;

    internal bool AppendPatrolPoint(Entity actor, WorldPosition point)
    {
        ref var orders = ref actor.Get<OrderState>();
        var route = orders.PendingOrders is { Count: > 0 } queue ? queue.Last().PatrolRoute : null;
        if (route is null && orders.HasOrder) route = orders.ActiveOrder.PatrolRoute;
        if (route is null) return false;
        if (route[^1] == point) return true;
        bool pending = !ReferenceEquals(route, orders.ActiveOrder.PatrolRoute);
        if (route.Count >= MaximumPatrolPoints - (pending ? 1 : 0))
            actors.Emit(new(actors.Tick, WorldEventKind.QueueFull, actor.Get<EntityIdentity>().Id));
        else route.Add(point);
        return true;
    }

    internal bool SetPatrolLeg(int index, ref UnitOrder order, int firstPoint, out bool waiting)
    {
        var actor = actors[index];
        var origin = actor.Get<SpatialState>().Position;
        var route = order.PatrolRoute!;
        waiting = false;
        for (int step = 0; step < route.Count; step++)
        {
            int point = (firstPoint + step) % route.Count;
            var goal = route[point];
            if (goal == origin) continue;
            if (movement.TransitMove(index, goal, out waiting))
            {
                order = order with { PatrolPoint = point, Position = goal };
                return true;
            }
            if (movement.ShouldWaitForBridgeMove(index, goal))
            {
                movement.CancelJourney(actor.Get<EntityIdentity>().Id);
                movement.WaitForBridgeMove(index, goal);
                waiting = true;
                order = order with { PatrolPoint = point, Position = goal };
                return true;
            }
            if (!movement.SetTarget(index, goal, requireMove: true)) continue;
            movement.CancelJourney(actor.Get<EntityIdentity>().Id);
            GroundMovement.AssignCohort(actor, order.Group, order.Cohort);
            order = order with { PatrolPoint = point, Position = actor.Get<MotionState>().Target };
            return true;
        }
        return false;
    }

    internal void UpdatePatrolOrder(int index)
    {
        var actor = actors[index];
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
        var policy = stances[orders.Stance];
        if (!policy.Automatic) return;

        var weapon = weapons.OrderWeapon(index, target: orders.CombatTarget);
        int target = -1;
        bool pursue = policy.CanPursue;
        if (weapon is not null)
        {
            var type = actors.TypeOf(actor);
            int guard = combat.RouteGuardRadius(index, weapon);
            int range = pursue ? policy.PatrolPursuitRange(guard, type.VisionRadius) : Math.Max(weapon.Range, stances.CombatRange(index));
            if (!weapons.ValidTarget(index, orders.CombatTarget, weapon, out target) ||
                !stances.AllowsAutomaticTarget(index, target, weapon) || !(pursue
                    ? policy.Anchored
                        ? combat.WithinAnchor(target, orders.DefenseOrigin ?? position, 2L * guard)
                        : combat.WithinAnchor(target, position, range)
                    : weapons.InWeaponRange(index, target, weapon.Range, weapon)))
                target = -1;

            if (target < 0 && (!fighting || policy.FreePursuit) &&
                (fighting || orders.OrderStarted == actors.Tick || (actors.Tick + id.Id.Value) % 4 == 0))
            {
                WeaponDefinition selected = weapon;
                target = combat.AcquireRouteTarget(index, null, range, pursue, ref selected);
                weapon = selected;
                if (target >= 0 && policy.Anchored) orders.DefenseOrigin = position;
            }
        }
        if (target < 0)
        {
            if (fighting) ResumePatrolAfterCombat(index, rejoin: policy.Anchored);
            return;
        }
        var targetId = actors[target].Get<EntityIdentity>().Id;
        bool sameTarget = orders.CombatTarget == targetId;
        orders.CombatTarget = targetId;
        combat.EngageAutomatic(index, target, weapon!, pursue, keepMoving: !pursue, sameTarget: sameTarget);
        if (orders.OrderPhase == OrderPhase.Waiting && !motion.Moving)
            ResumePatrolAfterCombat(index);
    }

    internal void ResumePatrolAfterCombat(int index, bool rejoin = false)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        orders.CombatTarget = default;
        var origin = orders.DefenseOrigin;
        orders.DefenseOrigin = null;
        combat.ClearAutomaticAim(index);
        if (orders.OrderPhase == OrderPhase.Moving) return;
        bool arrived = AtPatrolPoint(actor, orders.ActiveOrder.Position);
        if (!arrived && rejoin && origin is { } contact && movement.SetTarget(index, contact, requireMove: true))
        {
            orders.OrderPhase = OrderPhase.Withdrawing;
            return;
        }
        AdvancePatrol(index, orders.ActiveOrder.PatrolPoint + (arrived ? 1 : 0), arrived);
    }

    internal void AdvancePatrol(int index, int point, bool arrived)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        if (arrived && orders.PendingOrders is { Count: > 0 } queue)
            while (queue.TryDequeue(out var next))
                if (activation.StartOrder(index, next)) return;

        if (orders.CombatTarget != default) combat.ClearAutomaticAim(index);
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
        GroundMovement.Halt(actor);
        var id = actor.Get<EntityIdentity>();
        actors.Emit(new(actors.Tick, WorldEventKind.NoRoute, id.Id, UnitType: id.Type));
    }

    private bool AtPatrolPoint(Entity actor, WorldPosition point)
    {
        var position = actor.Get<SpatialState>().Position;
        if (actors.TypeOf(actor).Flight is { Mode: FlightMode.ForwardFlight })
            return Navigation.AirMovement.Reached(actor.Get<SpatialState>().Previous, position, point, true, actor.Get<FlightState>().Speed);
        return actor.Has<FlightState>() ? DistanceSquared(position, point) == 0 : position == point;
    }
}
