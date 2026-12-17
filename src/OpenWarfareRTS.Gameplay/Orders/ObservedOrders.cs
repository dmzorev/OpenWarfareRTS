using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core.Orders;

/// <summary>Bind only to visible actors. While obscured, use the observer's published position and type.</summary>
internal sealed class ObservedOrders(OrderSystem orders)
{
    internal bool ApproachingContact(int index, UnitOrder order)
    {
        if (order.ContactId == 0 || order.Kind == UnitActionKind.AttackContact) return false;
        if (order.Kind != UnitActionKind.Ability) return true;
        var actor = orders.Actors[index];
        if (orders.Actors.TypeOf(actor).Abilities[order.Ability].Kind != AbilityKind.Weapon) return true;
        int mount = orders.Weapons.AbilityMount(actor.Get<EntityIdentity>().Type, order.Ability);
        var weapon = orders.Actors.TypeOf(actor).Weapons[mount].Weapon;
        return !orders.Weapons.TryGetContact(actor.Get<OwnershipState>().Owner, order.ContactId, out var mark) ||
            !weapon.CanAttackContact(mark);
    }

    internal bool Resolve(int index, ref UnitOrder order)
    {
        var actor = orders.Actors[index];
        uint owner = actor.Get<OwnershipState>().Owner;
        if (order.ContactId == 0 && (order.Target == default || !orders.Actors.HasObservers ||
            orders.Actors.IsVisible(owner, order.Target))) return true;
        if (order.Kind is not (UnitActionKind.Attack or UnitActionKind.AttackContact or UnitActionKind.Capture or
            UnitActionKind.Ability or UnitActionKind.Repair or UnitActionKind.Enter)) return false;
        if (!orders.Actors.Locate(owner, order.Target, order.ContactId, out var known, out var visible)) return false;
        // An explicit shot at a mobile track stays a coordinate order even if
        // the firing drone gains sight during its pass.
        if (visible != default && (order.Kind != UnitActionKind.AttackContact || known.MemoryId != 0))
        {
            order = order with { Kind = order.Kind == UnitActionKind.AttackContact ? UnitActionKind.Attack : order.Kind,
                Target = visible, ContactId = 0, Position = default };
            return true;
        }
        var kind = order.Kind;
        if (kind is UnitActionKind.Attack or UnitActionKind.AttackContact)
        {
            if (known.Team is uint team && orders.Actors.AreAllied(owner, team)) return false;
            if (orders.Weapons.HasContactWeapon(index, known)) kind = UnitActionKind.AttackContact;
            else if (kind != UnitActionKind.Attack || known.UnitType is not int type || !orders.Actors.TypeOf(actor).Movable ||
                orders.Weapons.OrderWeapon(index)?.MatchesContactType(orders.Actors.TypeAt(type), known.Orbital) != true) return false;
        }
        else
        {
            if (known.UnitType is not int type) return false;
            var target = orders.Actors.TypeAt(type);
            var source = orders.Actors.TypeOf(actor);
            if (kind == UnitActionKind.Repair && orders.Weapons.OrderWeapon(index, repair: true) is null) return false;
            if (kind == UnitActionKind.Capture && (orders.Capture is null || target.Capturable is null ||
                known.Team is uint team && orders.Actors.AreAllied(owner, team) ||
                !source.Abilities.Any(a => a.Kind == AbilityKind.Capture))) return false;
            if (kind == UnitActionKind.Enter && (orders.Transport is null || !known.AcceptsPassenger(source, target))) return false;
            if (kind == UnitActionKind.Ability && ((uint)order.Ability >= source.Abilities.Count ||
                !known.AcceptsAbility(source, source.Abilities[order.Ability], target, owner,
                    known.Team is uint player && orders.Actors.AreAllied(owner, player)))) return false;
        }
        order = order with { Kind = kind, Target = default, ContactId = known.OrderId, Position = known.Position };
        return true;
    }

    internal void Refresh(int index, ref OrderState state)
    {
        var original = state.ActiveOrder;
        var observed = original;
        if (!Resolve(index, ref observed))
        {
            orders.Targets.EndContactOrder(index);
            state.CombatTarget = default;
            return;
        }
        if (observed.ContactId == original.ContactId && observed.Target == original.Target && original.Kind == observed.Kind)
        {
            state.ActiveOrder = observed;
            return;
        }
        var suspended = state.SuspendedOrder;
        if (!orders.StartOrder(index, observed)) orders.Targets.EndContactOrder(index);
        state.SuspendedOrder = suspended;
    }

    internal void AcquireOnRoute(in OrderExecution actor)
    {
        ref var state = ref actor.State;
        int index = actor.Index;
        if (!state.HasOrder || state.ActiveOrder.Kind is not (UnitActionKind.AttackMove or UnitActionKind.Patrol) ||
            actor.CombatTarget != default || !orders.Actors.HasRadarTracks || actor.Policy.Fire != AutomaticFire.Engage ||
            actor.Policy.Targeting is not null || state.OrderStarted != actor.Tick && (actor.Tick + actor.Id.Value) % 4 != 0 ||
            !orders.Weapons.AcquireContact(index, orders.Stances.CombatRange(index), out var mark)) return;
        var route = state.ActiveOrder;
        if (orders.StartOrder(index, new(UnitActionKind.AttackContact, mark.Position) { ContactId = mark.OrderId }))
            state.SuspendedOrder = route;
    }

    internal void FollowLostRouteTarget(int index, ref OrderState state)
    {
        var route = state.ActiveOrder;
        var attack = new UnitOrder(UnitActionKind.Attack, default, state.CombatTarget);
        if (!Resolve(index, ref attack) || attack.Kind != UnitActionKind.AttackContact) return;
        if (orders.StartOrder(index, attack)) state.SuspendedOrder = route;
    }

    internal void Approach(int index, WorldPosition point)
    {
        var actor = orders.Actors[index];
        ref var state = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        if (orders.Actors.TypeOf(actor).Movable && (!motion.Moving || motion.Target != point) &&
            (state.OrderStarted == orders.Actors.Tick || (orders.Actors.Tick + actor.Get<EntityIdentity>().Id.Value) % 4 == 0))
            orders.Movement.SetTarget(index, point);
        state.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
    }
}
