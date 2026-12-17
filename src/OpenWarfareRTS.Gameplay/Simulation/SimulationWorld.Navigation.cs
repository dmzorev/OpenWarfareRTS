using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    public int NavigationWaitingCount => _groundMovement.NavigationWaitingCount;
    public int NavigationLocalSearches => _groundMovement.NavigationLocalSearches;
    public int NavigationYields => _groundMovement.NavigationYields;
    public int NavigationGoalExchanges => _groundMovement.NavigationGoalExchanges;
    public int NavigationQueueWaitingCount => _groundMovement.NavigationQueueWaitingCount;
    internal GroundMovement NavigationMovementDiagnostics => _groundMovement;
    internal bool MeasureNavigationTick { get; set; }
    internal long NavigationDestinationTicks { get; private set; }
    internal int NavigationDestinationQueries { get; private set; }
    internal long NavigationPhaseTicks { get; private set; }
    internal long NavigationCombatTicks { get; private set; }

    private void UpdateNavigation(CancellationToken token)
    {
        EnsureMovementOrder();
        _groundMovement.Step(_navigation!, _underpassNavigation, _motion!, _entityHandles,
            _movementOrder.AsSpan(0, Count), _indices, Tick, SpeedPerTick, token);
    }

    WorldPosition IGroundMovementRules.AdvanceSpatial(WorldPosition from, WorldPosition target, int speed) =>
        CurrentOrbits?.Step(from,target,speed) ?? Geometry.MovementMath.SpatialStep(from,target,speed);
    int IGroundMovementRules.SpatialSpeedFactor(WorldPosition position) => CurrentOrbits?.SpeedFactor(position) ?? 1024;
    bool IGroundMovementRules.HasReservations => _construction?.HasReservations == true;
    bool IGroundMovementRules.IsOnMap(Entity actor) => IsOnMap(actor);
    bool IGroundMovementRules.UsesLowerRoute(Entity actor) => RoutePlanner(actor) == _underpassNavigation;
    bool IGroundMovementRules.CanYield(Entity requester, Entity blocker) =>
        _types[blocker.Get<EntityIdentity>().Type].Movable && !UpgradeImmobilizes(blocker) && !IsTransformationLocked(blocker) &&
        blocker.Get<OrderState>() is not { HasOrder: true, ActiveOrder.Kind: UnitActionKind.HoldPosition } &&
        requester.Get<OwnershipState>().Owner == blocker.Get<OwnershipState>().Owner;
    bool IGroundMovementRules.SameOwner(Entity first, Entity second) =>
        first.Get<OwnershipState>().Owner == second.Get<OwnershipState>().Owner;
    bool IGroundMovementRules.SiteStopClear(WorldPosition point, BodyShape body) =>
        _construction?.SiteStopClear(point, body) != false;
    FacingDirection IGroundMovementRules.DriveFacing(Entity actor, FacingDirection? next)
    {
        ref var facing = ref actor.Get<PresentationState>().BodyFacing;
        if (next.HasValue) facing = next.Value;
        return facing;
    }

    private static void FaceDriveExit(Entity actor, WorldPosition entrance, WorldPosition exit)
    {
        int x = exit.X - entrance.X, y = exit.Y - entrance.Y;
        if (x != 0 || y != 0)
        {
            ref var presentation = ref actor.Get<PresentationState>();
            presentation.BodyFacing = presentation.PreviousBodyFacing = new(x, y);
        }
    }
    bool IGroundMovementRules.AllowsPassThroughGoal(Entity actor) =>
        actor.Get<OrderState>() is { HasOrder: true, ActiveOrder: { Kind: UnitActionKind.Enter } order } &&
        TryGetEntity(order.Target, out var carrier) && IsAircraft(carrier) && carrier.Get<FlightState>().Base != default;

    void IGroundMovementRules.RouteRejected(Entity actor, WorldPosition target)
    {
        var identity = actor.Get<EntityIdentity>();
        EmitEvent(new(Tick, WorldEventKind.NoRoute, identity.Id, target, identity.Type));
    }

    long? IGroundMovementRules.GroupMoveStarted(Entity actor)
    {
        ref var state = ref actor.Get<OrderState>();
        // An arrived member can be moving again after an exchange within
        // the same cohort. A new order still takes priority over that return.
        return !state.HasOrder || state.ActiveOrder is
            { Kind: UnitActionKind.Move, Group: true, GlobalRoute: false, GroupAnchor: not null }
            ? state.OrderStarted : null;
    }

    WorldPosition? IGroundMovementRules.GroupAnchor(Entity actor) => actor.Get<OrderState>().ActiveOrder.GroupAnchor;

    void IGroundMovementRules.GroupGoalChanged(Entity actor, WorldPosition goal)
    {
        ref var orders = ref actor.Get<OrderState>();
        orders.ActiveOrder = orders.ActiveOrder with { Position = goal };
    }
}
