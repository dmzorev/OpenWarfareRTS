using Frent;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    // Active reserves the next crossing only. LastTruck tracks the previous
    // trolley cycle and guards the outbound path against opposing traffic.
    private struct LaneState
    {
        public EntityId Active, LastTruck;
        public int Direction, LastDirection;
        public long Admitted, Started;

        public readonly bool Valid(long tick) =>
            (Active == default ? Direction == 0 && Admitted == 0 : Direction is 1 or -1 && Admitted > 0 && Admitted <= tick) &&
            (LastTruck == default ? LastDirection == 0 && Started == 0 : LastDirection is 1 or -1 && Started > 0 && Started <= tick);

        public void Release()
        {
            Active = default;
            Direction = 0;
            Admitted = 0;
        }
    }

    private readonly record struct LaneGeometry(WorldPosition Center, int X, int Y, int Half, int Cell, int Pickup)
    {
        public int QueueReach => Half + 6 * Cell;
        public int Along(WorldPosition p) => (p.X - Center.X) * X + (p.Y - Center.Y) * Y;
        public int Across(WorldPosition p) => (p.Y - Center.Y) * X - (p.X - Center.X) * Y;
        public WorldPosition Point(int offset) => Center with { X = Center.X + X * offset, Y = Center.Y + Y * offset };
    }

    private LaneGeometry LaneOf(Entity station)
    {
        var definition = _types[station.Get<EntityIdentity>().Type];
        var stamp = definition.Footprint!;
        var lane = definition.Supply!.Lane!;
        var (x, y) = RotationOf(station) switch { 1 => (0, 1), 2 => (-1, 0), 3 => (0, -1), _ => (1, 0) };
        var center = ProductionExit(station, new(0, lane.OffsetY));
        return new(center, x, y, stamp.HalfWidth, stamp.CellSize, lane.PickupX);
    }

    private WorldPosition LaneEnd(LaneGeometry lane, int type, int side, bool entry = false)
    {
        // Queue with the leading edge of the body at the gate. The exit
        // target stays further ahead to avoid braking inside the lane.
        var body = _types[type].Body;
        int offset = entry ? (lane.X == 0 ? body.HalfHeight : body.HalfWidth) : lane.Cell / 2;
        var outside = lane.Point(side * (lane.Half + offset));
        if (outside.X >= 0 && outside.Y >= 0 && outside.X < Width && outside.Y < Depth && StopAllowed(type, outside))
            return outside;
        return lane.Point(side * (lane.Half - lane.Cell / 2));
    }

    private bool LaneReachable(Entity actor, Entity station)
    {
        int type = actor.Get<EntityIdentity>().Type;
        var lane = LaneOf(station);
        var position = actor.Get<SpatialState>().Position;
        int near = lane.Along(position) < lane.Pickup ? -1 : 1;
        return CanApproachSupply(type, position, LaneEnd(lane, type, near, entry: true)) &&
            StopAllowed(type, LaneEnd(lane, type, -near));
    }

    private readonly List<EntityId> _laneNeighbors = [];

    // A follower may enter while the preceding truck is still moving. Only
    // the first loaded truck in line can commit to crossing the pickup point.
    private int QueueHeadway(Entity actor, LaneGeometry lane, int side, WorldPosition position,
        EntityId crossing, out bool queuedAhead)
    {
        queuedAhead = false;
        if (_motion == null || Math.Abs(lane.Across(position)) > lane.Cell / 3) return int.MaxValue;
        int distance = lane.Along(position) * side;
        if (distance > lane.QueueReach) return int.MaxValue;
        int closest = int.MaxValue;
        _motion.Query(position, lane.Point(lane.Pickup), lane.Cell / 2, _laneNeighbors);
        var station = actor.Get<TruckState>().Station;
        foreach (var id in _laneNeighbors)
        {
            if (!TryGetEntity(id, out var other) || !other.Has<TruckState>() ||
                other.Get<TruckState>().Station != station || !other.Get<TruckState>().Returning) continue;
            var ahead = other.Get<SpatialState>().Position;
            int delta = distance - side * lane.Along(ahead);
            if (delta > 0 && side * (lane.Along(ahead) - lane.Pickup) > 0 &&
                Math.Abs(lane.Across(ahead)) <= lane.Cell / 3)
            {
                queuedAhead |= id != crossing;
                closest = Math.Min(closest, delta);
            }
        }
        return closest;
    }

    private void DriveThrough(int index, Entity station)
    {
        var actor = _entityHandles[index];
        var identity = actor.Get<EntityIdentity>();
        ref var state = ref station.Get<LaneState>();
        ref var motion = ref actor.Get<MotionState>();
        ref var phase = ref actor.Get<OrderState>().OrderPhase;
        var lane = LaneOf(station);
        var position = actor.Get<SpatialState>().Position;
        int along = lane.Along(position);
        phase = OrderPhase.Approaching;
        if (state.Active == identity.Id)
        {
            if (!motion.Moving) SetTarget(index, LaneEnd(lane, identity.Type, state.Direction));
            return;
        }

        int side = along < lane.Pickup ? -1 : 1;
        int distance = side * (along - lane.Pickup);
        int headway = QueueHeadway(actor, lane, side, position, state.Active, out bool queuedAhead);
        // Circular bodies cover just the width. Leave room for the truck bed.
        var body = _types[identity.Type].Body;
        if (Math.Abs(along) >= lane.Half && headway < 4 * Math.Max(body.HalfWidth, body.HalfHeight))
        {
            if (motion.Moving) Halt(index);
            phase = OrderPhase.Waiting;
            return;
        }
        int stopDistance = lane.Cell * 3 / 2;
        bool atEntry = distance >= stopDistance - 64 && Math.Abs(along) <= lane.Half + lane.Cell &&
            Math.Abs(lane.Across(position)) <= lane.Cell / 12;
        bool sameDirection = state.Active != default ? state.Direction == -side :
            state.LastTruck == default || state.LastDirection == -side;
        if (atEntry && sameDirection && !queuedAhead)
        {
            if (state.Active == default && (state.LastTruck == default ||
                ArrivesAfterReset(identity.Type, motion.DriveSpeed, distance,
                    TypeOf(station).Supply!.Lane!.CycleTicks - (Tick - state.Started))))
            {
                var exit = LaneEnd(lane, identity.Type, -side);
                if (StopAllowed(identity.Type, exit) && SetTarget(index, exit, requireMove: true))
                {
                    state.Active = identity.Id;
                    state.Direction = -side;
                    state.Admitted = Tick;
                    return;
                }
            }

            // Roll up to the last legal stop before the hoist. Keep the pickup
            // itself transit-only, and never reserve a crossing while waiting.
            var stop = lane.Point(lane.Pickup + side * stopDistance);
            if (distance > stopDistance && (motion.Target.X != stop.X || motion.Target.Y != stop.Y) && StopAllowed(identity.Type, stop))
                SetTarget(index, stop, requireMove: true);
        }
        if (motion.Moving) return;
        phase = OrderPhase.Waiting;
        if (atEntry || (Tick + identity.Id.Value) % 4 != 0) return;
        var entry = LaneEnd(lane, identity.Type, side, entry: true);
        if (CanApproachSupply(identity.Type, position, entry)) SetTarget(index, entry);
        else actor.Get<TruckState>().Station = default;
    }

    // Before movement on this tick, bound the distance the truck can cover
    // through the last busy tick. Turns, terrain and obstacles can only delay it.
    private bool ArrivesAfterReset(int type, int speed, int distance, long busyTicks)
    {
        if (busyTicks <= 0) return true;
        if (_types[type].Locomotor.Drive is not { } drive) return busyTicks * SpeedPerTick < distance;
        int limit = drive.ForwardSpeed;
        int initial = Math.Abs(speed);
        // Sum the accelerating steps, then the remaining steps at full speed.
        long ramp = Math.Min(busyTicks, (limit - initial) / drive.Acceleration);
        long travel = ramp * initial + drive.Acceleration * ramp * (ramp + 1) / 2 + (busyTicks - ramp) * limit;
        return travel < distance;
    }

    // Empties keep their own exit target, even after another truck has entered.
    // Turn away from the lane before resuming the route back to the mine.
    private bool ContinueLaneExit(int index, Entity station)
    {
        var actor = _entityHandles[index];
        ref var motion = ref actor.Get<MotionState>();
        var path = actor.Get<SpatialState>().Position;
        var lane = LaneOf(station);
        int direction = Math.Sign(lane.Along(motion.Target));
        int end = lane.Half - lane.Cell / 2;
        if (Math.Abs(lane.Across(motion.Target)) > lane.Cell / 2 ||
            direction * lane.Along(path) < end)
            return motion.Moving && Tick - GroundMovement.LastProgressTick(actor) <= 125;

        var turn = lane.Point(direction * end);
        int outside = (TypeOf(station).Supply!.Lane!.OffsetY < 0 ? -1 : 1) * (lane.Cell * 2);
        var clear = turn with { X = turn.X - outside * lane.Y, Y = turn.Y + outside * lane.X };
        return clear.X > 0 && clear.Y > 0 && clear.X < Width && clear.Y < Depth &&
            CanApproachSupply(actor.Get<EntityIdentity>().Type, path, clear) && SetTarget(index, clear, requireMove: true);
    }

    private bool StillExiting(EntityId id, uint station, LaneGeometry lane)
    {
        if (!TryGetEntity(id, out var actor) || !IsOnMap(actor) || !actor.Has<TruckState>() ||
            actor.Get<TruckState>().Station.Value != station || actor.Get<OrderState>().HasOrder) return false;
        return Math.Abs(lane.Across(actor.Get<SpatialState>().Position)) < lane.Cell;
    }

    private void AdvanceLanes()
    {
        foreach (uint value in _laneDepots)
        {
            var station = _entityHandles[_indices[new(value)]];
            ref var state = ref station.Get<LaneState>();
            if (state.LastTruck != default && Tick - state.Started >= TypeOf(station).Supply!.Lane!.CycleTicks &&
                !StillExiting(state.LastTruck, value, LaneOf(station)))
            {
                state.LastTruck = default;
                state.LastDirection = 0;
                state.Started = 0;
            }
            if (state.Active == default) continue;
            uint owner = station.Get<OwnershipState>().Owner;
            if (!TryGetEntity(state.Active, out var actor) || !IsOnMap(actor) || owner == 0 ||
                actor.Get<OwnershipState>().Owner != owner || actor.Get<OrderState>().HasOrder ||
                !actor.Has<TruckState>() || !actor.Get<TruckState>().Automatic || actor.Get<TruckState>().Station.Value != value)
            {
                state.Release();
                continue;
            }
            ref var truck = ref actor.Get<TruckState>();
            var path = actor.Get<SpatialState>();
            var lane = LaneOf(station);
            int direction = state.Direction;
            int x = lane.Along(path.Position);
            if (truck.Returning && (state.LastTruck == default || Tick - state.Started >= TypeOf(station).Supply!.Lane!.CycleTicks) &&
                direction * (lane.Along(path.Previous) - lane.Pickup) < 0 &&
                direction * (x - lane.Pickup) >= 0 && Math.Abs(lane.Across(path.Position)) <= lane.Cell / 4)
            {
                _economy.Credit(owner, truck.Cargo);
                truck.Cargo = 0;
                truck.Returning = false;
                state.LastTruck = state.Active;
                state.Started = Tick;
                state.LastDirection = direction;
                state.Release();
                continue;
            }

            // Recover from a blocked or diverted approach without losing the load.
            if (direction * x <= -lane.Half && Math.Abs(lane.Across(path.Position)) > lane.Cell / 3)
            {
                // Yielding to cross traffic displaced this truck before it entered.
                Halt(_indices[state.Active]);
                state.Release();
                continue;
            }
            bool stalled = Tick - state.Admitted > 250 && Tick - GroundMovement.LastProgressTick(actor) > 125;
            if (!stalled && direction * x < lane.Half - lane.Cell / 2) continue;
            state.Release();
            truck.Station = default;
        }
    }
}
