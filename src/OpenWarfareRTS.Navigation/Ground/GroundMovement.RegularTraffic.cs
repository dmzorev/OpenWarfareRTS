using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private readonly RegularRoutes _regularRoutes = new();
    private readonly List<int> _scheduled = [];
    private RegularTraffic[] _traffic = [];
    private bool _movingConvoy;
    private bool[] _sharedLine = [];
    private readonly Dictionary<(uint Owner, WorldPosition First, WorldPosition Second), int> _patrolCounts = [];
    private readonly Dictionary<ServiceLine, int> _lineCounts = [];
    private readonly List<(int Index, RegularLeg Leg)> _convoyLinks = [];
    internal int RegularRouteJoins { get; private set; }
    internal int RegularTrafficHolds { get; private set; }
    internal int RegularParkingMoves { get; private set; }
    internal int RegularQueueExits { get; private set; }

    private readonly ref partial struct MovementTick
    {
        private void PrepareRegularRoutes(CancellationToken token)
        {
            var grid = _navigation.Grid;
            var scheduled = _state._scheduled;
            _state._movingConvoy = false;

            var counts = _state._lineCounts;
            counts.Clear();
            var patrols = _state._patrolCounts;
            patrols.Clear();
            _state._regularRoutes.BeginTick();
            if (_state._traffic.Length < Count)
            {
                Array.Resize(ref _state._traffic, _entityHandles.Length);
                Array.Resize(ref _state._sharedLine, _entityHandles.Length);
            }
            Array.Clear(_state._sharedLine, 0, Count);
            Array.Clear(_state._traffic, 0, Count);
            foreach (int i in _movementOrder)
            {
                var actor = _entityHandles[i];
                if (!actor.Get<MotionState>().Moving) continue;
                var kind = _state._rules.Traffic(actor);
                if (kind == RegularTraffic.None) continue;
                var profile = _state._profiles[actor.Get<EntityIdentity>().Type];
                if (profile.Aircraft || profile.Body.Kind == BodyKind.None || RoutePlanner(actor) == _lower ||
                    actor.Get<NavigationAgentState>().YieldFor != default || !_state._rules.IsOnMap(actor)) continue;
                _state._traffic[i] = kind;
                scheduled.Add(i);
                if (kind == RegularTraffic.Patrol)
                {
                    if (_state._rules.ScheduledLeg(actor) is { } patrol)
                    {
                        var key = (patrol.Owner, patrol.First, patrol.Second);
                        patrols[key] = patrols.GetValueOrDefault(key) + 1;
                    }
                    continue;
                }
                var line = _state._rules.Line(actor);
                counts[line] = counts.GetValueOrDefault(line) + 1;
            }
            bool shared = false;
            foreach (int index in scheduled)
            {
                var actor = _entityHandles[index];
                if (_state._traffic[index] != RegularTraffic.Patrol)
                {
                    if (counts[_state._rules.Line(actor)] < 2) continue;
                    shared = true;
                }
                _state._sharedLine[index] = true;
                ref var agent = ref actor.Get<NavigationAgentState>();
                if (agent.Route?.Revision == grid.Revision || agent.PathCursor < agent.PathLength) continue;
                var position = actor.Get<SpatialState>().Position;
                var target = actor.Get<MotionState>().Target;
                long size = grid.CellSize;
                if (DistanceSquared(position, target) / size / size < 36 || !StopAllowed(actor, target) ||
                    _state._rules.ScheduledLeg(actor) is not { } leg) continue;
                // On an open solo patrol keep the straight segment and still reserve the upcoming crossing.
                if (_state._traffic[index] == RegularTraffic.Patrol && patrols[(leg.Owner, leg.First, leg.Second)] == 1 &&
                    ClearTerrain(index, position, target)) continue;
                int type = actor.Get<EntityIdentity>().Type;
                var profile = _state._profiles[type].Locomotor;
                var routes = _state._regularRoutes.Get(grid, type, profile, leg, token);
                if (routes is null) continue;
                var path = leg.Reverse ? routes.Back : routes.Forward;
                JoinRoute(index, path, token);
            }
            if (shared) PrepareConvoyRoutes(token);
        }

        private void PrepareConvoyRoutes(CancellationToken token)
        {
            var grid = _navigation.Grid;
            // Redirect only new group moves with both endpoints near the same active supply link.
            // Resolve station hints once, never once per pair of truck and convoy member.
            var links = _state._convoyLinks;
            links.Clear();
            bool resolved = false;
            foreach (int i in _movementOrder)
            {
                var actor = _entityHandles[i];
                ref var agent = ref actor.Get<NavigationAgentState>();
                if (!agent.GroupMember || !actor.Get<MotionState>().Moving || _state._handled[i]) continue;
                _state._movingConvoy = true;
                if (agent.Route?.Revision == grid.Revision || agent.YieldFor != default ||
                    _state._traffic[i] != RegularTraffic.None || _state._rules.GroupMoveStarted(actor) is null ||
                    RoutePlanner(actor) == _lower || _state._profiles[actor.Get<EntityIdentity>().Type].Aircraft) continue;
                var p = actor.Get<SpatialState>().Position;
                var target = actor.Get<MotionState>().Target;
                long length = DistanceSquared(p, target);
                if (length / grid.CellSize / grid.CellSize < 144 || !StopAllowed(actor, target) || ClearTerrain(i, p, target)) continue;
                if (!resolved)
                {
                    resolved = true;
                    foreach (int j in _state._scheduled)
                    {
                        if (!_state._sharedLine[j] || _state._traffic[j] == RegularTraffic.Patrol ||
                            _state._rules.ScheduledLeg(_entityHandles[j]) is not { } leg) continue;
                        bool duplicate = false;
                        foreach (var existing in links)
                            if (existing.Leg.Owner == leg.Owner && existing.Leg.First == leg.First && existing.Leg.Second == leg.Second)
                            { duplicate = true; break; }
                        if (duplicate) continue;
                        links.Add((j, leg));
                        if (links.Count == 8) break;
                    }
                }
                foreach (var (j, link) in links)
                {
                    if (!_state._rules.SameOwner(actor, _entityHandles[j])) continue;
                    bool reverse = DistanceSquared(p, link.Second) < DistanceSquared(p, link.First);
                    if (DistanceSquared(p, reverse ? link.Second : link.First) > length / 4 ||
                        DistanceSquared(target, reverse ? link.First : link.Second) > length / 4) continue;
                    int type = actor.Get<EntityIdentity>().Type;
                    var profile = _state._profiles[type].Locomotor;
                    if (_state._regularRoutes.Get(grid, type, profile, link, token) is not { } pair) continue;
                    JoinRoute(i, reverse ? pair.Back : pair.Forward, token);
                    if (agent.Route?.Revision == grid.Revision) break;
                }
            }
        }

        private void JoinRoute(int index, WorldPosition[] path, CancellationToken token)
        {
            var grid = _navigation.Grid;
            var actor = _entityHandles[index];
            ref var agent = ref actor.Get<NavigationAgentState>();
            var position = actor.Get<SpatialState>().Position;
            var target = actor.Get<MotionState>().Target;
            var profile = _state._profiles[actor.Get<EntityIdentity>().Type].Locomotor;
            long size = grid.CellSize;
            if (path.Length < 6) return;
            int first = 0, last = path.Length - 1;
            for (int j = 1; j < path.Length; j++)
                if (DistanceSquared(position, path[j]) < DistanceSquared(position, path[first])) first = j;
            if (first >= last - 2 || DistanceSquared(position, path[first]) / size / size > 625) return;
            // Keep the actual order endpoint. Join a few cells ahead and leave the trunk before docking.
            int join = Math.Min(first + 2, last - 1);
            while (join >= first && !ClearTerrain(index, position, path[join])) join--;
            while (last > join && !ClearTerrain(index, path[last], target)) last--;
            WorldPosition[]? access = null;
            if (join < first)
            {
                join = Math.Min(first + 6, last - 1);
                if (join <= first) return;
                access = _state._regularRoutes.Connect(grid, profile, position, path[join], token);
                if (access is null) return;
            }
            if (last <= join || DistanceSquared(path[last], target) / size / size > 625) return;
            int prefix = access?.Length - 1 ?? 0;
            var points = new WorldPosition[prefix + last - join + 2];
            access?.CopyTo(points, 0);
            Array.Copy(path, join, points, prefix, last - join + 1);
            points[^1] = target;
            agent.Route = new(points, grid.Revision);
            _state.RegularRouteJoins++;
        }
    }
}
