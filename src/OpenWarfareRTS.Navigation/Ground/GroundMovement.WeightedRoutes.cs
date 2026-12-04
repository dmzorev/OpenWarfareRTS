using System.Diagnostics;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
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
                if (!StopAllowed(entityIdentity.Type, entityMotion.Target) &&
                    !(_state._rules.AllowsPassThroughGoal(entity) && ClearTerrain(i, entityMotion.Target, entityMotion.Target)))
                { RejectRoute(entity); continue; }
                var locomotor = _state._profiles[entityIdentity.Type].Locomotor;
                long dx = (long)entityMotion.Target.X - entitySpatial.Position.X, dy = (long)entityMotion.Target.Y - entitySpatial.Position.Y;
                long length = (long)IntegerMath.SquareRoot((ulong)(dx * dx + dy * dy)); if (length * length < dx * dx + dy * dy) length++;
                int cheapest = locomotor.MinimumCost;
                if (ClearTerrain(i, entitySpatial.Position, entityMotion.Target) &&
                    TerrainCost.Segment(grid, locomotor, entitySpatial.Position, entityMotion.Target) <= length * cheapest * 2)
                { entityNavigation.Route = new([entityMotion.Target], grid.Revision); continue; }
                // An exact clear segment proves reachability without constructing a full-map clearance mask.
                int start = resolver.NodeAt(entitySpatial.Position, token), goal = resolver.NodeAt(entityMotion.Target, token);
                if (start < 0 || goal < 0 || !navigation.CanReach(profile, start, goal, token))
                { RejectRoute(entity); continue; }
                if (entityNavigation.GroupMember)
                {
                    long before = Stopwatch.GetTimestamp();
                    var points = navigation.WeightedGroupRoute(profile, resolver, locomotor, start, goal, entityMotion.Target, token);
                    if (points is null) RejectRoute(entity);
                    else entityNavigation.Route = new(points, grid.Revision);
                    _state.GroupRouteBuildMilliseconds += Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                }
                else
                {
                    var request = new RouteRequest(profile, goal);
                    _state._weightedRequests[requests++] = request;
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
                var key = new RouteRequest(profile, goal);
                if (!navigation.TryWeightedRoute(key, start, origin, entityMotion.Target, out var points, token)) continue;
                if (points is null) RejectRoute(entity);
                else entityNavigation.Route = new(points, grid.Revision);
            }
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
                if (IsIndividual(request, candidate.Index) && !navigation.HasWeightedField(request, candidate.Start)) eligible++;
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
