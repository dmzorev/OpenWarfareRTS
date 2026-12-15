using System.Runtime.InteropServices;

namespace OpenWarfareRTS.Core.Navigation.Routing;

internal readonly record struct WeightedRouteSample(RouteGeometry Geometry, int Start, int Goal,
    WorldPosition Origin, WorldPosition Target, long FieldCost, long PathTicks);

// Global terrain routes. The world owns targets, route cursors and physical movement.
internal sealed partial class TerrainRoutePlanner
{
    private readonly IGridPathfinder _pointPaths;
    private readonly WeightedNavigator? _weighted;
    private CoarseCorridorSearch? _corridorSearch;
    private readonly int[] _profileIndices = [];
    private DestinationResolver? _plainResolver;
    private SharedRouteTree? _groupTree;
    private readonly Dictionary<int, SharedRouteTree> _weightedTrees = new();
    private int _groupRoot;
    private const int AnchoredTreeCapacity = 8;
    private const int AnchoredTreeBuildsPerTick = 4;
    private readonly Dictionary<(int Profile, int Root), SharedRouteTree> _anchoredTrees = [];
    private readonly Queue<(int Profile, int Root)> _anchoredTreeOrder = [];
    internal bool HasAnchoredGroups => _anchoredTreeOrder.Count != 0;

    internal NavigationGrid Grid { get; private set; }
    internal bool UsesWeightedRoutes => _weighted is not null;
    internal ReadOnlySpan<Locomotor> Profiles => _profiles;
    private readonly Locomotor[] _profiles;
    internal int BuiltFields => _weighted?.Builds ?? _pointPaths.LastBuildCount;
    internal int VisitedCells => _weighted?.Visited ?? _pointPaths.LastVisitedCells;
    internal double BuildMilliseconds => _weighted?.Milliseconds ?? _pointPaths.LastBuildMilliseconds;
    internal IEnumerable<DestinationResolver> Resolvers => _weighted?.Resolvers ?? [];
    internal long RetainedFieldBytes => _weighted?.RetainedFieldBytes ?? 0;
    internal Action<WeightedRouteSample>? ObserveWeightedRoute { get; set; }
    internal bool UsesCoarseCorridors { get; }
    internal int CorridorRoutes { get; private set; }
    internal int CorridorFieldFallbacks { get; private set; }
    internal int CorridorWaits { get; set; }
    internal int GroupBuilds { get; private set; }
    internal int GroupVisitedCells { get; private set; }

    internal TerrainRoutePlanner(NavigationGrid grid, NavigationProfiles profiles, int workers, int budget, int cache, bool reverse,
        Func<IGridPathfinder>? customPathfinder, bool coarseCorridors = false)
    {
        Grid = grid;
        _profiles = profiles.Profiles.ToArray();
        _profileIndices = profiles.ProfileByType.ToArray();
        if (profiles.UseWeighted)
        {
            _weighted = new(grid, _profiles, workers, budget, cache, reverse, profiles.UseClearance);
            if (coarseCorridors && profiles.UseClearance)
            {
                _weighted.UseAddressedPreparation();
                UsesCoarseCorridors = grid.CellSize > RouteGeometry.ExactStep;
            }
        }
        if (_weighted is not null && customPathfinder is not null)
            throw new ArgumentException("A registered grid pathfinder requires unweighted point navigation.", nameof(customPathfinder));
        _pointPaths = customPathfinder?.Invoke() ?? new GridNavigator(grid, workers, budget, cache, reverse);
        if (!ReferenceEquals(_pointPaths.Grid, grid))
            throw new ArgumentException("A registered grid pathfinder must start with the world's navigation grid.", nameof(customPathfinder));
    }

    internal void SetGrid(NavigationGrid grid)
    {
        _pointPaths.SetGrid(grid);
        if (!ReferenceEquals(_pointPaths.Grid, grid))
            throw new InvalidOperationException("The grid pathfinder did not adopt the new grid revision.");
        _weighted?.SetGrid(grid);
        Grid = grid;
        _plainResolver = null;
        ResetGroup(_groupRoot);
        _anchoredTrees.Clear();
        _anchoredTreeOrder.Clear();
    }

    internal int Profile(int unitType) => _profileIndices[unitType];
    internal void UseAddressedPreparation() => _weighted!.UseAddressedPreparation();

    internal DestinationResolver Resolver(int unitType, Locomotor locomotor) => _weighted is not null
        ? _weighted.Resolver(Profile(unitType))
        : _plainResolver ??= new(Grid, locomotor);

    internal void PreparePoints(ReadOnlySpan<int> goals, CancellationToken token) => _pointPaths.Prepare(goals, token);

