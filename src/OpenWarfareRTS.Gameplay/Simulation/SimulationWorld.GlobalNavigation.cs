using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int GlobalRoutesPerTick = 8;
    private bool UsesGlobalMoveRoutes => _mechanics.UseGlobalRoutes && _navigation is not null && _mechanics.GridPathfinder is null;
    internal int GlobalMovesPrepared { get; private set; }
    internal int GlobalMovesFallenBack { get; private set; }
    private readonly List<EntityId> _pendingGlobalMoves = [];
    private GlobalNavigationCache? _globalNavigation;

    /// <summary>Stable global graph cache. The loader can call PrewarmGlobalNavigation after map creation.</summary>
    public GlobalNavigationCache GlobalNavigation => _globalNavigation ??= new();

    /// <summary>Builds current profile/class graphs once; LRU handles later revisions and potential states.</summary>
    public int PrewarmGlobalNavigation()
    {
        ThrowIfDisposed();
        return _navigation is null ? 0 : GlobalNavigation.Prewarm(_navigation);
    }

    /// <summary>Issues one Move per actor, with a route prepared when that Move becomes active.</summary>
    public bool IssueGlobalRoute(EntityId[] members, WorldPosition destination, bool queued = false)
    {
        ThrowIfDisposed();
        if (_navigation is null || members.Length == 0) return false;
        var group = new GlobalNavigationCache.GroupMember[members.Length];
        for (int i = 0; i < members.Length; i++)
        {
            if (!_indices.TryGetValue(members[i], out int index)) return false;
            var actor = _entityHandles[index];
            var type = TypeOf(actor);
            group[i] = new(GroupMember(index), actor.Get<OwnershipState>().Owner, type.Flight is null ? type.Locomotor : null);
        }
        var plan = GlobalNavigationCache.AssignDestinations(GroundGrid(destination), destination, group);
        if (plan is null) return false;
        long cohort = checked(++_orderGroupSequence);
        foreach (var (index, goal) in plan)
        {
            bool ground = !IsAircraft(_entityHandles[index]);
            _orders.IssueOrder(index, new(UnitActionKind.Move, goal, Cohort: cohort) { GlobalRoute = ground }, queued);
        }
        return true;
    }

    private bool WaitForGlobalRoute(Entity actor, WorldPosition goal)
    {
        var target = GroundPosition(goal, actor.Get<SpatialState>().Position.Elevation);
        GroundMovement.SetTarget(actor, target, _navigation);
        ref var motion = ref actor.Get<MotionState>();
        bool needsRoute = motion.Moving;
        motion.Moving = false;
        return needsRoute;
    }

    private void QueueGlobalPreparation(int index)
    {
        var actor = _entityHandles[index];
        var identity = actor.Get<EntityIdentity>();
        ref var orders = ref actor.Get<OrderState>();
        ref var motion = ref actor.Get<MotionState>();
        bool hasTrip = _journeys.TryGetValue(identity.Id.Value, out var trip);
        if (!hasTrip && !motion.Moving && orders.OrderPhase != OrderPhase.Waiting) return;
        bool tripCurrent = !hasTrip || trip.Topology == _transitTopology && trip.Terrain == _navigation!.Grid.Revision;
        if (tripCurrent && (hasTrip && trip.Entry == default || GroundMovement.HasGlobalRoute(actor, RoutePlanner(actor))))
        {
            if (motion.Moving && orders.OrderPhase == OrderPhase.Waiting) orders.OrderPhase = OrderPhase.Moving;
            return;
        }
        motion.Moving = false;
        orders.OrderPhase = OrderPhase.Waiting;
        if (hasTrip && !tripCurrent) _journeys.Remove(identity.Id.Value);
        _pendingGlobalMoves.Add(identity.Id);
    }

    private void PrepareGlobalMoves()
    {
        int count = _pendingGlobalMoves.Count;
        if (count == 0) return;
        int start = (int)(((Tick - 1) % count) * GlobalRoutesPerTick % count);
        for (int i = 0; i < Math.Min(GlobalRoutesPerTick, count); i++)
            if (_indices.TryGetValue(_pendingGlobalMoves[(start + i) % count], out int index))
                PrepareGlobalMove(index);
    }

    private void PrepareGlobalMove(int index)
    {
        StepCancellation.ThrowIfCancellationRequested();
        var actor = _entityHandles[index];
        var identity = actor.Get<EntityIdentity>();
        ref var orders = ref actor.Get<OrderState>();
        if (!IsOnMap(actor) || !orders.HasOrder || !orders.ActiveOrder.GlobalRoute) return;
        var requested = orders.ActiveOrder.Position;
        var from = actor.Get<SpatialState>().Position;
        var goal = requested;
        bool hasTrip = _journeys.TryGetValue(identity.Id.Value, out var trip);
        bool canStop = StopAllowed(identity.Type, requested);
        if (hasTrip) goal = trip.Approach;
        else if (canStop && _transitEndpoints.Count >= 2)
        {
            uint owner = actor.Get<OwnershipState>().Owner;
            trip = FindTransitRoute(identity.Type, owner, from, requested, includeClosed: false, out bool reachable);
            if (trip.Entry != default) goal = trip.Approach;
            else if (!reachable && _closedTransit.Count != 0 &&
                FindTransitRoute(identity.Type, owner, from, requested, includeClosed: true, out _).Entry != default)
            {
                _journeys[identity.Id.Value] = new(default, default, default, 0, 0, _transitTopology, _navigation!.Grid.Revision);
                return;
            }
        }

        var map = SelectRoutePlanner(identity.Type, from, goal);
        var target = GroundPosition(goal, from.Elevation, map.Grid);
        var route = canStop && (!IsUnderpassCell(goal) || OnLowerSurface(goal) == (map == _underpassNavigation))
            ? GlobalNavigation.PlanWalking(map, _types[identity.Type].Locomotor, from, target, StepCancellation) : null;
        if (route is null)
        {
            if (UsesGlobalMoveRoutes)
            {
                GlobalMovesFallenBack++;
                orders.ActiveOrder = orders.ActiveOrder with { GlobalRoute = false };
                ResumeTransitMove(index);
                if (!_journeys.ContainsKey(identity.Id.Value) && orders.OrderPhase != OrderPhase.Waiting)
                    GroundMovement.AssignCohort(actor, orders.ActiveOrder.Group, orders.ActiveOrder.Cohort);
                return;
            }
            Halt(index);
            orders.HasOrder = false;
            orders.OrderPhase = OrderPhase.Idle;
            EmitEvent(new(Tick, WorldEventKind.NoRoute, identity.Id, requested, identity.Type));
            return;
        }
        if (map == _underpassNavigation) _lowerRoutes.Add(identity.Id);
        else _lowerRoutes.Remove(identity.Id);
        GroundMovement.FollowGlobalRoute(actor, map, route);
        GlobalMovesPrepared++;
        if (trip.Entry != default) _journeys[identity.Id.Value] = trip;
        orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Moving : OrderPhase.Idle;
    }

    private bool HasGlobalMoveState()
    {
        for (int index = 0; index < Count; index++)
        {
            ref var orders = ref _entityHandles[index].Get<OrderState>();
            if (orders.ActiveOrder.GlobalRoute || orders.SuspendedOrder is { GlobalRoute: true } ||
                orders.PendingOrders?.Any(order => order.GlobalRoute) == true) return true;
        }
        return false;
    }
}
