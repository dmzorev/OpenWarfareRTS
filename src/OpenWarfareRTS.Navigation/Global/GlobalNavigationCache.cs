namespace OpenWarfareRTS.Core.Navigation;

public readonly record struct GlobalGraphOptions(int MaxZoneCells = 0, int ChokepointClearance = 0,
    uint Owner = 0, string Network = "", string PortalState = "", uint AllyMask = 0)
{
    public static GlobalGraphOptions None => new();
}

/// <summary>Logical global state, including player/network and portal state (not a buildable zone portal).</summary>
public sealed record GlobalRouteState(string Name, NavigationGrid Grid, bool Current = false,
    uint Owner = 0, string Network = "", string PortalState = "", uint AllyMask = 0);

public readonly record struct GlobalRoute(bool Found, long Cost, int[] Zones, int[] Portals, WorldPosition[] Waypoints);

public readonly record struct GlobalRouteStateResult(string Name, bool Current, GlobalRoute Route);

public readonly record struct GlobalGraphKey(NavigationGrid Grid, int Revision, string Profile,
    NavigationSizeClass Size, int MaxZoneCells, int ChokepointClearance, uint Owner, string Network, string PortalState,
    uint AllyMask);

public readonly record struct GlobalRouteKey(GlobalGraphKey Graph, int Start, int Goal);

/// <summary>
/// Stable global navigation cache with LRU retention. Current states are pinned;
/// old map revisions remain available as potential AI states until evicted.
/// </summary>
public sealed class GlobalNavigationCache
{
    private sealed record GraphEntry(GlobalGraphKey Key, ZoneGraph Graph);
    private sealed record RouteEntry(GlobalRouteKey Key, GlobalRoute Route);

    private readonly int _graphCapacity;
    private readonly int _routeCapacity;
    private readonly Dictionary<GlobalGraphKey, LinkedListNode<GraphEntry>> _graphs = [];
    private readonly LinkedList<GraphEntry> _graphLru = [];
    private readonly HashSet<GlobalGraphKey> _pinned = [];
    private readonly Dictionary<GlobalRouteKey, LinkedListNode<RouteEntry>> _routes = [];
    private readonly LinkedList<RouteEntry> _routeLru = [];
    private readonly object _gate = new();

    public GlobalNavigationCache(int graphCapacity = 32, int routeCapacity = 4096)
    {
        if (graphCapacity < 1) throw new ArgumentOutOfRangeException(nameof(graphCapacity));
        if (routeCapacity < 1) throw new ArgumentOutOfRangeException(nameof(routeCapacity));
        _graphCapacity = graphCapacity; _routeCapacity = routeCapacity;
    }

    public int GraphBuilds { get; private set; }
    public int GraphHits { get; private set; }
    public int GraphEvictions { get; private set; }
    public int RouteMisses { get; private set; }
    public int RouteHits { get; private set; }
    public int RouteEvictions { get; private set; }
    public int GraphCount { get { lock (_gate) return _graphs.Count; } }
    public int RouteCount { get { lock (_gate) return _routes.Count; } }
    public int PinnedGraphCount { get { lock (_gate) return _pinned.Count; } }

    public readonly record struct GroupMember(NavigationGroupMember Member, uint Owner, Locomotor? Profile);

    public int Prewarm(NavigationMap map)
    {
        int built = 0;
        foreach (var profile in map.Planner.Profiles)
            foreach (var size in Enum.GetValues<NavigationSizeClass>())
            {
                Get(map.Grid, profile, size, GlobalGraphOptions.None);
                built++;
            }
        return built;
    }

    /// <summary>Assigns final movement goals. Intermediate route points belong to the follower.</summary>
    public static (int Index, WorldPosition Destination)[]? AssignDestinations(NavigationGrid grid, WorldPosition destination, GroupMember[] group)
    {
        var profiles = group.Select(actor => actor.Profile).OfType<Locomotor>().Distinct().ToArray();
        var destinations = group.Select(actor => (actor.Member.Index, destination)).ToArray();
        var ground = group.Select((actor, i) => (actor, i)).Where(item => item.actor.Profile is not null)
            .Select(item => item.actor.Member with { Index = item.i }).ToArray();
        if (ground.Length == 0) return destinations;
        var slots = GroupDestinations.Slots(grid, destination, ground.Length, profiles);
        if (slots is null) return null;
        GroupDestinations.Assign(ground, slots, (index, point) => destinations[index].destination = point with { Elevation = destination.Elevation });
        return destinations;
    }