    // False means the field is pending. A null result from a ready field means unreachable.
    internal bool TryPointRoute(int start, int goal, WorldPosition target, out WorldPosition[]? points, CancellationToken token)
    {
        points = null;
        if (!_pointPaths.TryDistance(goal, start, out int distance)) return false;
        if (distance < 0) return true;
        if (distance >= Grid.CellCount) throw new InvalidOperationException("Invalid terrain distance.");
        var turns = new List<int> { start };
        int cell = start, lastDirection = 0;
        while (cell != goal)
        {
            if ((distance & 1023) == 0) token.ThrowIfCancellationRequested();
            int next = -1;
            for (int direction = 0; direction < 4; direction++)
            {
                int neighbor = GridNeighbors.Neighbor(Grid, cell, direction);
                if (neighbor >= 0 && _pointPaths.TryDistance(goal, neighbor, out int value) && value == distance - 1 &&
                    (next < 0 || neighbor < next)) next = neighbor;
            }
            if (next < 0 || distance <= 0) throw new InvalidOperationException("Terrain distance field has no descending edge.");
            int step = next - cell;
            if (cell != start && step != lastDirection) turns.Add(cell);
            cell = next;
            lastDirection = step;
            distance--;
        }
        if (distance != 0) throw new InvalidOperationException("Terrain distance at the goal must be zero.");
        turns.Add(goal);
        points = PointRoute(CollectionsMarshal.AsSpan(turns), target);
        return true;
    }

    internal void PrepareWeighted(ReadOnlySpan<RouteRequest> requests, CancellationToken token, Func<RouteRequest, bool>? tryCorridor = null) =>
        _weighted!.Prepare(requests, token, tryCorridor);

    internal WorldPosition[]? ShortWeightedRoute(DestinationResolver resolver, WorldPosition origin, WorldPosition target)
    {
        var geometry = resolver.Geometry;
        if (!geometry.Exact) return null;
        int start = geometry.NearestSampleIfClear(origin), goal = geometry.NearestSampleIfClear(target);
        if (start < 0 || goal < 0) return null;
        if (start == goal) return [target];

        int width = geometry.Nodes.Width, delta = Math.Abs(start - goal);
        if (delta != width && (delta != 1 || start / width != goal / width)) return null;
        if (!TerrainGeometry.Clear(Grid, geometry.Point(Math.Min(start, goal)), geometry.Point(Math.Max(start, goal)),
            resolver.Profile.Body, resolver.Profile)) return null;

        // Any route around a cardinal edge needs at least three edges. Require a strict win to preserve path ties.
        long cost = geometry.Cost(start, goal);
        if (cost >= 6L * geometry.Nodes.CellSize * resolver.Profile.MinimumCost ||
            cost != geometry.Cost(goal, start)) return null;
        return [geometry.Point(start) with { Elevation = target.Elevation }, target];
    }

    internal bool CanReach(int profile, int start, int goal, CancellationToken token) => _weighted!.CanReach(profile, start, goal, token);

    internal bool HasWeightedField(RouteRequest request, int start) => _weighted!.TryCost(request, start, out _);

    internal WorldPosition[]? TryCorridor(RouteRequest request, int start, WorldPosition origin, WorldPosition target,
        CancellationToken token)
    {
        var geometry = _weighted!.Geometry(request.Profile);
        _corridorSearch ??= new(geometry.Nodes.CellCount, Grid.CellCount);
        var points = _corridorSearch.Find(geometry, start, request.Goal, origin, target, token);
        if (points is null) CorridorFieldFallbacks++;
        else CorridorRoutes++;
        return points;
    }

    internal bool TryWeightedRoute(RouteRequest request, int start, WorldPosition origin, WorldPosition target,
        out WorldPosition[]? points, CancellationToken token)
    {
        points = null;
        if (!_weighted!.TryCost(request, start, out long cost)) return false;
        var observe = ObserveWeightedRoute;
        long started = observe is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        if (cost != long.MaxValue) points = WeightedRoute(request.Profile, _weighted.Path(request, start, token), target);
        if (observe is not null)
            observe(new(_weighted.Geometry(request.Profile), start, request.Goal, origin, target, cost,
                System.Diagnostics.Stopwatch.GetTimestamp() - started));
        return true;
    }

    internal void ResetGroup(int root)
    {
        _groupRoot = root;
        _groupTree = null;
        _weightedTrees.Clear();
    }

    internal void ResetGroupMetrics() => GroupBuilds = GroupVisitedCells = 0;

