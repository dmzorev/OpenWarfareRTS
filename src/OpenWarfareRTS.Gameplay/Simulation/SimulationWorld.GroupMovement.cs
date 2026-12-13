using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly Dictionary<(uint Owner, long Cohort), (int MinX, int MinY, int MaxX, int MaxY)> _groupApproaches = [];
    private long _groupApproachTick = -1;

    public bool GroupTranslating => _groundMovement.GroupTranslating;
    public int GroupRouteBuilds => _navigation?.GroupBuilds ?? 0;
    public int GroupRouteVisitedCells => _navigation?.GroupVisitedCells ?? 0;
    public double GroupRouteBuildMilliseconds => _groundMovement.GroupRouteBuildMilliseconds;
    public int GroupSlotCount => _groundMovement.GroupSlotCount;

    private void SetGroupTarget(WorldPosition position, int[] members, UnitActionKind action = UnitActionKind.Move, bool queued = false,
        NavigationMap? planner = null)
    {
        bool Eligible(int i) => _types[_entityHandles[i].Get<EntityIdentity>().Type].Movable && !UpgradeImmobilizes(_entityHandles[i]) && !IsTransformationLocked(_entityHandles[i]) && (action != UnitActionKind.AttackMove || OrderWeapon(i, designate: true) is not null);
        foreach (int i in members) if (!Eligible(i)) EmitEvent(new(Tick, WorldEventKind.InvalidOrder, _entityHandles[i].Get<EntityIdentity>().Id));
        members = members.Where(Eligible).ToArray();
        if (members.Length == 0) return;
        if (planner is null && _transitEndpoints.Count >= 2 && SetTransitGroupTarget(position, members, action, queued)) return;
        if (_underpassNavigation is not null && planner is null)
        {
            foreach (var part in members.GroupBy(i =>
            {
                var member = GroupMember(i, queued);
                return SelectRoutePlanner(member.UnitType, member.Position, position);
            }))
            {
                if (IsUnderpassCell(position) && OnLowerSurface(position) != (part.Key == _underpassNavigation))
                {
                    foreach (int index in part)
                        EmitEvent(new(Tick, WorldEventKind.NoRoute, _entityHandles[index].Get<EntityIdentity>().Id, position));
                    continue;
                }
                SetGroupTarget(position, part.ToArray(), action, queued, part.Key);
            }
            return;
        }
        planner ??= _navigation!;
        bool deferred = queued && members.Any(i => _entityHandles[i].Get<OrderState>() is
            { HasOrder: true } or { PendingOrders.Count: > 0 });
        var actors = members.Select(index => GroupMember(index, deferred)).ToArray();
        foreach (var plan in _groundMovement.PlanGroup(planner, position, actors, deferred,
            _underpassNavigation is not null, Width, Depth, StepCancellation))
        {
            if (plan is null)
            {
                EmitEvent(new(Tick, WorldEventKind.NoRoute, default, position));
                continue;
            }
            if (plan.Anchor != position) EmitEvent(new(Tick, WorldEventKind.DestinationAdjusted, default, plan.Anchor));
            long cohort = checked(++_orderGroupSequence);
            _groundMovement.AssignGroup(planner, plan, (index, destination) =>
            {
                var goal = _underpassNavigation is not null ? GroundPosition(destination, position.Elevation, planner.Grid) : destination;
                _orders.IssueOrder(index, new(action, goal, Group: true, Cohort: cohort)
                {
                    GlobalRoute = action == UnitActionKind.Move && UsesGlobalMoveRoutes,
                    GroupAnchor = action is UnitActionKind.Move or UnitActionKind.AttackMove ? plan.Anchor : null
                }, queued);
            });
        }
    }

    // True means a unit that has reached its slot must keep the current order while the approach drains.
    private bool AdvanceQueuedGroupMove(int index, Entity actor, ref OrderState orders)
    {
        if (_navigation is null || _underpassNavigation is not null || _transitEndpoints.Count >= 2 || _bridgeDecks.Count != 0 ||
            !orders.HasOrder || orders.ActiveOrder is not
                { Kind: UnitActionKind.Move, Group: true, GlobalRoute: false, GroupAnchor: { } currentAnchor } ||
            orders.PendingOrders is not { Count: > 0 } upcoming || upcoming.Peek() is not
                { Kind: UnitActionKind.Move, Group: true, GlobalRoute: false, GroupAnchor: { } nextAnchor } next)
            return false;

        var motion = actor.Get<MotionState>();
        var position = actor.Get<SpatialState>().Position;
        long radius = Math.Min(_navigation.Grid.CellSize / 2, WorldPosition.UnitsPerCell / 2);
        if (motion.Moving && (orders.OrderPhase != OrderPhase.Moving ||
            DistanceSquared(position, motion.Target) > radius * radius)) return false;

        if (GroupApproachInDirection(actor.Get<OwnershipState>().Owner, orders.ActiveOrder.Cohort, currentAnchor, nextAnchor))
        {
            if (!motion.Moving) orders.OrderPhase = OrderPhase.Waiting;
            return !motion.Moving;
        }

        if (motion.Moving && _groundMovement.TryPrepareGroupContinuation(actor, _navigation,
            GroundPosition(next.Position, position.Elevation), nextAnchor, StepCancellation) is { } route &&
            _orders.StartOrder(index, next, groupContinuation: route))
            upcoming.Dequeue();
        return false;
    }

    private bool GroupApproachInDirection(uint owner, long cohort, WorldPosition current, WorldPosition next)
    {
        if (_groupApproachTick != Tick)
        {
            _groupApproachTick = Tick;
            _groupApproaches.Clear();
            const int near = 2 * WorldPosition.UnitsPerCell;
            const int noProgressLimit = 64;
            for (int i = 0; i < Count; i++)
            {
                var member = _entityHandles[i];
                var order = member.Get<OrderState>();
                if (!order.HasOrder || order.ActiveOrder is not
                    { Kind: UnitActionKind.Move, Group: true, GlobalRoute: false, GroupAnchor: not null } active ||
                    !IsOnMap(member) || !member.Get<MotionState>().Moving || GroundMovement.IsStranded(member) ||
                    Tick - Math.Max(order.OrderStarted, GroundMovement.LastProgressTick(member)) >= noProgressLimit) continue;
                var position = member.Get<SpatialState>().Position;
                var target = member.Get<MotionState>().Target;
                if (DistanceSquared(position, target) <= near * near) continue;

                var key = (member.Get<OwnershipState>().Owner, active.Cohort);
                var bounds = _groupApproaches.GetValueOrDefault(key);
                int x = position.X - target.X, y = position.Y - target.Y;
                _groupApproaches[key] = (Math.Min(bounds.MinX, x), Math.Min(bounds.MinY, y),
                    Math.Max(bounds.MaxX, x), Math.Max(bounds.MaxY, y));
            }
        }

        if (!_groupApproaches.TryGetValue((owner, cohort), out var approaching)) return false;
        int dx = next.X - current.X, dy = next.Y - current.Y;
        return (long)dx * (dx < 0 ? approaching.MinX : approaching.MaxX) +
            (long)dy * (dy < 0 ? approaching.MinY : approaching.MaxY) > 0;
    }

    private NavigationGroupMember GroupMember(int index) => GroupMember(index, queued: false);

    private NavigationGroupMember GroupMember(int index, bool queued)
    {
        var actor = _entityHandles[index];
        var identity = actor.Get<EntityIdentity>();
        var position = actor.Get<SpatialState>().Position;
        if (queued)
        {
            ref var orders = ref actor.Get<OrderState>();
            if (orders.PendingOrders is { Count: > 0 } pending &&
                pending.Last() is { Kind: UnitActionKind.Move or UnitActionKind.AttackMove } tail)
                position = tail.Position;
            else if (orders.HasOrder && orders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.AttackMove)
                position = orders.ActiveOrder.Kind == UnitActionKind.AttackMove || orders.ActiveOrder.GlobalRoute ||
                    _journeys.ContainsKey(identity.Id.Value)
                    ? orders.ActiveOrder.Position : actor.Get<MotionState>().Target;
        }
        return new(identity.Id, position, index, identity.Type);
    }
}
