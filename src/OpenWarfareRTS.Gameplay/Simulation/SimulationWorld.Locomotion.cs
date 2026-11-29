using OpenWarfareRTS.Core.Simulation;
using System.Diagnostics;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int MinimumCorridorDistance = 32 * WorldPosition.UnitsPerCell;
    private RouteRequest[] _weightedRequests = [];
    private Dictionary<RouteRequest, (int Index, int Start)>? _corridorCandidates;
    private Dictionary<(int Profile, WorldPosition Target), int>? _corridorActiveTargets;
    internal TerrainRoutePlanner? NavigationDiagnostics => _navigation;

    internal bool TryReadNavigationProgress(EntityId id, out WorldPosition position, out WorldPosition target, out bool moving)
    {
        if (TryGetEntity(id, out var actor))
        {
            position = actor.Get<SpatialState>().Position;
            ref var motion = ref actor.Get<MotionState>();
            target = motion.Target;
            moving = motion.Moving;
            return true;
        }
        position = target = default;
        moving = false;
        return false;
    }

    private DestinationResolver Resolver(int unitType) => _navigation!.Resolver(unitType, _types[unitType].Locomotor);

    private Locomotor? PhysicalProfile(int index) => _navigation?.UsesWeightedRoutes != true ? null : _types[_entityHandles[index].Get<EntityIdentity>().Type].Locomotor;
    private bool ClearTerrain(int index, WorldPosition from, WorldPosition to) =>
        ClearTerrain(_types[_entityHandles[index].Get<EntityIdentity>().Type], from, to, RoutePlanner(_entityHandles[index]).Grid);
    private bool ClearTerrain(UnitDefinition type, WorldPosition from, WorldPosition to, NavigationGrid? grid = null) =>
        TerrainGeometry.Clear(grid ?? GroundGrid(from), from, to, type.Body, _navigation!.UsesWeightedRoutes ? type.Locomotor : null) &&
        _construction?.SiteMovementClear(from, to, type.Body) != false;
    private bool StopAllowed(int unitType, WorldPosition position) =>
        _types[unitType].Flight is not null || _construction?.SiteStopClear(position, _types[unitType].Body) != false &&
        (_navigation is null ? _types[unitType].Locomotor.Rules[0].CanStop :
            TerrainGeometry.CanStop(GroundGrid(position), position, _types[unitType].Body, _types[unitType].Locomotor));

    private WorldPosition GroundPosition(WorldPosition point, int fallback, NavigationGrid? grid = null)
    {
        grid ??= _navigation is null ? null : GroundGrid(point);
        return point with { Elevation = grid?.HasSurface == true ? grid.SurfaceElevationAt(point) : fallback };
    }

    private WorldPosition TerrainStep(WorldPosition position, ref MotionState motion, UnitDefinition type, WorldPosition target, NavigationGrid grid)
    {
        if (!_navigation!.UsesWeightedRoutes) return StepTowards(position, target);
        int factor = type.Locomotor.At(grid, position).Speed;
        int budget = SpeedPerTick * factor + motion.MovementRemainder;
        motion.MovementRemainder = budget % 1024;
        var result = budget < 1024 ? position : StepTowards(position, target, budget / 1024);
        return grid.HasSurface ? result with { Elevation = grid.SurfaceElevationAt(result) } : result;
    }

    private void PrepareWeightedRoutes(TerrainRoutePlanner navigation, CancellationToken token)
    {
        var grid = navigation.Grid;
        var candidates = navigation.UsesCoarseCorridors ? _corridorCandidates ??= [] : null;
        var activeTargets = candidates is null ? null : _corridorActiveTargets ??= [];
        candidates?.Clear();
        activeTargets?.Clear();
        if (_weightedRequests.Length < Count) Array.Resize(ref _weightedRequests, _entityHandles.Length);
        int requests = 0;
        for (int order = 0; order < Count; order++)
        {
            token.ThrowIfCancellationRequested();
            int i = _movementOrder[order]; ref var entity = ref _entityHandles[i];
            ref var entitySpatial = ref entity.Get<SpatialState>();
            var entityIdentity = entity.Get<EntityIdentity>();
            ref var entityMotion = ref entity.Get<MotionState>();
            ref var entityNavigation = ref entity.Get<NavigationAgentState>();
            if (_underpassNavigation is not null && RoutePlanner(entity) != navigation) continue;
            if (!entityMotion.Moving || entityNavigation.YieldFor.Value != 0) continue;
            if (activeTargets is not null && !entityNavigation.GroupMember)
            {
                var key = (navigation.Profile(entityIdentity.Type), entityMotion.Target);
                activeTargets[key] = activeTargets.GetValueOrDefault(key) + 1;
            }
            if (entityNavigation.Route is { } old && old.Revision == grid.Revision) continue;
            int profile = navigation.Profile(entityIdentity.Type);
            var resolver = navigation.Resolver(entityIdentity.Type, _types[entityIdentity.Type].Locomotor);
            if (!StopAllowed(entityIdentity.Type, entityMotion.Target)) { RejectRoute(ref entity); continue; }
            var locomotor = _types[entityIdentity.Type].Locomotor;
            long dx = (long)entityMotion.Target.X - entitySpatial.Position.X, dy = (long)entityMotion.Target.Y - entitySpatial.Position.Y;
            long length = (long)SquareRoot((ulong)(dx * dx + dy * dy)); if (length * length < dx * dx + dy * dy) length++;
            int cheapest = locomotor.MinimumCost;
            if (ClearTerrain(i, entitySpatial.Position, entityMotion.Target) &&
                TerrainCost.Segment(grid, locomotor, entitySpatial.Position, entityMotion.Target) <= length * cheapest * 2)
            { entityNavigation.Route = new([entityMotion.Target], grid.Revision); continue; }
            // An exact clear segment proves reachability without constructing a full-map clearance mask.
            int start = resolver.NodeAt(entitySpatial.Position, token), goal = resolver.NodeAt(entityMotion.Target, token);
            if (start < 0 || goal < 0 || !navigation.CanReach(profile, start, goal, token))
            { RejectRoute(ref entity); continue; }
            if (entityNavigation.GroupMember)
            {
                long before = Stopwatch.GetTimestamp();
                var points = navigation.WeightedGroupRoute(profile, resolver, locomotor, start, goal, entityMotion.Target, token);
                if (points is null) RejectRoute(ref entity);
                else entityNavigation.Route = new(points, grid.Revision);
                GroupRouteBuildMilliseconds += Stopwatch.GetElapsedTime(before).TotalMilliseconds;
            }
            else
            {
                var request = new RouteRequest(profile, goal);
                _weightedRequests[requests++] = request;
                if (candidates is not null &&
                    !candidates.TryAdd(request, (length >= MinimumCorridorDistance ? i : -1, start)))
                    candidates[request] = (-1, 0);
            }
        }
        if (candidates is { Count: > 0 }) PrepareWithCorridors(navigation, requests, candidates, activeTargets!, token);
        else navigation.PrepareWeighted(_weightedRequests.AsSpan(0, requests), token);
        for (int i = 0; i < Count; i++)
        {
            token.ThrowIfCancellationRequested(); ref var entity = ref _entityHandles[i];
            var entityIdentity = entity.Get<EntityIdentity>();
            ref var entityMotion = ref entity.Get<MotionState>();
            ref var entityNavigation = ref entity.Get<NavigationAgentState>();
            if (_underpassNavigation is not null && RoutePlanner(entity) != navigation) continue;
            if (!entityMotion.Moving || entityNavigation.GroupMember || entityNavigation.YieldFor.Value != 0 ||
                entityNavigation.Route is { } old && old.Revision == grid.Revision) continue;
            int profile = navigation.Profile(entityIdentity.Type);
            var resolver = navigation.Resolver(entityIdentity.Type, _types[entityIdentity.Type].Locomotor);
            var origin = entity.Get<SpatialState>().Position;
            int goal = resolver.NodeAt(entityMotion.Target, token), start = resolver.NodeAt(origin, token);
            if (goal < 0 || start < 0) { RejectRoute(ref entity); continue; }
            var key = new RouteRequest(profile, goal);
            if (!navigation.TryWeightedRoute(key, start, origin, entityMotion.Target, out var points, token)) continue;
            if (points is null) RejectRoute(ref entity);
            else entityNavigation.Route = new(points, grid.Revision);
        }
    }

    private void PrepareWithCorridors(TerrainRoutePlanner navigation, int requests,
        Dictionary<RouteRequest, (int Index, int Start)> candidates,
        Dictionary<(int Profile, WorldPosition Target), int> activeTargets, CancellationToken token)
    {
        int eligible = 0, attempted = 0;
        foreach (var (request, candidate) in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (IsIndividual(request, candidate.Index) && !navigation.HasWeightedField(request, candidate.Start)) eligible++;
        }
        navigation.PrepareWeighted(_weightedRequests.AsSpan(0, requests), token, eligible == 0 ? null : TryCorridor);
        navigation.CorridorWaits += eligible - attempted;

        bool IsIndividual(RouteRequest request, int index) => index >= 0 &&
            activeTargets[(request.Profile, _entityHandles[index].Get<MotionState>().Target)] == 1;

        bool TryCorridor(RouteRequest request)
        {
            token.ThrowIfCancellationRequested();
            if (!candidates.TryGetValue(request, out var candidate) || !IsIndividual(request, candidate.Index)) return false;
            attempted++;
            var actor = _entityHandles[candidate.Index];
            var points = navigation.TryCorridor(request, candidate.Start, actor.Get<SpatialState>().Position,
                actor.Get<MotionState>().Target, token);
            if (points is null) return false;
            actor.Get<NavigationAgentState>().Route = new(points, navigation.Grid.Revision);
            return true;
        }
    }
}
