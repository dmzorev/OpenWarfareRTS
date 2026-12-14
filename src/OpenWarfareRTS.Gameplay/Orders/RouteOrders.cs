using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal class MoveOrder : OrderHandler
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) =>
        actor.Type.Movable ? actor.StartRoute() : actor.Reject();
    public override void Advance(in OrderExecution actor) { } // Movement phase owns the route.
}

internal sealed class AttackMoveOrder : MoveOrder
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) =>
        actor.Systems.Weapons.OrderWeapon(actor.Index, target: actor.Order.Target, designate: true) is not null || actor.Type.DroneEscort is { Role: DroneEscortRole.Engineering }
            ? base.StartAt(actor, point) : actor.Reject();

    public override void Advance(in OrderExecution actor)
    {
        if (actor.EscortRoute) actor.Systems.Combat.AdvanceEscortAttackMove(actor.Index, actor.EscortWeapon);
        else
        {
            actor.Systems.Combat.AdvanceCombatOrder(actor.Index, actor.Interrupted);
            actor.Systems.Observations.AcquireOnRoute(actor);
        }
    }

    public override void OnStanceChanged(in OrderExecution actor, UnitStance previous)
    {
        actor.State.DefenseOrigin = null;
        if (actor.PolicyFor(previous).CanPursue && !actor.Policy.CanPursue && actor.CombatTarget != default)
        {
            actor.State.CombatTarget = default;
            actor.Systems.Combat.ResumeAttackMove(actor.Index);
        }
        actor.ClearAim();
    }
}

internal sealed class PatrolOrder : OrderHandler
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) => actor.StartPatrol();
    public override void Advance(in OrderExecution actor)
    {
        actor.Systems.Patrol.UpdatePatrolOrder(actor.Index);
        if (!actor.EscortRoute) actor.Systems.Observations.AcquireOnRoute(actor);
    }

    public override void OnStanceChanged(in OrderExecution actor, UnitStance previous)
    {
        if (actor.CombatTarget != default && (!actor.Policy.Automatic || actor.PolicyFor(previous).CanPursue && !actor.Policy.CanPursue))
            actor.Systems.Patrol.ResumePatrolAfterCombat(actor.Index);
        else actor.State.DefenseOrigin = actor.Policy.Anchored && actor.CombatTarget != default ? actor.Position : null;
        actor.ClearAim();
    }
}

internal class StopOrder : OrderHandler
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point) =>
        actor.Type.Movable ? actor.TryMove(actor.Position) : actor.Halt();
    public override void Advance(in OrderExecution actor)
    {
        if (!actor.Moving) actor.Systems.Combat.AdvanceCombatOrder(actor.Index, actor.Interrupted);
    }
}

internal sealed class HoldOrder : StopOrder;

internal class FollowOrder : OrderHandler
{
    public override bool StartOn(in OrderExecution actor, EntityId target) =>
        actor.Type.Movable && actor.Systems.Anchors.CanTrackAnchor(actor.Index, target, out int anchor) &&
        !actor.Systems.Anchors.StartsAnchorCycle(actor.Index, anchor) ? actor.Halt() : actor.Reject();
    public override void Advance(in OrderExecution actor) => actor.Systems.Anchors.UpdateAnchorOrder(
        actor.Index, actor.EscortRoute ? actor.EscortWeapon : actor.Systems.Weapons.OrderWeapon(actor.Index, target: actor.Order.Target));
}

internal sealed class DefendOrder : FollowOrder
{
    public override bool StartAt(in OrderExecution actor, WorldPosition point)
    {
        if (actor.Type.Movable)
        {
            if (!actor.TryMove(point)) return false;
            actor.RememberPosition(actor.Entity.Get<MotionState>().Target);
            return true;
        }
        long radius = actor.Type.GuardRadius ?? actor.Systems.Stances.CombatRange(actor.Index);
        return actor.Systems.Weapons.OrderWeapon(actor.Index) is not null && DistanceSquared(actor.Position, point) <= radius * radius;
    }

    public override void OnStanceChanged(in OrderExecution actor, UnitStance previous)
    {
        actor.State.DefenseOrigin = null;
        if (actor.PolicyFor(previous).CanPursue && !actor.Policy.CanPursue && actor.CombatTarget != default)
            actor.Systems.Anchors.UpdateAnchorOrder(actor.Index, weapon: null);
        actor.ClearAim();
    }
}
