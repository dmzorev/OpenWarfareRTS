using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int ReturnFireMemorySeconds = 10;
    private const int FollowGap = 512;
    private readonly List<EntityId> _expiredAttackers = [];

    private void ApplyStance(WorldCommand command)
    {
        foreach (int index in Recipients(command))
        {
            var actor = _entityHandles[index];
            var type = TypeOf(actor);
            if (!type.Movable && type.Weapons.Count == 0 || !EscortOrderAllowed(index, new(UnitActionKind.HoldPosition, default))) continue;
            ref var orders = ref actor.Get<OrderState>();
            var stance = (UnitStance)command.Amount;
            if (orders.Stance == stance) continue;
            bool wasPursuing = CanPursue(orders.Stance);
            orders.Stance = stance;
            if (_escortSorties.TryGetValue(actor.Get<EntityIdentity>().Id, out var sortie) && sortie.Phase != SortiePhase.Ready)
                continue;
            if (orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Patrol)
            {
                if (orders.CombatTarget != default && (stance == UnitStance.HoldFire || wasPursuing && !CanPursue(stance)))
                    ResumePatrolAfterCombat(index);
                else orders.DefenseOrigin = stance == UnitStance.Defensive && orders.CombatTarget != default
                    ? actor.Get<SpatialState>().Position : null;
                ClearAutomaticAim(index);
                continue;
            }
            if (orders.HasOrder && orders.ActiveOrder.Kind is not (UnitActionKind.AttackMove or UnitActionKind.Defend))
                continue;
            if (orders.DefenseOrigin is { } anchor && !orders.HasOrder && stance != UnitStance.Aggressive)
                SetTarget(index, anchor);
            else if (!orders.HasOrder && (orders.CombatTarget != default || orders.DefenseOrigin.HasValue))
                Halt(index);
            orders.DefenseOrigin = null;
            if (!orders.HasOrder) orders.CombatTarget = default;
            else if (wasPursuing && !CanPursue(stance) && orders.CombatTarget != default)
            {
                if (orders.ActiveOrder.Kind == UnitActionKind.Defend)
                    UpdateAnchorOrder(index, weapon: null);
                else
                {
                    orders.CombatTarget = default;
                    ResumeAttackMove(index);
                }
            }
            ClearAutomaticAim(index);
        }
    }

    private int CombatRange(int index)
    {
        var actor = _entityHandles[index];
        var type = TypeOf(actor);
        int enabled = ActiveMounts(actor), range = 0;
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var weapon = type.Weapons[i].Weapon;
            if ((enabled & (1 << i)) != 0 && weapon.Effect == WeaponEffect.Damage && CanAutoFireMount(actor, i))
                range = Math.Max(range, weapon.Range);
        }
        return range;
    }

    private bool CanAutoFireMount(Entity actor, int index) =>
        MountAbility(actor.Get<EntityIdentity>().Type, index) < 0 || actor.Get<CombatState>().Weapons[index].AutoCast;

    private void RememberAttack(Entity victim, EntityId attacker)
    {
        if (attacker == default || !TryGetEntity(attacker, out _)) return;
        ref var memory = ref victim.Get<OrderState>().Attackers;
        (memory ??= new())[attacker] = new(Tick, Tick);
    }

    private void AgeAttackers(int index, ref Dictionary<EntityId, AttackerMemory>? memory)
    {
        if (memory is null) return;
        var actor = _entityHandles[index];
        uint owner = actor.Get<OwnershipState>().Owner;
        int range = CombatRange(index);
        _expiredAttackers.Clear();
        foreach (var (attacker, entry) in memory)
        {
            if (!TryGetEntity(attacker, out var enemy) || AreAllied(owner, enemy.Get<OwnershipState>().Owner) ||
                enemy.Get<OwnershipState>().Owner == 0)
                _expiredAttackers.Add(attacker);
            else if (range > 0 && IsOnMap(enemy) && IsVisible(owner, attacker) &&
                ActorDistanceSquared(actor, enemy) <= (long)range * range)
                memory[attacker] = entry with { LastContact = Tick };
            else if (Tick - entry.LastContact >= (long)ReturnFireMemorySeconds * TickRate)
                _expiredAttackers.Add(attacker);
        }
        foreach (var attacker in _expiredAttackers) memory.Remove(attacker);
        if (memory.Count == 0) memory = null;
    }

    private static bool CanPursue(UnitStance stance) => stance is UnitStance.Aggressive or UnitStance.Defensive;

    private bool AllowsAutomaticTarget(int index, int candidate, WeaponDefinition weapon)
    {
        ref var orders = ref _entityHandles[index].Get<OrderState>();
        if (weapon.Effect != WeaponEffect.Damage) return orders.Stance != UnitStance.HoldFire;
        var enemy = _entityHandles[candidate];
        var id = enemy.Get<EntityIdentity>().Id;
        if (orders.Stance == UnitStance.HoldFire) return false;
        if (weapon.BowLaunch)
        {
            var departure = CaptureDeparture(index, default);
            var aim = AimPoint(index, candidate);
            if (!WithinBowArc(departure.BodyFacing, new(aim.X - departure.Origin.X, aim.Y - departure.Origin.Y)))
                return false;
        }
        if (orders.Stance == UnitStance.ReturnFire)
            return orders.Attackers?.ContainsKey(id) == true || orders.ProtectedAttackers?.ContainsKey(id) == true;
        if (orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.AttackMove &&
            orders.Stance is UnitStance.Defensive or UnitStance.MaintainFormation)
            return TypeOf(enemy).Footprint is null || TypeOf(enemy).Weapons.Any(m => m.Weapon.Effect == WeaponEffect.Damage);
        return true;
    }

    private bool CanTrackAnchor(int index, EntityId target, out int anchor)
    {
        anchor = -1;
        if (!_indices.TryGetValue(target, out int candidate) || index == candidate || !IsOnMap(_entityHandles[candidate])) return false;
        uint owner = _entityHandles[index].Get<OwnershipState>().Owner;
        if (!IsVisible(owner, target)) return false;
        anchor = candidate;
        return true;
    }

    private bool StartsAnchorCycle(int index, int anchor)
    {
        for (int depth = 0; depth < Count; depth++)
        {
            if (anchor == index) return true;
            ref var orders = ref _entityHandles[anchor].Get<OrderState>();
            if (!orders.HasOrder || orders.ActiveOrder.Kind is not (UnitActionKind.Defend or UnitActionKind.Follow) ||
                !_indices.TryGetValue(orders.ActiveOrder.Target, out anchor)) return false;
        }
        return true;
    }

    private void UpdateAnchorOrder(int index, WeaponDefinition? weapon)
    {
        var actor = _entityHandles[index];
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
            ClearAutomaticAim(index);
            Halt(index);
            return;
        }

        var center = anchor >= 0 ? _entityHandles[anchor].Get<SpatialState>().Position : order.Position;
        var previousAnchor = orders.LastAnchor;
        orders.LastAnchor = center;
        bool movable = TypeOf(actor).Movable;
        long gap = orders.OrderPhase == OrderPhase.Holding ? FollowGap + 256 : FollowGap;
        bool near = anchor >= 0 ? ActorDistanceSquared(actor, _entityHandles[anchor]) <= gap * gap
            : !movable || !motion.Moving && DistanceSquared(position, center) <= 64 * 64;
        bool pursue = defend && movable && CanPursue(orders.Stance);
        bool refresh = (Tick + actor.Get<EntityIdentity>().Id.Value) % 4 == 0;
        bool protectsAlly = defend && anchor >= 0 && AreAllied(actor.Get<OwnershipState>().Owner,
            _entityHandles[anchor].Get<OwnershipState>().Owner);
        if (!protectsAlly) orders.ProtectedAttackers = null;
        else if (_entityHandles[anchor].Get<OrderState>().Attackers is { } recent)
            foreach (var (id, entry) in recent)
            {
                if (Tick - entry.LastHit >= (long)ReturnFireMemorySeconds * TickRate) continue;
                orders.ProtectedAttackers ??= new();
                if (!orders.ProtectedAttackers.TryGetValue(id, out var previous) || previous.LastHit < entry.LastHit)
                    orders.ProtectedAttackers[id] = new(entry.LastHit, entry.LastHit);
            }
        int target = -1;
        bool finishedCombat = orders.CombatTarget != default;
        if (finishedCombat) weapon = OrderWeapon(index, target: orders.CombatTarget);
        if (defend && weapon is not null && orders.Stance != UnitStance.HoldFire)
        {
            int range = RouteGuardRadius(index, weapon);
            if (!ValidTarget(index, orders.CombatTarget, weapon, out target) || !AllowsAutomaticTarget(index, target, weapon) ||
                !WithinAnchor(target, center, pursue ? 2L * range : range) ||
                !pursue && !InWeaponRange(index, target, weapon.Range, weapon))
                target = -1;
            if (target < 0 && (!finishedCombat || orders.PendingOrders is not { Count: > 0 }) &&
                (orders.OrderStarted == Tick || refresh))
            {
                WeaponDefinition selected = weapon;
                target = AcquireRouteTarget(index, center, range, pursue, ref selected);
                weapon = selected;
            }
        }

        if (target >= 0)
        {
            var targetId = _entityHandles[target].Get<EntityIdentity>().Id;
            bool sameTarget = orders.CombatTarget == targetId;
            orders.CombatTarget = targetId;
            EngageAutomatic(index, target, weapon!, pursue, keepMoving: !pursue, sameTarget: sameTarget);
            return;
        }

        if (finishedCombat)
        {
            orders.CombatTarget = default;
            ClearAutomaticAim(index);
        }
        if ((finishedCombat || near) && orders.PendingOrders is { Count: > 0 })
        {
            while (orders.PendingOrders.Count > 0)
                if (StartOrder(index, orders.PendingOrders.Dequeue())) return;
        }
        if (protectsAlly)
        {
            var ward = _entityHandles[anchor];
            var task = ward.Get<OrderState>();
            if (orders.AutoBuild && task.HasOrder && task.ActiveOrder.Kind switch
                {
                    UnitActionKind.Build => _construction?.CanBuild(actor, task.ActiveOrder.Target) == true,
                    UnitActionKind.UpgradeSupport => CanSupportUpgradeProject(actor, task.ActiveOrder.Target),
                    _ => false
                } && StartOrder(index, new(task.ActiveOrder.Kind, default, task.ActiveOrder.Target)))
            {
                orders.SuspendedOrder = order;
                return;
            }
            if (AutomaticRepairWeapon(index, order.Target) is { } repair)
            {
                if (TypeOf(actor).DroneEscort is { Role: DroneEscortRole.Engineering } engineer)
                {
                    if (TryDroneWorkPosition(actor, center, engineer.Radius, out _) &&
                        SuspendForDroneRepair(index, order.Target, order)) return;
                }
                else if (InWeaponRange(index, anchor, repair.Range, repair))
                {
                    if (StopAllowed(actor.Get<EntityIdentity>().Type, position)) Halt(index);
                    orders.OrderPhase = OrderPhase.Engaging;
                    return;
                }
                near = false;
            }
        }
        if (near && !finishedCombat)
        {
            if (motion.Moving) Halt(index);
            orders.OrderPhase = OrderPhase.Holding;
            if (!defend && anchor >= 0 && !TypeOf(_entityHandles[anchor]).Movable)
            {
                orders.HasOrder = false;
                orders.LastAnchor = null;
                orders.OrderPhase = OrderPhase.Idle;
            }
        }
        else if (movable && (finishedCombat || !previousAnchor.HasValue || refresh && (!motion.Moving || anchor >= 0)))
        {
            var goal = anchor >= 0 ? TargetContact(anchor, position) : center;
            bool accepted = true;
            if (!motion.Moving || DistanceSquared(motion.Target, goal) > 256 * 256)
                accepted = SetTarget(index, goal);
            orders.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Holding;
            if (!accepted && !motion.Moving && orders.PendingOrders is { Count: > 0 })
            {
                while (orders.PendingOrders.Count > 0)
                    if (StartOrder(index, orders.PendingOrders.Dequeue())) return;
            }
        }
    }

    private int AcquireRouteTarget(int index, WorldPosition? center, int range, bool pursue, ref WeaponDefinition weapon)
    {
        var actor = _entityHandles[index];
        var type = TypeOf(actor);
        int enabled = ActiveMounts(actor);
        int best = Acquire(weapon);
        long distance = best < 0 ? long.MaxValue : ActorDistanceSquared(actor, _entityHandles[best]);
        var firstWeapon = weapon;
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var other = type.Weapons[i].Weapon;
            if (other == firstWeapon || (enabled & (1 << i)) == 0 || other.Effect != WeaponEffect.Damage || !CanAutoFireMount(actor, i))
                continue;
            int candidate = Acquire(other);
            if (candidate < 0) continue;
            long next = ActorDistanceSquared(actor, _entityHandles[candidate]);
            if (best >= 0 && (next > distance || next == distance &&
                _entityHandles[candidate].Get<EntityIdentity>().Id.Value >= _entityHandles[best].Get<EntityIdentity>().Id.Value))
                continue;
            best = candidate;
            distance = next;
            weapon = other;
        }
        return best;

        int Acquire(WeaponDefinition mount) => AcquireWeaponTarget(index, mount,
            !pursue && !center.HasValue ? Math.Min(range, mount.Range) : range, guard: pursue, guardCenter: center, automatic: true);
    }

    private WeaponDefinition? AutomaticRepairWeapon(int index, EntityId target = default)
    {
        var actor = _entityHandles[index];
        var type = TypeOf(actor);
        int enabled = ActiveMounts(actor);
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var weapon = type.Weapons[i].Weapon;
            if (weapon.Effect == WeaponEffect.Repair && (enabled & (1 << i)) != 0 &&
                actor.Get<CombatState>().Weapons[i].AutoCast &&
                (target == default || ValidTarget(index, target, weapon, out _))) return weapon;
        }
        return null;
    }

    private bool WithinAnchor(int target, WorldPosition anchor, long radius)
    {
        var position = _entityHandles[target].Get<SpatialState>().Position;
        return radius != 0 && DistanceSquared(anchor, position) <= radius * radius;
    }

    private void EngageAutomatic(int index, int target, WeaponDefinition weapon, bool pursue, bool keepMoving, bool sameTarget = true)
    {
        var actor = _entityHandles[index];
        var id = actor.Get<EntityIdentity>();
        ref var orders = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        ref var visual = ref actor.Get<PresentationState>();
        visual.HasAim = true;
        visual.AimEntity = orders.CombatTarget;
        if (InWeaponRange(index, target, weapon.Range, weapon))
        {
            if (keepMoving && motion.Moving && CanFireOnRoute(index, orders.CombatTarget))
            {
                orders.OrderPhase = OrderPhase.Moving;
                return;
            }
            if (IsAircraft(actor) || TypeOf(actor).Footprint is not null || StopAllowed(id.Type, actor.Get<SpatialState>().Position))
            {
                Halt(index);
                orders.OrderPhase = OrderPhase.Engaging;
                return;
            }
        }
        bool newDefense = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Defend && orders.OrderStarted == Tick;
        if (pursue && TypeOf(actor).Movable && (!motion.Moving || newDefense || (Tick + id.Id.Value) % 4 == 0))
        {
            var goal = AimPoint(index, target);
            if (!motion.Moving || motion.Target != goal)
                SetTarget(index, goal, preservePursuitRoute: sameTarget && orders.OrderPhase == OrderPhase.Approaching);
            orders.OrderPhase = motion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
        }
    }

    private bool CanFireOnRoute(int index, EntityId target)
    {
        var actor = _entityHandles[index];
        var type = TypeOf(actor);
        int enabled = ActiveMounts(actor);
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var mount = type.Weapons[i];
            if ((enabled & (1 << i)) == 0 || !mount.FireWhileMoving || mount.Weapon.Effect != WeaponEffect.Damage ||
                !CanAutoFireMount(actor, i))
                continue;
            if (ValidTarget(index, target, mount.Weapon, out int enemy) && InWeaponRange(index, enemy, mount.Weapon.Range, mount.Weapon))
                return true;
        }
        return false;
    }

    private void ClearAutomaticAim(int index)
    {
        ref var visual = ref _entityHandles[index].Get<PresentationState>();
        visual.HasAim = false;
        visual.AimEntity = default;
        CancelWindups(index);
    }

    private int RouteGuardRadius(int index, WeaponDefinition weapon)
    {
        var actor = _entityHandles[index];
        int? radius = TypeOf(actor).GuardRadius;
        if (radius == 0 && _escortSorties.ContainsKey(actor.Get<EntityIdentity>().Id))
            return weapon.Range;
        return radius ?? Math.Max(weapon.Range, CombatRange(index));
    }

    private void ResumeAttackMove(int index)
    {
        var actor = _entityHandles[index];
        ref var orders = ref actor.Get<OrderState>();
        orders.DefenseOrigin = null;
        if (_journeys.ContainsKey(actor.Get<EntityIdentity>().Id.Value)) ResumeTransitMove(index);
        else
        {
            SetTarget(index, orders.ActiveOrder.Position);
            GroundMovement.AssignCohort(actor, orders.ActiveOrder.Group, orders.ActiveOrder.Cohort);
            orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Moving : OrderPhase.Idle;
        }
    }
}
