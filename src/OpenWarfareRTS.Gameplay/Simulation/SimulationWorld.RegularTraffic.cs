using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    RegularTraffic IGroundMovementRules.Traffic(Entity actor)
    {
        ref var orders = ref actor.Get<OrderState>();
        if (orders.CombatTarget != default || orders.SuspendedOrder.HasValue) return RegularTraffic.None;
        if (orders.HasOrder)
            return orders.ActiveOrder is { Kind: UnitActionKind.Patrol, PatrolRoute.Count: > 1 } order &&
                orders.OrderPhase == OrderPhase.Moving && order.Position == actor.Get<MotionState>().Target
                ? RegularTraffic.Patrol : RegularTraffic.None;
        if (!actor.Has<TruckState>() || TypeOf(actor).DroneEscort?.Role == DroneEscortRole.Supply) return RegularTraffic.None;
        ref var truck = ref actor.Get<TruckState>();
        if (!truck.Automatic || truck.Station == default) return RegularTraffic.None;
        if (TryGetEntity(truck.Station, out var station) && station.Has<LaneState>() &&
            InPickupQueue(actor, LaneOf(station))) return RegularTraffic.None;
        return truck.Returning ? RegularTraffic.LoadedTruck : RegularTraffic.EmptyTruck;
    }

    ServiceLine IGroundMovementRules.Line(Entity actor)
    {
        ref var truck = ref actor.Get<TruckState>();
        return new(actor.Get<OwnershipState>().Owner, truck.Mine, truck.Depot);
    }

    RegularLeg? IGroundMovementRules.ScheduledLeg(Entity actor)
    {
        ref var orders = ref actor.Get<OrderState>();
        uint owner = actor.Get<OwnershipState>().Owner;
        if (orders.HasOrder)
        {
            var order = orders.ActiveOrder;
            var route = order.PatrolRoute!;
            var a = route[(order.PatrolPoint + route.Count - 1) % route.Count];
            var b = order.Position;
            return a.X < b.X || a.X == b.X && a.Y < b.Y ? new(a, b, false, owner) : new(b, a, true, owner);
        }

        ref var truck = ref actor.Get<TruckState>();
        var origin = truck.Returning ? truck.Mine : truck.Depot;
        // Automatic selection is only a hint for the shared trunk. Never pin a station on the player's behalf.
        if (origin == default) origin = NearestSupplyStation(actor, owner, !truck.Returning);
        if (!TrySupplyStation(truck.Returning ? origin : truck.Station, owner, false, out var mine) ||
            !TrySupplyStation(truck.Returning ? truck.Station : origin, owner, true, out var depot) ||
            TypeOf(mine).Movable || TypeOf(depot).Movable) return null;
        var aSite = mine.Get<SpatialState>().Position;
        var bSite = depot.Get<SpatialState>().Position;
        var aStop = Approach(mine, bSite);
        var bStop = Approach(depot, aSite);
        if (depot.Has<LaneState>())
        {
            var lane = LaneOf(depot);
            // Do not redirect a truck that has already joined the station's queue or is leaving the lane.
            if (InPickupQueue(actor, lane)) return null;
            bStop = LaneEnd(lane, actor.Get<EntityIdentity>().Type, lane.Along(aSite) < lane.Pickup ? -1 : 1, entry: true);
        }
        return new(aStop, bStop, !truck.Returning, owner);

        WorldPosition Approach(Entity station, WorldPosition toward)
        {
            var type = TypeOf(station);
            var position = station.Get<SpatialState>().Position;
            int half = Math.Max(type.Footprint?.HalfWidth ?? type.Body.HalfWidth,
                type.Footprint?.HalfHeight ?? type.Body.HalfHeight);
            return MovementMath.StepTowards(position, toward, half + _navigation!.Grid.CellSize);
        }
    }

    private static bool InPickupQueue(Entity actor, LaneGeometry lane)
    {
        var p = actor.Get<SpatialState>().Position;
        // QueueHeadway controls the approach as well as the pickup itself. Braking a
        // crossing vehicle here can leave it in front of the second truck for a full cycle.
        return Math.Abs(lane.Along(p)) <= lane.QueueReach && Math.Abs(lane.Across(p)) <= lane.Cell;
    }

    private bool FriendlyTraffic(Entity requester, Entity other)
    {
        uint owner = other.Get<OwnershipState>().Owner;
        return owner == 0 || AreAllied(requester.Get<OwnershipState>().Owner, owner);
    }

    bool IGroundMovementRules.CanCoordinate(Entity requester, Entity other)
    {
        if (!FriendlyTraffic(requester, other)) return false;
        // A truck admitted to the hoist must keep moving through pickup and exit.
        if (other.Has<TruckState>() && TryGetEntity(other.Get<TruckState>().Station, out var station) && station.Has<LaneState>())
        {
            ref var lane = ref station.Get<LaneState>();
            var id = other.Get<EntityIdentity>().Id;
            if (lane.Active == id || lane.LastTruck == id) return false;
        }
        return true;
    }

    bool IGroundMovementRules.CanPark(Entity requester, Entity blocker) =>
        FriendlyTraffic(requester, blocker) &&
        TypeOf(blocker).Movable && IsOnMap(blocker) && !UpgradeImmobilizes(blocker) && !IsTransformationLocked(blocker) &&
        blocker.Get<OrderState>() is { HasOrder: false, SuspendedOrder: null, PendingOrders: null or { Count: 0 }, CombatTarget: var target } &&
        target == default && (!blocker.Has<TruckState>() || !blocker.Get<TruckState>().Automatic);
}
