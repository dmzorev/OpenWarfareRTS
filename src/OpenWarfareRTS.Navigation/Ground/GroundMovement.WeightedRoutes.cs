using System.Diagnostics;
using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    /// <summary>Keeps a pending approach or updates the exact endpoint of an active weighted pursuit.</summary>
    public bool TryRetargetPursuit(Entity actor, WorldPosition target, NavigationMap map,
        WorldPosition? projectedFrom = null, CancellationToken token = default)
    {
        ref var agent = ref actor.Get<NavigationAgentState>();
        ref var motion = ref actor.Get<MotionState>();
        var grid = map.Grid;
        if (!map.Planner.UsesWeightedRoutes || !motion.Moving || agent.GroupMember || agent.YieldFor != default) return false;

        var position = actor.Get<SpatialState>().Position;
        const long maxShift = WorldPosition.UnitsPerCell;
        if (position == target || DistanceSquared(motion.Target, target) > maxShift * maxShift) return false;
        int type = actor.Get<EntityIdentity>().Type;
        var profile = _profiles[type];
        if (agent.Route is null)
        {
            // Give the queued field a stable key until it is ready or a direct approach opens.
            return CanStop(motion.Target) && (motion.Target == target || !CanConnect(position, target));
        }
        var route = agent.Route;
        if (route.Crossings is not null || route.Revision != grid.Revision || !CanStop(target)) return false;
        if (route.Points.Length == 1 && agent.WaitTicks > 0 && agent.PathCursor == agent.PathLength &&
            projectedFrom is { } requested && CanConnect(position, target) &&
            !map.CanReach(type, profile.Locomotor, position, requested, token))
        {
            // Restart the cheap approach when local movement cannot reach the original target.
            return false;
        }
        if (motion.Target == target) return true;

        int last = route.Points.Length - 1;
        bool onFinalLeg = route.Cursor >= last;
        var from = onFinalLeg ? position : route.Points[last - 1];
        if (!CanConnect(from, target)) return false;

        motion.Target = target;
        agent.GoalCell = grid.CellAt(target);
        route.Points[last] = target;
        if (onFinalLeg)
        {
            route.HasWaypoint = false;
            ClearLocalDetour(ref agent);
        }
        return true;

        bool CanStop(WorldPosition point) => _rules.SiteStopClear(point, profile.Body) &&
            TerrainGeometry.CanStop(grid, point, profile.Body, profile.Locomotor);

        bool CanConnect(WorldPosition start, WorldPosition end)
        {
            if (!TerrainGeometry.Clear(grid, start, end, profile.Body, profile.Locomotor) ||
                _siteMovementClear?.Invoke(start, end, profile.Body) == false) return false;
            long squared = DistanceSquared(start, end);
            long length = (long)IntegerMath.SquareRoot((ulong)squared);
            if (length * length < squared) length++;
            return TerrainCost.Segment(grid, profile.Locomotor, start, end) <= length * profile.Locomotor.MinimumCost * 2;
        }
    }

    internal int WeightedGroupRequests { get; private set; }
    internal LocalMotionSearch LocalSearchDiagnostics => _localSearch;

    private readonly ref partial struct MovementTick
    {
        private const int MinimumCorridorDistance = 32 * WorldPosition.UnitsPerCell;

        private void PrepareWeightedRoutes(TerrainRoutePlanner navigation, CancellationToken token)
        {
            var grid = navigation.Grid;
            var candidates = navigation.UsesCoarseCorridors ? _state._corridorCandidates ??= [] : null;
            var activeTargets = candidates is null ? null : _state._corridorActiveTargets ??= [];
            candidates?.Clear();
            activeTargets?.Clear();
            if (_state._weightedRequests.Length < Count) Array.Resize(ref _state._weightedRequests, _entityHandles.Length);
            int requests = 0;
            for (int order = 0; order < Count; order++)
            {
                token.ThrowIfCancellationRequested();
                int i = _movementOrder[order]; var entity = _entityHandles[i];
                ref var entitySpatial = ref entity.Get<SpatialState>();
                var entityIdentity = entity.Get<EntityIdentity>();
                ref var entityMotion = ref entity.Get<MotionState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                if (_lower is not null && RoutePlanner(entity) != navigation) continue;
                if (!entityMotion.Moving || entityNavigation.YieldFor.Value != 0) continue;
                if (activeTargets is not null && !entityNavigation.GroupMember)
                {
                    var key = (navigation.Profile(entityIdentity.Type), entityMotion.Target);
                    activeTargets[key] = activeTargets.GetValueOrDefault(key) + 1;
                }
                if (entityNavigation.Route is { } old && old.Revision == grid.Revision) continue;
                int profile = navigation.Profile(entityIdentity.Type);
                var resolver = navigation.Resolver(entityIdentity.Type, _state._profiles[entityIdentity.Type].Locomotor);
                if (!StopAllowed(entityIdentity.Type, entityMotion.Target, grid) &&
                    !(_state._rules.AllowsPassThroughGoal(entity) && ClearTerrain(i, entityMotion.Target, entityMotion.Target)))
                { RejectRoute(entity); continue; }
                var locomotor = _state._profiles[entityIdentity.Type].Locomotor;
                long dx = (long)entityMotion.Target.X - entitySpatial.Position.X, dy = (long)entityMotion.Target.Y - entitySpatial.Position.Y;
                long length = (long)IntegerMath.SquareRoot((ulong)(dx * dx + dy * dy)); if (length * length < dx * dx + dy * dy) length++;
                if (ClearTerrain(i, entitySpatial.Position, entityMotion.Target))
                {
                    if (TerrainCost.Segment(grid, locomotor, entitySpatial.Position, entityMotion.Target) <= length * locomotor.MinimumCost * 2)
                    { entityNavigation.Route = new([entityMotion.Target], grid.Revision); continue; }
                    if (!entityNavigation.GroupMember && length <= RouteGeometry.ExactStep &&
                        navigation.ShortWeightedRoute(resolver, entitySpatial.Position, entityMotion.Target) is { } shortRoute)
                    { entityNavigation.Route = new(shortRoute, grid.Revision); continue; }
                }
                // An exact clear segment proves reachability without constructing a full-map clearance mask.
                int start = resolver.NodeAt(entitySpatial.Position, token), goal = resolver.NodeAt(entityMotion.Target, token);
                if (start < 0 || goal < 0 || !navigation.CanReach(profile, start, goal, token))
                { RejectRoute(entity); continue; }
                if (entityNavigation.GroupMember)
                {
                    _state.WeightedGroupRequests++;
                    long before = Stopwatch.GetTimestamp();
                    WorldPosition[]? points;
                    bool ready;
                    if (_state._rules.GroupAnchor(entity) is { } anchor)
                        ready = navigation.TryAnchoredRoute(entityIdentity.Type, locomotor, anchor, start, goal,
                            entityMotion.Target, build: true, out points, token);
                    else
                    {
                        points = navigation.WeightedGroupRoute(profile, resolver, locomotor, start, goal, entityMotion.Target, token);
                        ready = true;
                    }
                    _state.GroupRouteBuildMilliseconds += Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                    if (!ready) continue;
                    if (points is null) RejectRoute(entity);
                    else entityNavigation.Route = new(points, grid.Revision);
                }
                else
                {
                    var request = new RouteRequest(profile, goal);
                    _state._weightedRequests[requests++] = request;
                    // Copy the path while its field is available. Preparing other keys can evict it this tick.
                    UsePreparedWeightedRoute(entity, navigation, request, start, entitySpatial.Position, token);
                    if (candidates is not null &&
                        !candidates.TryAdd(request, (length >= MinimumCorridorDistance ? i : -1, start)))
                        candidates[request] = (-1, 0);
                }
            }
            if (candidates is { Count: > 0 }) PrepareWithCorridors(navigation, requests, candidates, activeTargets!, token);
            else navigation.PrepareWeighted(_state._weightedRequests.AsSpan(0, requests), token);
            for (int i = 0; i < Count; i++)
            {
                token.ThrowIfCancellationRequested(); var entity = _entityHandles[i];
                var entityIdentity = entity.Get<EntityIdentity>();
                ref var entityMotion = ref entity.Get<MotionState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                if (_lower is not null && RoutePlanner(entity) != navigation) continue;
                if (!entityMotion.Moving || entityNavigation.GroupMember || entityNavigation.YieldFor.Value != 0 ||
                    entityNavigation.Route is { } old && old.Revision == grid.Revision) continue;
                int profile = navigation.Profile(entityIdentity.Type);
                var resolver = navigation.Resolver(entityIdentity.Type, _state._profiles[entityIdentity.Type].Locomotor);
                var origin = entity.Get<SpatialState>().Position;
                int goal = resolver.NodeAt(entityMotion.Target, token), start = resolver.NodeAt(origin, token);
                if (goal < 0 || start < 0) { RejectRoute(entity); continue; }
                UsePreparedWeightedRoute(entity, navigation, new(profile, goal), start, origin, token);
            }
        }

        private void UsePreparedWeightedRoute(Entity actor, TerrainRoutePlanner navigation, RouteRequest request, int start,
            WorldPosition origin, CancellationToken token)
        {
            if (!navigation.TryWeightedRoute(request, start, origin, actor.Get<MotionState>().Target, out var points, token)) return;
            if (points is null) RejectRoute(actor);
            else actor.Get<NavigationAgentState>().Route = new(points, navigation.Grid.Revision);
        }

        private void PrepareWithCorridors(TerrainRoutePlanner navigation, int requests,
            Dictionary<RouteRequest, (int Index, int Start)> candidates,
            Dictionary<(int Profile, WorldPosition Target), int> activeTargets, CancellationToken token)
        {
            var actors = _entityHandles;
            int eligible = 0, attempted = 0;
            foreach (var (request, candidate) in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (!navigation.HasWeightedField(request, candidate.Start) && IsIndividual(request, candidate.Index)) eligible++;
            }
            navigation.PrepareWeighted(_state._weightedRequests.AsSpan(0, requests), token, eligible == 0 ? null : TryCorridor);
            navigation.CorridorWaits += eligible - attempted;

            bool IsIndividual(RouteRequest request, int index) => index >= 0 &&
                activeTargets[(request.Profile, actors[index].Get<MotionState>().Target)] == 1;

            bool TryCorridor(RouteRequest request)
            {
                token.ThrowIfCancellationRequested();
                if (!candidates.TryGetValue(request, out var candidate) || !IsIndividual(request, candidate.Index)) return false;
                attempted++;
                var actor = actors[candidate.Index];
                var points = navigation.TryCorridor(request, candidate.Start, actor.Get<SpatialState>().Position,
                    actor.Get<MotionState>().Target, token);
                if (points is null) return false;
                actor.Get<NavigationAgentState>().Route = new(points, navigation.Grid.Revision);
                return true;
            }
        }
    }
}
