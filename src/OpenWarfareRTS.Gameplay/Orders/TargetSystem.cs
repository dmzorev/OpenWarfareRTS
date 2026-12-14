using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class TargetSystem(IOrderActors actors, IOrderMovement movement, IOrderWeapons weapons,
    IOrderActivities activities, OrderCombat combat, IOrderActivation activation)
{
    internal void UpdateForceFire(int index)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        ref var visual = ref actor.Get<PresentationState>();
        var order = orders.ActiveOrder;
        var identity = actor.Get<EntityIdentity>();
        var position = actor.Get<SpatialState>().Position;
        int target = -1;
        if (order.Target != default)
        {
            if (!actors.TryIndex(order.Target, out target) || !actors.IsOnMap(actors[target]))
            {
                EndForceFire(index);
                return;
            }
            if (!actors.IsVisible(actor.Get<OwnershipState>().Owner, order.Target))
            {
                if (orders.CombatTarget != default)
                {
                    orders.CombatTarget = default;
                    combat.ClearAutomaticAim(index);
                    if (actors.TypeOf(actor).Movable && movement.SetTarget(index, order.Position, requireMove: true))
                    {
                        orders.OrderPhase = OrderPhase.Approaching;
                        return;
                    }
                    EndForceFire(index);
                }
                else if (!motion.Moving) EndForceFire(index);
                return;
            }
            orders.ActiveOrder = order = order with { Position = actors[target].Get<SpatialState>().Position };
        }

        var weapon = weapons.OrderWeapon(index, target: order.Target, forced: true, groundPoint: order.Position);
        if (weapon is null)
        {
            EndForceFire(index);
            return;
        }
        bool ground = target < 0;
        bool tooClose = false;
        bool inRange = ground
            ? weapons.ContactInRange(index, order.Position, weapon, out tooClose)
            : weapons.InWeaponRange(index, target, weapon.Range, weapon);
        if (!ground) tooClose = weapons.TargetBelowMinimum(index, target, weapon);
        orders.CombatTarget = order.Target;
        visual.HasAim = true;
        visual.AimEntity = order.Target;
        visual.AimPoint = order.Position;
        if (inRange && (actors.TypeOf(actor).Footprint is not null || movement.StopAllowed(identity.Type, position)))
        {
            GroundMovement.Halt(actors[index]);
            orders.OrderPhase = OrderPhase.Engaging;
        }
        else if (tooClose || orders.OrderPhase == OrderPhase.Withdrawing && motion.Moving)
        {
            if (actors.TypeOf(actor).Movable && !actor.Has<FlightState>() &&
                movement.UpdateWithdrawal(index, target, weapon, orders.OrderStarted == actors.Tick, ground ? order.Position : null))
                orders.OrderPhase = OrderPhase.Withdrawing;
            else
            {
                GroundMovement.Halt(actors[index]);
                orders.OrderPhase = OrderPhase.Waiting;
            }
        }
        else if (actors.TypeOf(actor).Movable)
        {
            if (orders.OrderStarted == actors.Tick || (actors.Tick + identity.Id.Value) % 4 == 0)
            {
                var goal = ground ? order.Position : weapons.AimPoint(index, target);
                if (!motion.Moving || motion.Target != goal) movement.SetTarget(index, goal);
            }
            orders.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
        else orders.OrderPhase = OrderPhase.Waiting;
    }

    private void EndForceFire(int index)
    {
        ref var orders = ref actors[index].Get<OrderState>();
        orders.HasOrder = false;
        orders.CombatTarget = default;
        orders.OrderPhase = OrderPhase.Idle;
        GroundMovement.Halt(actors[index]);
        combat.ClearAutomaticAim(index);
        while (!orders.HasOrder && orders.PendingOrders is { Count: > 0 } queue)
            activation.StartOrder(index, queue.Dequeue());
    }

    internal void UpdateContactOrder(int index)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        if (!weapons.TryGetContact(actor.Get<OwnershipState>().Owner, orders.ActiveOrder.ContactId, out var contact) ||
            !weapons.HasContactWeapon(index, contact))
        {
            EndContactOrder(index);
            return;
        }
        orders.ActiveOrder = orders.ActiveOrder with { Position = contact.Position };
        ref var view = ref actor.Get<PresentationState>();
        view.HasAim = true;
        view.AimEntity = default;
        view.AimPoint = contact.Position;
        if (weapons.HasContactWeapon(index, contact, inRange: true) &&
            (actors.TypeOf(actor).Footprint is not null || movement.StopAllowed(actor.Get<EntityIdentity>().Type, actor.Get<SpatialState>().Position)))
        {
            GroundMovement.Halt(actors[index]);
            orders.OrderPhase = OrderPhase.Engaging;
        }
        else if (!weapons.HasContactWeapon(index, contact, outsideMinimum: true))
        {
            GroundMovement.Halt(actors[index]);
            orders.OrderPhase = OrderPhase.Waiting;
        }
        else if (actors.TypeOf(actor).Movable)
        {
            var motion = actor.Get<MotionState>();
            if (!motion.Moving || (actors.Tick + actor.Get<EntityIdentity>().Id.Value) % 4 == 0)
                movement.SetTarget(index, contact.Position);
            orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
        else orders.OrderPhase = OrderPhase.Waiting;
    }

    internal void EndContactOrder(int index)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        orders.HasOrder = false;
        orders.OrderPhase = OrderPhase.Idle;
        actor.Get<PresentationState>().HasAim = false;
        GroundMovement.Halt(actors[index]);
        weapons.CancelWindups(index);
    }

    internal void UpdateAbilityOrder(int index)
    {
        var actor = actors[index];
        var type = actors.TypeOf(actor);
        ref var orders = ref actor.Get<OrderState>();
        var order = orders.ActiveOrder;
        var action = type.Abilities[order.Ability];
        if (action.Kind == AbilityKind.Harvest)
        {
            if (!activities.AssignHarvest(index, order.Target)) EndContactOrder(index);
            return;
        }
        if (action.Kind == AbilityKind.Deploy)
        {
            activities.UpdateDeployment(index, order, action);
            return;
        }

        var identity = actor.Get<EntityIdentity>();
        int mount = weapons.AbilityMount(identity.Type, order.Ability);
        var weapon = type.Weapons[mount].Weapon;
        var aim = order.Position;
        if (order.Target != default)
        {
            if (!weapons.ValidTarget(index, order.Target, weapon, out int target))
            {
                orders.HasOrder = false;
                GroundMovement.Halt(actor);
                return;
            }
            aim = weapons.DisplayAimPoint(target, actor.Get<SpatialState>().Position);
        }
        if (weapon.Effect == WeaponEffect.Repair && !activities.PrepareAirWork(actor, aim))
        {
            orders.OrderPhase = OrderPhase.Approaching;
            return;
        }

        ref var view = ref actor.Get<PresentationState>();
        view.HasAim = true;
        view.AimEntity = order.Target;
        view.AimPoint = aim;
        bool inRange = weapons.AbilityInRange(index, order, weapon, out bool tooClose);
        if (inRange || tooClose)
        {
            GroundMovement.Halt(actor);
            orders.OrderPhase = inRange ? OrderPhase.Engaging : OrderPhase.Waiting;
        }
        else if (type.Movable)
        {
            ref var motion = ref actor.Get<MotionState>();
            if (!motion.Moving || (actors.Tick + identity.Id.Value) % 4 == 0) movement.SetTarget(index, aim);
            orders.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
        else orders.OrderPhase = OrderPhase.Waiting;
    }
}
