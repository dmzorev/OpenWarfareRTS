using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal sealed class OrderCombat(IOrderActors actors, IOrderMovement movement, IOrderWeapons weapons,
    IOrderActivities activities, IOrderEscorts escorts, StanceSystem stances)
{
    internal bool CanEngage(int index, EntityId target, bool repair) =>
        weapons.OrderWeapon(index, repair, target, designate: !repair) is { } weapon &&
        weapons.ValidTarget(index, target, weapon, out _, explicitOrder: true);

    internal void AdvanceCombatOrder(int i, bool interruptedAttackMove)
    {
        var entity = actors[i];
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityOrders = ref entity.Get<OrderState>();
        ref var entityMotion = ref entity.Get<MotionState>();
        bool repair = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Repair;
        var weapon = weapons.OrderWeapon(i, repair, entityOrders.HasOrder ? entityOrders.ActiveOrder.Target : entityOrders.CombatTarget,
            designate: entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Attack or UnitActionKind.AttackMove);
        if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Attack && escorts.HasEscort(entity) &&
            (weapon is null || !weapons.ValidTarget(i, entityOrders.ActiveOrder.Target, weapon, out _, explicitOrder: true)))
        {
            bool active = escorts.CanEscortAttack(entity, entityOrders.ActiveOrder.Target);
            entityOrders.CombatTarget = active ? entityOrders.ActiveOrder.Target : default;
            entityOrders.HasOrder = active;
            entityOrders.OrderPhase = active ? OrderPhase.Engaging : OrderPhase.Idle;
            return;
        }
        if (weapon is null) return;
        if (entity.Get<OwnershipState>().Owner == 0) return;
        ref var entityPresentation = ref entity.Get<PresentationState>();
        bool attack = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Attack or UnitActionKind.Repair;
        bool aggressive = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.AttackMove;
        bool autoDefending = aggressive || !entityOrders.HasOrder;
        var type = actors.TypeOf(entity);
        bool landed = entity.Has<FlightState>() && entity.Get<FlightState>().Phase == FlightPhase.Landed;
        bool planted = landed && OrderTraits.IsAmbushDrone(type) && entityOrders.ActiveOrder.Kind == UnitActionKind.Land;
        bool landedTrap = !entityOrders.HasOrder && weapon.ConsumesSource && landed && !planted;
        bool closeDefense = weapon.Effect != WeaponEffect.Designate && escorts.HasEscort(entity) &&
            escorts.HasDesignator(entity);
        var policy = stances[entityOrders.Stance];
        bool guard = autoDefending && policy.CanPursue && type.Movable && !landedTrap && !closeDefense;
        int range = guard ? type.GuardRadius ?? weapon.AcquireRange : weapon.Range;
        if (!guard && policy.Anchored && !attack)
            range = type.GuardRadius ?? weapon.AcquireRange;
        if (!guard) range = Math.Min(weapon.Range, range);
        if (attack) entityOrders.CombatTarget = entityOrders.ActiveOrder.Target;
        var origin = entityOrders.DefenseOrigin;
        bool anchored = !attack && guard && policy.Anchored;
        if (!weapons.ValidTarget(i, entityOrders.CombatTarget, weapon, out int target, explicitOrder: attack) || !attack &&
            (!stances.AllowsAutomaticTarget(i, target, weapon) || !(guard
                ? weapons.InGuardRange(i, target, range, weapon, anchored ? origin : null) ||
                    policy.FreePursuit
                : weapons.InWeaponRange(i, target, range, weapon))))
        {
            if (entityOrders.CombatTarget.Value != 0 || interruptedAttackMove)
            {
                entityOrders.CombatTarget = default; entityPresentation.HasAim = false; entityPresentation.AimEntity = default;
                if (attack) { entityOrders.HasOrder = false; GroundMovement.Halt(entity); entityOrders.OrderPhase = OrderPhase.Idle; return; }
                if (aggressive) ResumeAttackMove(i);
                else if (origin is { } home && !entityOrders.HasOrder)
                {
                    movement.SetTarget(i, home);
                    entityOrders.OrderPhase = entityMotion.Moving ? OrderPhase.Moving : OrderPhase.Idle;
                }
                else
                {
                    if (!entityOrders.HasOrder) GroundMovement.Halt(entity);
                    entityOrders.OrderPhase = entityOrders.HasOrder ? OrderPhase.Holding : OrderPhase.Idle;
                }
            }
            if (!entityOrders.HasOrder && entityOrders.DefenseOrigin.HasValue)
            {
                if (entityMotion.Moving) return;
                entityOrders.DefenseOrigin = null;
            }
            if (!policy.Automatic) return;
            if ((actors.Tick + entityIdentity.Id.Value) % 4 != 0 && entityOrders.OrderStarted != actors.Tick) return;
            target = weapons.Acquire(i, weapon, range, guard);
            if (target < 0) return;
            entityOrders.CombatTarget = actors[target].Get<EntityIdentity>().Id;
            if (anchored) entityOrders.DefenseOrigin = entity.Get<SpatialState>().Position;
        }
        if (!attack && !planted && !(landedTrap || closeDefense) && (aggressive || !entityOrders.HasOrder))
        {
            EngageAutomatic(i, target, weapon, guard, keepMoving: aggressive && !guard);
            return;
        }
        entityPresentation.HasAim = true; entityPresentation.AimEntity = entityOrders.CombatTarget;
        if (repair && !activities.PrepareAirWork(entity, weapons.DisplayAimPoint(target, entity.Get<SpatialState>().Position)))
        { entityOrders.OrderPhase = OrderPhase.Approaching; return; }
        if (!planted && weapons.InWeaponRange(i, target, weapon.Range, weapon) && (type.Footprint is not null || movement.StopAllowed(entityIdentity.Type, entity.Get<SpatialState>().Position))) { GroundMovement.Halt(entity); entityOrders.OrderPhase = OrderPhase.Engaging; }
        else if (weapons.TargetBelowMinimum(i, target, weapon) || entityOrders.OrderPhase == OrderPhase.Withdrawing && entityMotion.Moving)
        {
            if (attack && !repair && type.Movable && !entity.Has<FlightState>() &&
                movement.UpdateWithdrawal(i, target, weapon, entityOrders.OrderStarted == actors.Tick))
                entityOrders.OrderPhase = OrderPhase.Withdrawing;
            else
            {
                GroundMovement.Halt(entity);
                entityOrders.OrderPhase = OrderPhase.Waiting;
            }
        }
        else if (attack && !repair && closeDefense)
        {
            GroundMovement.Halt(entity);
            entityOrders.OrderPhase = OrderPhase.Waiting;
        }
        else if ((guard || attack) && type.Movable)
        {
            if (!entityMotion.Moving || (actors.Tick + entityIdentity.Id.Value) % 4 == 0)
            {
                var goal = weapons.AimPoint(i, target);
                if (entityMotion.Target != goal)
                    movement.SetTarget(i, goal, preservePursuitRoute: !repair && entityOrders.OrderPhase == OrderPhase.Approaching);
            }
            entityOrders.OrderPhase = entityMotion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
        else entityOrders.OrderPhase = OrderPhase.Waiting;
    }

    internal int AcquireRouteTarget(int index, WorldPosition? center, int range, bool pursue, ref WeaponDefinition weapon)
    {
        var actor = actors[index];
        var type = actors.TypeOf(actor);
        int enabled = weapons.ActiveMounts(actor);
        int best = Acquire(weapon);
        long distance = best < 0 ? long.MaxValue : actors.ActorDistanceSquared(actor, actors[best]);
        var firstWeapon = weapon;
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var other = type.Weapons[i].Weapon;
            if (other == firstWeapon || (enabled & (1 << i)) == 0 || other.Effect != WeaponEffect.Damage || !weapons.CanAutoFireMount(actor, i))
                continue;
            int candidate = Acquire(other);
            if (candidate < 0) continue;
            long next = actors.ActorDistanceSquared(actor, actors[candidate]);
            if (best >= 0 && (next > distance || next == distance &&
                actors[candidate].Get<EntityIdentity>().Id.Value >= actors[best].Get<EntityIdentity>().Id.Value))
                continue;
            best = candidate;
            distance = next;
            weapon = other;
        }
        return best;

        int Acquire(WeaponDefinition mount) => weapons.Acquire(index, mount,
            !pursue && !center.HasValue ? Math.Min(range, mount.Range) : range, pursue, center);
    }

    internal WeaponDefinition? AutomaticRepairWeapon(int index, EntityId target = default)
    {
        var actor = actors[index];
        var type = actors.TypeOf(actor);
        int enabled = weapons.ActiveMounts(actor);
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var weapon = type.Weapons[i].Weapon;
            if (weapon.Effect == WeaponEffect.Repair && (enabled & (1 << i)) != 0 &&
                actor.Get<CombatState>().Weapons[i].AutoCast &&
                (target == default || weapons.ValidTarget(index, target, weapon, out _))) return weapon;
        }
        return null;
    }

    internal bool WithinAnchor(int target, WorldPosition anchor, long radius)
    {
        var position = actors[target].Get<SpatialState>().Position;
        return radius != 0 && DistanceSquared(anchor, position) <= radius * radius;
    }

    internal void EngageAutomatic(int index, int target, WeaponDefinition weapon, bool pursue, bool keepMoving, bool sameTarget = true)
    {
        var actor = actors[index];
        var id = actor.Get<EntityIdentity>();
        ref var orders = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        ref var visual = ref actor.Get<PresentationState>();
        visual.HasAim = true;
        visual.AimEntity = orders.CombatTarget;
        if (weapons.InWeaponRange(index, target, weapon.Range, weapon))
        {
            if (keepMoving && motion.Moving && CanFireOnRoute(index, orders.CombatTarget))
            {
                orders.OrderPhase = OrderPhase.Moving;
                return;
            }
            if (actor.Has<FlightState>() || actors.TypeOf(actor).Footprint is not null || movement.StopAllowed(id.Type, actor.Get<SpatialState>().Position))
            {
                GroundMovement.Halt(actor);
                orders.OrderPhase = OrderPhase.Engaging;
                return;
            }
        }
        bool newDefense = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Defend && orders.OrderStarted == actors.Tick;
        if (pursue && actors.TypeOf(actor).Movable && (!motion.Moving || newDefense || (actors.Tick + id.Id.Value) % 4 == 0))
        {
            var goal = weapons.AimPoint(index, target);
            if (!motion.Moving || motion.Target != goal)
                movement.SetTarget(index, goal, preservePursuitRoute: sameTarget && orders.OrderPhase == OrderPhase.Approaching);
            orders.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
    }

    private bool CanFireOnRoute(int index, EntityId target)
    {
        var actor = actors[index];
        var type = actors.TypeOf(actor);
        int enabled = weapons.ActiveMounts(actor);
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var mount = type.Weapons[i];
            if ((enabled & (1 << i)) == 0 || !mount.FireWhileMoving || mount.Weapon.Effect != WeaponEffect.Damage ||
                !weapons.CanAutoFireMount(actor, i))
                continue;
            if (weapons.ValidTarget(index, target, mount.Weapon, out int enemy) && weapons.InWeaponRange(index, enemy, mount.Weapon.Range, mount.Weapon))
                return true;
        }
        return false;
    }

    internal void ClearAutomaticAim(int index)
    {
        ref var visual = ref actors[index].Get<PresentationState>();
        visual.HasAim = false;
        visual.AimEntity = default;
        weapons.CancelWindups(index);
    }

    internal int RouteGuardRadius(int index, WeaponDefinition weapon)
    {
        var actor = actors[index];
        int? radius = actors.TypeOf(actor).GuardRadius;
        if (radius == 0 && escorts.HasSortie(actor.Get<EntityIdentity>().Id))
            return weapon.Range;
        return radius ?? Math.Max(weapon.Range, stances.CombatRange(index));
    }

    internal void AdvanceEscortAttackMove(int index, WeaponDefinition? weapon)
    {
        var drone = actors[index];
        ref var orders = ref drone.Get<OrderState>();

        var position = drone.Get<SpatialState>().Position;
        bool pursue = stances[orders.Stance].CanPursue;
        int victim = -1;
        if (weapon is not null && stances[orders.Stance].Automatic)
        {
            int range = RouteGuardRadius(index, weapon);
            if (!weapons.ValidTarget(index, orders.CombatTarget, weapon, out victim) || !stances.AllowsAutomaticTarget(index, victim, weapon) ||
                !(pursue ? WithinAnchor(victim, orders.DefenseOrigin ?? position, range) :
                    weapons.InWeaponRange(index, victim, weapon.Range, weapon)))
            {
                victim = orders.OrderStarted == actors.Tick || (actors.Tick + drone.Get<EntityIdentity>().Id.Value) % 4 == 0
                    ? weapons.Acquire(index, weapon, range, pursue) : -1;
                orders.DefenseOrigin = victim >= 0 && stances[orders.Stance].Anchored ? position : null;
            }
        }
        if (victim >= 0)
        {
            orders.CombatTarget = actors[victim].Get<EntityIdentity>().Id;
            EngageAutomatic(index, victim, weapon!, pursue, keepMoving: !pursue);
            return;
        }
        if (orders.CombatTarget != default) ClearAutomaticAim(index);
        orders.CombatTarget = default;
        if (DistanceSquared(position, orders.ActiveOrder.Position) == 0)
        {
            orders.HasOrder = false;
            GroundMovement.Halt(drone);
            orders.OrderPhase = OrderPhase.Idle;
        }
        else ResumeAttackMove(index);
    }

    internal void ResumeAttackMove(int index)
    {
        var actor = actors[index];
        ref var orders = ref actor.Get<OrderState>();
        orders.DefenseOrigin = null;
        if (!movement.ResumeJourney(index, actor.Get<EntityIdentity>().Id))
        {
            movement.SetTarget(index, orders.ActiveOrder.Position);
            GroundMovement.AssignCohort(actor, orders.ActiveOrder.Group, orders.ActiveOrder.Cohort);
            orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Moving : OrderPhase.Idle;
        }
    }
}
