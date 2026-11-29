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
    internal long NavigationMovementTicks => _groundMovement.NavigationMovementTicks;
    internal long NavigationForecastTicks => _groundMovement.NavigationForecastTicks;
    internal Action<LocalNavigationEvent>? ObserveLocalNavigation
    {
        get => _groundMovement.ObserveLocalNavigation;
        set => _groundMovement.ObserveLocalNavigation = value;
    }
    internal NavigationForecastObserver? ObserveNavigationForecast
    {
        get => _groundMovement.ObserveNavigationForecast;
        set => _groundMovement.ObserveNavigationForecast = value;
    }

    private void UpdateNavigation(CancellationToken token)
    {
        EnsureMovementOrder();
        _groundMovement.Step(_navigation!, _underpassNavigation, _motion!, _entityHandles,
            _movementOrder.AsSpan(0, Count), _indices, Tick, SpeedPerTick, token);
    }

    bool IGroundMovementRules.HasReservations => _construction?.HasReservations == true;
    bool IGroundMovementRules.IsOnMap(Entity actor) => IsOnMap(actor);
    bool IGroundMovementRules.OnLowerSurface(WorldPosition point) => OnLowerSurface(point);
    bool IGroundMovementRules.UsesLowerRoute(Entity actor) => RoutePlanner(actor) == _underpassNavigation;
    bool IGroundMovementRules.CanYield(Entity requester, Entity blocker) =>
        _types[blocker.Get<EntityIdentity>().Type].Movable && !UpgradeImmobilizes(blocker) && !IsTransformationLocked(blocker) &&
        requester.Get<OwnershipState>().Owner == blocker.Get<OwnershipState>().Owner;
    bool IGroundMovementRules.SameOwner(Entity first, Entity second) =>
        first.Get<OwnershipState>().Owner == second.Get<OwnershipState>().Owner;
    bool IGroundMovementRules.SiteStopClear(WorldPosition point, BodyShape body) =>
        _construction?.SiteStopClear(point, body) != false;

    void IGroundMovementRules.RouteRejected(Entity actor, WorldPosition target)
    {
        var identity = actor.Get<EntityIdentity>();
        EmitEvent(new(Tick, WorldEventKind.NoRoute, identity.Id, target, identity.Type));
    }

    void IGroundMovementRules.GroupGoalChanged(Entity actor, WorldPosition goal)
    {
        ref var orders = ref actor.Get<OrderState>();
        orders.ActiveOrder = orders.ActiveOrder with { Position = goal };
    }
}
