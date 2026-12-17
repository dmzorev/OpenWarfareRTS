using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private readonly List<EntityId> _nearTraffic = [];
    private bool[] _trafficHold = [];

    private readonly ref partial struct MovementTick
    {
        private bool TryLeaveQueue(int index, MotionIndex.BodyToken body, WorldPosition next, out WorldPosition step)
        {
            var actor = _entityHandles[index];
            var p = actor.Get<SpatialState>().Position;
            int dx = (next.X - p.X) / 2, dy = (next.Y - p.Y) / 2;
            step = default;
            if (dx == 0 && dy == 0) return false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                int sign = attempt % 2 == 0 ? 1 : -1;
                var candidate = p with { X = p.X - sign * dy - attempt / 2 * dx, Y = p.Y + sign * dx - attempt / 2 * dy };
                if (!ClearTerrain(index, p, candidate) || !StopAllowed(actor, candidate)) continue;
                candidate = GroundPosition(candidate, p.Elevation, _navigation.Grid);
                if (!_motion.ClearMove(body, candidate, out _)) continue;
                step = candidate;
                return true;
            }
            return false;
        }

        private void ReserveRightOfWay()
        {
            if (_state._scheduled.Count == 0) return;
            if (_state._trafficHold.Length < Count) Array.Resize(ref _state._trafficHold, _entityHandles.Length);
            Array.Clear(_state._trafficHold, 0, Count);
            foreach (int i in _state._scheduled)
            {
                var actor = _entityHandles[i];
                var identity = actor.Get<EntityIdentity>();
                var from = actor.Get<SpatialState>().Position;
                var body = _state._profiles[identity.Type].Body;
                var to = ForecastEnd(i);
                if (to.X == from.X && to.Y == from.Y || _state._trafficHold[i]) continue;
                int reach = Math.Max(body.HalfWidth, body.HalfHeight);
                _motion.Query(from, to, reach + _navigation.Grid.CellSize, _state._nearTraffic);
                foreach (var id in _state._nearTraffic)
                {
                    if (id == identity.Id) continue;
                    int j = _indices[id];
                    var other = _entityHandles[j];
                    var otherProfile = _state._profiles[other.Get<EntityIdentity>().Type];
                    if (otherProfile.Aircraft || RoutePlanner(other) == _lower || _state._handled[j] ||
                        other.Get<NavigationAgentState>().YieldFor != default) continue;
                    var p = other.Get<SpatialState>().Position;
                    if (!other.Get<MotionState>().Moving)
                    {
                        if (BodyGeometry.Overlap(from, to, body, p, p, otherProfile.Body) && _state._rules.CanPark(actor, other))
                            ParkOffRoute(j, identity.Id, from, to, body);
                        continue;
                    }
                    // Release a stalled reservation. A vehicle already in the crossing must be able to leave.
                    if (!_state._rules.CanCoordinate(actor, other) || _state._trafficHold[j] ||
                        Tick - actor.Get<NavigationAgentState>().LastProgressTick > 4 ||
                        Tick - other.Get<NavigationAgentState>().LastProgressTick > 8 ||
                        _state._traffic[j] > _state._traffic[i] ||
                        _state._traffic[j] == _state._traffic[i] && id.Value < identity.Id.Value ||
                        BodyGeometry.Overlap(from, to, body, p, p, otherProfile.Body)) continue;
                    var q = ForecastEnd(j);
                    if (q == p || !BodyGeometry.Overlap(from, to, body, p, q, otherProfile.Body)) continue;
                    long ax = to.X - from.X, ay = to.Y - from.Y, bx = q.X - p.X, by = q.Y - p.Y;
                    if (Math.Abs(ax * by - ay * bx) <= Math.Abs(ax * bx + ay * by) / 2) continue;
                    _state._trafficHold[j] = true;
                }
            }
        }

        private WorldPosition ForecastEnd(int i)
        {
            var actor = _entityHandles[i];
            var p = actor.Get<SpatialState>().Position;
            ref var agent = ref actor.Get<NavigationAgentState>();
            var motion = actor.Get<MotionState>();
            var grid = _navigation.Grid;
            WorldPosition waypoint;
            if (agent.PathCursor < agent.PathLength) waypoint = Path(i)[agent.PathCursor];
            else if (agent.Route is { HasWaypoint: true } route && route.Revision == grid.Revision) waypoint = route.Waypoint;
            else if (agent.Route?.Points.Length == 1) waypoint = motion.Target;
            else return p;
            var profile = _state._profiles[actor.Get<EntityIdentity>().Type].Locomotor;
            int speed = SpeedPerTick;
            if (profile.Drive is { } drive) speed = Math.Min(drive.ForwardSpeed, motion.DriveSpeed + drive.Acceleration * 3);
            if (_navigation.UsesWeightedRoutes || profile.Drive.HasValue) speed = speed * profile.At(grid, p).Speed / 1024;
            if (speed <= 0) return p;
            return MovementMath.StepTowards(p, waypoint, (int)Math.Min(grid.CellSize * 3L, speed * 6L));
        }

        private void ParkOffRoute(int index, EntityId requester, WorldPosition from, WorldPosition to, BodyShape body)
        {
            var actor = _entityHandles[index];
            var identity = actor.Get<EntityIdentity>();
            var other = _state._profiles[identity.Type].Body;
            var p = actor.Get<SpatialState>().Position;
            int dx = to.X - from.X, dy = to.Y - from.Y;
            long side = (long)dx * (p.Y - from.Y) - (long)dy * (p.X - from.X);
            int distance = Math.Max(body.HalfWidth + other.HalfWidth, body.HalfHeight + other.HalfHeight);
            var grid = _navigation.Grid;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                int sign = (attempt % 2 == 0) == (side >= 0) ? 1 : -1;
                int step = distance + grid.CellSize / 4 + attempt / 2 * distance;
                long length = (long)IntegerMath.SquareRoot((ulong)DistanceSquared(from, to));
                var point = new WorldPosition(p.X - (int)((long)dy * step * sign / length),
                    p.Y + (int)((long)dx * step * sign / length));
                if (!ClearTerrain(index, p, point) || !StopAllowed(actor, point) ||
                    BodyGeometry.Overlap(from, to, body, point, point, other) ||
                    !_motion.ClearSegment(_motion.Resolve(identity.Id), p, point)) continue;
                point = GroundPosition(point, p.Elevation, grid);
                SetTarget(actor, point, null);
                ref var agent = ref actor.Get<NavigationAgentState>();
                agent.GoalCell = grid.CellAt(point);
                agent.Route = new([point], grid.Revision);
                _state.RegularParkingMoves++;
                _state.NavigationYields++;
                _state.ObserveLocalNavigation?.Invoke(new(LocalNavigationEventKind.YieldStarted, requester, identity.Id));
                return;
            }
        }
    }
}
