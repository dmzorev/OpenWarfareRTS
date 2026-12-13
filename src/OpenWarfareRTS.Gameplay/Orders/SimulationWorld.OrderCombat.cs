using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private void AdvanceCombatOrder(int i, bool interruptedAttackMove)
    {
        var entity = _entityHandles[i];
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityOrders = ref entity.Get<OrderState>();
        ref var entityMotion = ref entity.Get<MotionState>();
        bool repair = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Repair;
        var weapon = OrderWeapon(i, repair, entityOrders.HasOrder ? entityOrders.ActiveOrder.Target : entityOrders.CombatTarget,
            designate: entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Attack or UnitActionKind.AttackMove);
        if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Attack && EscortProfile(entity) is not null &&
            (weapon is null || !ValidTarget(i, entityOrders.ActiveOrder.Target, weapon, out _, explicitOrder: true)))
        {
            bool active = CanEscortAttack(entity, entityOrders.ActiveOrder.Target);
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
        bool landed = IsAircraft(entity) && entity.Get<FlightState>().Phase == FlightPhase.Landed;
        bool planted = landed && IsAmbushDrone(TypeOf(entity)) && entityOrders.ActiveOrder.Kind == UnitActionKind.Land;
        bool landedTrap = !entityOrders.HasOrder && weapon.ConsumesSource && landed && !planted;
        bool closeDefense = weapon.Effect != WeaponEffect.Designate && EscortProfile(entity) is not null &&
            DesignationMount(entity) is not null;
        var policy = _stances[entityOrders.Stance];
        bool guard = autoDefending && policy.CanPursue && TypeOf(entity).Movable && !landedTrap && !closeDefense;
        int range = guard ? TypeOf(entity).GuardRadius ?? weapon.AcquireRange : weapon.Range;
        if (!guard && policy.Anchored && !attack)
            range = TypeOf(entity).GuardRadius ?? weapon.AcquireRange;
        if (!guard) range = Math.Min(weapon.Range, range);
        if (attack) entityOrders.CombatTarget = entityOrders.ActiveOrder.Target;
        var origin = entityOrders.DefenseOrigin;
        bool anchored = !attack && guard && policy.Anchored;
        if (!ValidTarget(i, entityOrders.CombatTarget, weapon, out int target, explicitOrder: attack) || !attack &&
            (!AllowsAutomaticTarget(i, target, weapon) || !(guard
                ? InGuardRange(i, target, range, weapon, out _, anchored ? origin : null) ||
                    policy.FreePursuit
                : InWeaponRange(i, target, range, weapon))))
        {
            if (entityOrders.CombatTarget.Value != 0 || interruptedAttackMove)
            {
                entityOrders.CombatTarget = default; entityPresentation.HasAim = false; entityPresentation.AimEntity = default;
                if (attack) { entityOrders.HasOrder = false; Halt(i); entityOrders.OrderPhase = OrderPhase.Idle; return; }
                if (aggressive) ResumeAttackMove(i);
                else if (origin is { } home && !entityOrders.HasOrder)
                {
                    SetTarget(i, home);
                    entityOrders.OrderPhase = entityMotion.Moving ? OrderPhase.Moving : OrderPhase.Idle;
                }
                else
                {
                    if (!entityOrders.HasOrder) Halt(i);
                    entityOrders.OrderPhase = entityOrders.HasOrder ? OrderPhase.Holding : OrderPhase.Idle;
                }
            }
            if (!entityOrders.HasOrder && entityOrders.DefenseOrigin.HasValue)
            {
                if (entityMotion.Moving) return;
                entityOrders.DefenseOrigin = null;
            }
            if (!policy.Automatic) return;
            if ((Tick + entityIdentity.Id.Value) % 4 != 0 && entityOrders.OrderStarted != Tick) return;
            target = AcquireWeaponTarget(i, weapon, range, guard, automatic: true);
            if (target < 0) return;
            entityOrders.CombatTarget = _entityHandles[target].Get<EntityIdentity>().Id;
            if (anchored) entityOrders.DefenseOrigin = entity.Get<SpatialState>().Position;
        }
        if (!attack && !planted && !(landedTrap || closeDefense) && (aggressive || !entityOrders.HasOrder))
        {
            EngageAutomatic(i, target, weapon, guard, keepMoving: aggressive && !guard);
            return;
        }
        entityPresentation.HasAim = true; entityPresentation.AimEntity = entityOrders.CombatTarget;
        if (repair && !PrepareAirWork(entity, DisplayAimPoint(target, entity.Get<SpatialState>().Position)))
        { entityOrders.OrderPhase = OrderPhase.Approaching; return; }
        if (!planted && InWeaponRange(i, target, weapon.Range, weapon) && (_types[entityIdentity.Type].Footprint is not null || StopAllowed(entityIdentity.Type, entity.Get<SpatialState>().Position))) { Halt(i); entityOrders.OrderPhase = OrderPhase.Engaging; }
        else if (TargetBelowMinimum(i, target, weapon) || entityOrders.OrderPhase == OrderPhase.Withdrawing && entityMotion.Moving)
        {
            if (attack && !repair && TypeOf(entity).Movable && !IsAircraft(entity) &&
                UpdateWithdrawal(i, target, weapon, entityOrders.OrderStarted == Tick))
                entityOrders.OrderPhase = OrderPhase.Withdrawing;
            else
            {
                Halt(i);
                entityOrders.OrderPhase = OrderPhase.Waiting;
            }
        }
        else if (attack && !repair && closeDefense)
        {
            Halt(i);
            entityOrders.OrderPhase = OrderPhase.Waiting;
        }
        else if ((guard || attack) && _types[entityIdentity.Type].Movable)
        {
            if (!entityMotion.Moving || (Tick + entityIdentity.Id.Value) % 4 == 0)
            {
                var goal = AimPoint(i, target);
                if (entityMotion.Target != goal)
                    SetTarget(i, goal, preservePursuitRoute: !repair && entityOrders.OrderPhase == OrderPhase.Approaching);
            }
            entityOrders.OrderPhase = entityMotion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
        else entityOrders.OrderPhase = OrderPhase.Waiting;
    }
}