    internal WorldPosition[]? GroupRoute(int start, int goal, WorldPosition target, CancellationToken token)
    {
        if (_groupTree is null)
        {
            _groupTree = new(Grid, _groupRoot, token);
            GroupBuilds++;
            GroupVisitedCells += _groupTree.VisitedCells;
        }
        var turns = _groupTree.Route(start, goal, token);
        return turns is null ? null : PointRoute(turns, target);
    }

    internal WorldPosition[]? WeightedGroupRoute(int profile, DestinationResolver resolver, Locomotor locomotor,
        int start, int goal, WorldPosition target, CancellationToken token)
    {
        if (!_weightedTrees.TryGetValue(profile, out var tree))
        {
            int root = resolver.NodeAt(Grid.Center(_groupRoot), token);
            tree = new(Grid, root >= 0 ? root : start, token, locomotor, _weighted!.Geometry(profile));
            _weightedTrees.Add(profile, tree);
            GroupBuilds++;
            GroupVisitedCells += tree.VisitedCells;
        }
        var turns = tree.Route(start, goal, token);
        return turns is null ? null : WeightedRoute(profile, turns, target);
    }

    // A leg is rooted at its own formation destination on this grid revision.
    // Profile and root can also be reused by distinct cohorts headed to the same area.
    internal bool TryAnchoredRoute(int unitType, Locomotor locomotor, WorldPosition anchor, int start, int goal,
        WorldPosition target, bool build, out WorldPosition[]? points, CancellationToken token)
    {
        points = null;
        int profile = UsesWeightedRoutes ? Profile(unitType) : -1;
        int root = UsesWeightedRoutes ? Resolver(unitType, locomotor).NodeAt(anchor, token) : Grid.CellAt(anchor);
        if (root < 0 || (UsesWeightedRoutes ? !CanReach(profile, root, goal, token) : Grid.IsBlocked(root))) root = goal;
        var key = (profile, root);
        if (!_anchoredTrees.TryGetValue(key, out var tree))
        {
            if (!build || GroupBuilds >= AnchoredTreeBuildsPerTick) return false;
            tree = AddAnchoredTree(key, token);
            GroupBuilds++;
            GroupVisitedCells += tree.VisitedCells;
        }
        var turns = tree.Route(start, goal, token);
        if (turns is not null) points = UsesWeightedRoutes ? WeightedRoute(profile, turns, target) : PointRoute(turns, target);
        return true;
    }

    private SharedRouteTree AddAnchoredTree((int Profile, int Root) key, CancellationToken token)
    {
        var tree = key.Profile < 0 ? new SharedRouteTree(Grid, key.Root, token) :
            new SharedRouteTree(Grid, key.Root, token, _weighted!.ProfileAt(key.Profile), _weighted.Geometry(key.Profile));
        if (_anchoredTreeOrder.Count == AnchoredTreeCapacity)
            _anchoredTrees.Remove(_anchoredTreeOrder.Dequeue());
        _anchoredTrees.Add(key, tree);
        _anchoredTreeOrder.Enqueue(key);
        return tree;
    }

    private WorldPosition[] PointRoute(ReadOnlySpan<int> cells, WorldPosition target)
    {
        var points = new WorldPosition[Math.Max(1, cells.Length)];
        for (int i = 0; i < points.Length - 1; i++) points[i] = Grid.Center(cells[i], target.Elevation);
        points[^1] = target;
        return points;
    }

    private WorldPosition[] WeightedRoute(int profile, int[] cells, WorldPosition target)
    {
        var geometry = _weighted!.Geometry(profile);
        var points = new WorldPosition[Math.Max(1, cells.Length)];
        for (int i = 0; i < points.Length - 1; i++) points[i] = geometry.Point(cells[i]) with { Elevation = target.Elevation };
        points[^1] = target;
        return points;
    }

    internal void WriteState(BinaryWriter writer)
    {
        _pointPaths.WriteState(writer);
        writer.Write(UsesWeightedRoutes);
        _weighted?.WriteState(writer);
    }

    internal void WriteGroupState(BinaryWriter writer)
    {
        writer.Write(_groupRoot);
        writer.Write(_groupTree?.Grid.Revision ?? -1);
        writer.Write(_weightedTrees.Count);
        foreach (var pair in _weightedTrees.OrderBy(p => p.Key))
        {
            writer.Write(pair.Key);
            writer.Write(pair.Value.Grid.Revision);
        }
        if (HasAnchoredGroups)
        {
            writer.Write(-42);
            writer.Write(_anchoredTreeOrder.Count);
            foreach (var (profile, root) in _anchoredTreeOrder) { writer.Write(profile); writer.Write(root); }
        }
    }
}
