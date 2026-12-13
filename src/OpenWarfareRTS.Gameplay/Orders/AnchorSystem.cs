using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class AnchorSystem(IOrderActors actors, IOrderMovement movement, IOrderWeapons weapons,
    IOrderActivities activities, IOrderEscorts escorts, StanceSystem stances, OrderCombat combat,
    IOrderActivation activation, Construction.ConstructionSystem? construction)
{
    private const int FollowGap = 512;

    internal bool CanTrackAnchor(int index, EntityId target, out int anchor)
    {
        anchor = -1;
        if (!actors.TryIndex(target, out int candidate) || index == candidate || !actors.IsOnMap(actors[candidate])) return false;
        uint owner = actors[index].Get<OwnershipState>().Owner;
        if (!actors.IsVisible(owner, target)) return false;
        anchor = candidate;
        return true;
    }

    internal bool StartsAnchorCycle(int index, int anchor)
    {
        for (int depth = 0; depth < actors.Count; depth++)
        {
            if (anchor == index) return true;
            ref var orders = ref actors[anchor].Get<OrderState>();
            if (!orders.HasOrder || orders.ActiveOrder.Kind is not (UnitActionKind.Defend or UnitActionKind.Follow) ||
                !actors.TryIndex(orders.ActiveOrder.Target, out anchor)) return false;
        }
        return true;
    }

    internal void UpdateAnchorOrder(int index, WeaponDefinition? weapon)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        var position = actor.Get<SpatialState>().Position;
        var order = orders.ActiveOrder;
        bool defend = order.Kind == UnitActionKind.Defend;
        int anchor = -1;
        if (order.Target != default && !CanTrackAnchor(index, order.Target, out anchor))
        {
            orders.HasOrder = false;
            orders.CombatTarget = default;
            orders.ProtectedAttackers = null;
            orders.LastAnchor = null;
            orders.OrderPhase = OrderPhase.Idle;
            combat.ClearAutomaticAim(index);
            GroundMovement.Halt(actor);
            return;
        }

        var center = anchor >= 0 ? actors[anchor].Get<SpatialState>().Position : order.Position;
        var previousAnchor = orders.LastAnchor;
        orders.LastAnchor = center;
        bool movable = actors.TypeOf(actor).Movable;
        long gap = orders.OrderPhase == OrderPhase.Holding ? FollowGap + 256 : FollowGap;
        bool near = anchor >= 0 ? actors.ActorDistanceSquared(actor, actors[anchor]) <= gap * gap
            : !movable || !motion.Moving && DistanceSquared(position, center) <= 64 * 64;
        bool pursue = defend && movable && stances[orders.Stance].CanPursue;
        bool refresh = (actors.Tick + actor.Get<EntityIdentity>().Id.Value) % 4 == 0;
        bool protectsAlly = defend && anchor >= 0 && actors.AreAllied(actor.Get<OwnershipState>().Owner,
            actors[anchor].Get<OwnershipState>().Owner);
        stances.Protect(ref orders, anchor, protectsAlly);
        int target = -1;
        bool finishedCombat = orders.CombatTarget != default;
        if (finishedCombat) weapon = weapons.OrderWeapon(index, target: orders.CombatTarget);
        if (defend && weapon is not null && stances[orders.Stance].Automatic)
        {
            int range = combat.RouteGuardRadius(index, weapon);
            if (!weapons.ValidTarget(index, orders.CombatTarget, weapon, out target) || !stances.AllowsAutomaticTarget(index, target, weapon) ||
                !combat.WithinAnchor(target, center, pursue ? 2L * range : range) ||
                !pursue && !weapons.InWeaponRange(index, target, weapon.Range, weapon))
                target = -1;
            if (target < 0 && (!finishedCombat || orders.PendingOrders is not { Count: > 0 }) &&
                (orders.OrderStarted == actors.Tick || refresh))
            {
                WeaponDefinition selected = weapon;
                target = combat.AcquireRouteTarget(index, center, range, pursue, ref selected);
                weapon = selected;
            }
        }

        if (target >= 0)
        {
            var targetId = actors[target].Get<EntityIdentity>().Id;
            bool sameTarget = orders.CombatTarget == targetId;
            orders.CombatTarget = targetId;
            combat.EngageAutomatic(index, target, weapon!, pursue, keepMoving: !pursue, sameTarget: sameTarget);
            return;
        }

        if (finishedCombat)
        {
            orders.CombatTarget = default;
            combat.ClearAutomaticAim(index);
        }
        if ((finishedCombat || near) && orders.PendingOrders is { Count: > 0 })
        {
            while (orders.PendingOrders.Count > 0)
                if (activation.StartOrder(index, orders.PendingOrders.Dequeue())) return;
        }
        if (protectsAlly)
        {
            var ward = actors[anchor];
            var task = ward.Get<OrderState>();
            if (orders.AutoBuild && task.HasOrder && task.ActiveOrder.Kind switch
                {
                    UnitActionKind.Build => construction?.CanBuild(actor, task.ActiveOrder.Target) == true,
                    UnitActionKind.UpgradeSupport => activities.CanSupportUpgradeProject(actor, task.ActiveOrder.Target),
                    _ => false
                } && activation.StartOrder(index, new(task.ActiveOrder.Kind, default, task.ActiveOrder.Target)))
            {
                orders.SuspendedOrder = order;
                return;
            }
            if (combat.AutomaticRepairWeapon(index, order.Target) is { } repair)
            {
                if (actors.TypeOf(actor).DroneEscort is { Role: DroneEscortRole.Engineering } engineer)
                {
                    if (escorts.CanReachWork(actor, center, engineer.Radius) &&
                        escorts.SuspendForDroneRepair(index, order.Target, order)) return;
                }
                else if (weapons.InWeaponRange(index, anchor, repair.Range, repair))
                {
                    if (movement.StopAllowed(actor.Get<EntityIdentity>().Type, position)) GroundMovement.Halt(actor);
                    orders.OrderPhase = OrderPhase.Engaging;
                    return;
                }
                near = false;
            }
        }
        if (near && !finishedCombat)
        {
            if (motion.Moving) GroundMovement.Halt(actor);
            orders.OrderPhase = OrderPhase.Holding;
            if (!defend && anchor >= 0 && !actors.TypeOf(actors[anchor]).Movable)
            {
                orders.HasOrder = false;
                orders.LastAnchor = null;
                orders.OrderPhase = OrderPhase.Idle;
            }
        }
        else if (movable && (finishedCombat || !previousAnchor.HasValue || refresh && (!motion.Moving || anchor >= 0)))
        {
            var goal = anchor >= 0 ? movement.TargetContact(anchor, position) : center;
            bool accepted = true;
            if (!motion.Moving || DistanceSquared(motion.Target, goal) > 256 * 256)
                accepted = movement.SetTarget(index, goal);
            orders.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Holding;
            if (!accepted && !motion.Moving && orders.PendingOrders is { Count: > 0 })
            {
                while (orders.PendingOrders.Count > 0)
                    if (activation.StartOrder(index, orders.PendingOrders.Dequeue())) return;
            }
        }
    }
}