    public GlobalWalkingRoute? PlanWalking(NavigationMap map, Locomotor profile, WorldPosition from, WorldPosition destination,
        CancellationToken token = default) => map.Walking.Plan(this, profile, from, destination, token);

    public (int Index, WorldPosition[] Points)[]? PlanGroup(NavigationGrid grid, WorldPosition destination, GroupMember[] group,
        string portalState, Func<uint, int, TransitPortalLink[]> transitLinks)
    {
        var profiles = group.Select(actor => actor.Profile).OfType<Locomotor>().Distinct().ToArray();
        var assignment = new Dictionary<int, WorldPosition>();
        if (profiles.Length != 0)
        {
            var slots = GroupDestinations.Slots(grid, destination, group.Length, profiles);
            if (slots is null) return null;
            GroupDestinations.Assign(group.Select(actor => actor.Member).ToArray(), slots, (index, point) => assignment[index] = point);
        }

        int goal = grid.CellAt(destination);
        var plan = new (int Index, WorldPosition[] Points)[group.Length];
        for (int i = 0; i < group.Length; i++)
        {
            var (member, owner, profile) = group[i];
            if (profile is null)
            {
                plan[i] = (member.Index, [destination]);
                continue;
            }
            var route = Query(grid, profile, NavigationSizeClass.Cell, grid.CellAt(member.Position), goal,
                new(Owner: owner, PortalState: portalState), transitPortals: transitLinks(owner, member.UnitType));
            if (!route.Found) return null;
            var points = new List<WorldPosition>();
            foreach (var point in route.Waypoints)
                if (point != member.Position && point != destination) points.Add(point);
            points.Add(assignment[member.Index]);
            plan[i] = (member.Index, points.ToArray());
        }
        return plan;
    }

    public ZoneGraph Get(NavigationGrid grid, Locomotor profile, NavigationSizeClass size,
        GlobalGraphOptions options = default, bool current = false,
        IEnumerable<TransitPortalLink>? transitPortals = null, CancellationToken token = default)
    {
        var key = Key(grid, profile, size, options);
        lock (_gate)
        {
            if (_graphs.TryGetValue(key, out var cached))
            {
                GraphHits++;
                Touch(cached);
                if (current) _pinned.Add(key);
                return cached.Value.Graph;
            }
        }
        var built = ZoneGraph.Build(grid, profile, size, options.MaxZoneCells, options.ChokepointClearance,
            transitPortals, options.Owner, options.AllyMask, token);
        lock (_gate)
        {
            if (_graphs.TryGetValue(key, out var cached))
            {
                GraphHits++;
                Touch(cached);
                if (current) _pinned.Add(key);
                return cached.Value.Graph;
            }
            var node = _graphLru.AddFirst(new GraphEntry(key, built));
            _graphs.Add(key, node);
            GraphBuilds++;
            if (current) _pinned.Add(key);
            TrimGraphs();
            return built;
        }
    }

    public GlobalRoute Query(NavigationGrid grid, Locomotor profile, NavigationSizeClass size, int start, int goal,
        GlobalGraphOptions options = default, bool current = false,
        IEnumerable<TransitPortalLink>? transitPortals = null)
    {
        var graph = Get(grid, profile, size, options, current, transitPortals);
        var graphKey = Key(grid, profile, size, options);
        var key = new GlobalRouteKey(graphKey, start, goal);
        lock (_gate)
        {
            if (_routes.TryGetValue(key, out var cached))
            {
                RouteHits++;
                Touch(cached);
                return cached.Value.Route;
            }
        }
        bool found = graph.TryRoute(start, goal, out long cost, out int[] zones, out int[] portals);
        var route = new GlobalRoute(found, found ? cost : long.MaxValue, zones, portals,
            found ? graph.Waypoints(start, goal, portals) : []);
        lock (_gate)
        {
            if (_routes.TryGetValue(key, out var cached))
            {
                RouteHits++;
                Touch(cached);
                return cached.Value.Route;
            }
            var node = _routeLru.AddFirst(new RouteEntry(key, route));
            _routes.Add(key, node);
            RouteMisses++;
            TrimRoutes();
            return route;
        }
    }

    public GlobalRouteStateResult QueryState(GlobalRouteState state, Locomotor profile, NavigationSizeClass size,
        int start, int goal, GlobalGraphOptions options = default,
        IEnumerable<TransitPortalLink>? transitPortals = null)
    {
        var stateOptions = options with { Owner = state.Owner, Network = state.Network, PortalState = state.PortalState, AllyMask = state.AllyMask };
        return new(state.Name, state.Current, Query(state.Grid, profile, size, start, goal, stateOptions, state.Current, transitPortals));
    }

    /// <summary>AI can evaluate current and potential states together; the player path uses only Current.</summary>
    public GlobalRouteStateResult[] QueryStates(IEnumerable<GlobalRouteState> states, Locomotor profile,
        NavigationSizeClass size, int start, int goal, GlobalGraphOptions options = default) =>
        states.Select(state => QueryState(state, profile, size, start, goal, options)).ToArray();

    public void Prewarm(IEnumerable<GlobalRouteState> states, Locomotor profile, NavigationSizeClass size,
        GlobalGraphOptions options = default)
    {
        foreach (var state in states) Get(state.Grid, profile, size, options, state.Current);
    }

    public bool Unpin(NavigationGrid grid, Locomotor profile, NavigationSizeClass size,
        GlobalGraphOptions options = default)
    {
        lock (_gate) return _pinned.Remove(Key(grid, profile, size, options));
    }

    public void ResetStats()
    {
        lock (_gate)
        {
            GraphBuilds = GraphHits = GraphEvictions = RouteMisses = RouteHits = RouteEvictions = 0;
        }
    }

    private void Touch(LinkedListNode<GraphEntry> node)
    {
        if (node.List == _graphLru) _graphLru.Remove(node);
        _graphLru.AddFirst(node);
    }

    private void Touch(LinkedListNode<RouteEntry> node)
    {
        if (node.List == _routeLru) _routeLru.Remove(node);
        _routeLru.AddFirst(node);
    }

    private void TrimGraphs()
    {
        while (_graphs.Count > _graphCapacity)
        {
            var victim = _graphLru.Last;
            while (victim is not null && _pinned.Contains(victim.Value.Key)) victim = victim.Previous;
            if (victim is null) return;
            _graphLru.Remove(victim);
            _graphs.Remove(victim.Value.Key);
            GraphEvictions++;
            foreach (var route in _routes.Where(pair => pair.Key.Graph == victim.Value.Key).Select(pair => pair.Key).ToArray())
            {
                if (!_routes.TryGetValue(route, out var node)) continue;
                _routes.Remove(route); _routeLru.Remove(node); RouteEvictions++;
            }
        }
    }

    private void TrimRoutes()
    {
        while (_routes.Count > _routeCapacity)
        {
            var victim = _routeLru.Last;
            if (victim is null) return;
            _routeLru.Remove(victim); _routes.Remove(victim.Value.Key); RouteEvictions++;
        }
    }

    private static GlobalGraphKey Key(NavigationGrid grid, Locomotor profile, NavigationSizeClass size,
        GlobalGraphOptions options) =>
        new(grid, grid.Revision, ProfileKey(profile), size, options.MaxZoneCells, options.ChokepointClearance,
            options.Owner, options.Network ?? "", options.PortalState ?? "", options.AllyMask);

    private static string ProfileKey(Locomotor profile) =>
        $"{profile.NavigationKey}:{profile.MaximumSlope}:{profile.MaximumStep}:{profile.MaximumDepth}:" +
        string.Join(',', profile.Rules.Select(rule => $"{rule.Traverse}:{rule.CanStop}:{rule.Speed}:{rule.Cost}"));
}
