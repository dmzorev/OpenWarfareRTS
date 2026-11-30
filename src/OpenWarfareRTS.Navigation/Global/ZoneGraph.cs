namespace OpenWarfareRTS.Core.Navigation;

/// <summary>L1 prototype: terrain zones, portals and exact intra-zone portal costs for one profile/size class.</summary>
public sealed class ZoneGraph
{
    public sealed class Zone
    {
        public int Id { get; }
        public byte Terrain { get; }
        public bool IsGate { get; }
        public List<int> Cells { get; } = [];
        public List<int> Portals { get; } = [];
        internal Zone(int id, byte terrain, bool isGate) { Id = id; Terrain = terrain; IsGate = isGate; }
    }

    public sealed class Portal
    {
        public int Id { get; }
        public int ZoneA { get; }
        public int ZoneB { get; }
        public int CellA { get; }
        public int CellB { get; }
        public int Width { get; }
        public bool Vertical { get; }
        internal Portal(int id, int zoneA, int zoneB, int cellA, int cellB, int width, bool vertical)
        { Id = id; ZoneA = zoneA; ZoneB = zoneB; CellA = cellA; CellB = cellB; Width = width; Vertical = vertical; }
    }

    private readonly bool[] _open;
    private readonly int[] _cellZone;
    private readonly long[,]?[] _portalCosts;
    private readonly Dictionary<(int Zone, int Portal), int> _portalIndex = [];
    private readonly Dictionary<(int Entry, int Exit), (long Cost, int[] Portals)> _middleRoutes = [];
    private readonly Dictionary<(int Start, int Goal), (int Entry, int Exit)> _zoneMiddles = [];
    private readonly List<TransitPortalLink> _transitPortals = [];
    public NavigationGrid Grid { get; }
    public Locomotor Profile { get; }
    public NavigationSizeClass SizeClass { get; }
    public int MaxZoneCells { get; }
    public int ChokepointClearance { get; }
    public IReadOnlyList<Zone> Zones => _zones;
    public IReadOnlyList<Portal> Portals => _portals;
    public int OpenCells { get; private set; }
    public int ZoneCount => _zones.Count;
    public int PortalCount => _portals.Count;
    public int MiddleHits { get; private set; }
    public int MiddleMisses { get; private set; }
    public int MiddleRouteHits { get; private set; }
    public int TransitHits { get; private set; }
    public int TransitAttempts { get; private set; }
    public long LastTransitCost { get; private set; } = long.MaxValue;
    public int LastTransitUsed { get; private set; }
    public IReadOnlyList<TransitPortalLink> TransitPortals => _transitPortals;
    public double BuildMilliseconds { get; private set; }
    public long BuildAllocatedBytes { get; private set; }
    private readonly List<Zone> _zones = [];
    private readonly List<Portal> _portals = [];

    private ZoneGraph(NavigationGrid grid, Locomotor profile, NavigationSizeClass sizeClass, int maxZoneCells, int chokepointClearance)
    {
        Grid = grid; Profile = profile; SizeClass = sizeClass; MaxZoneCells = maxZoneCells; ChokepointClearance = chokepointClearance;
        _open = new bool[grid.CellCount]; _cellZone = new int[grid.CellCount];
        Array.Fill(_cellZone, -1);
        _portalCosts = new long[,]?[grid.CellCount];
    }

    public static ZoneGraph Build(NavigationGrid grid, Locomotor baseProfile, NavigationSizeClass sizeClass,
        int maxZoneCells = 0, int chokepointClearance = 0, IEnumerable<TransitPortalLink>? transitPortals = null,
        uint owner = 0, uint allyMask = 0, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(baseProfile);
        if (maxZoneCells < 0) throw new ArgumentOutOfRangeException(nameof(maxZoneCells));
        if (chokepointClearance < 0) throw new ArgumentOutOfRangeException(nameof(chokepointClearance));
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        var profile = baseProfile.WithBody(NavigationSizes.Body(sizeClass));
        var result = new ZoneGraph(grid, profile, sizeClass, maxZoneCells, chokepointClearance);
        if (transitPortals is not null)
            foreach (var link in transitPortals)
            {
                bool allowed = link.Owner == 0 || owner == 0 && allyMask == 0 ||
                    allyMask != 0 && link.Owner <= 32 && (allyMask & (1u << (int)(link.Owner - 1))) != 0 ||
                    allyMask == 0 && link.Owner == owner;
                if (!link.Open || !allowed) continue;
                if ((uint)link.EntryCell >= (uint)grid.CellCount || (uint)link.ExitCell >= (uint)grid.CellCount ||
                    link.Cost <= 0) continue;
                result._transitPortals.Add(link with { Network = link.Network ?? "" });
            }
        result.BuildZones(token);
        result.BuildPortals(token);
        result.BuildPortalCosts(token);
        result.BuildMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        result.BuildAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        return result;
    }

    public int ZoneAt(int cell) => (uint)cell < (uint)_cellZone.Length ? _cellZone[cell] : -1;
    public bool IsOpen(int cell) => (uint)cell < (uint)_open.Length && _open[cell];

    /// <summary>Exact cell-center cost for the same profile/size class; used as the L1 oracle.</summary>
    public long ExactCost(int start, int goal)
    {
        if (!IsOpen(start) || !IsOpen(goal)) return long.MaxValue;
        var distances = DijkstraCells(start, -1);
        return distances[goal];
    }

    public bool TryRoute(int start, int goal, out long cost, out int[] zones, out int[] portals)
    {
        bool found = TryRouteBase(start, goal, out cost, out zones, out portals);
        if (_transitPortals.Count == 0) return found;
        TransitAttempts++;
        if (!TryTransitRoute(start, goal, out long transitCost, out int used)) { LastTransitCost = long.MaxValue; LastTransitUsed = 0; return found; }
        LastTransitCost = transitCost; LastTransitUsed = used;
        if (found && transitCost >= cost) return true;
        cost = transitCost; zones = []; portals = []; TransitHits += used;
        return true;
    }

    /// <summary>Dijkstra over ground segments and directed transit links; supports chained portals.</summary>
    private bool TryTransitRoute(int start, int goal, out long cost, out int used)
    {
        cost = long.MaxValue; used = 0;
        var cells = new List<int> { start, goal };
        foreach (var link in _transitPortals) { if (!cells.Contains(link.EntryCell)) cells.Add(link.EntryCell); if (!cells.Contains(link.ExitCell)) cells.Add(link.ExitCell); }
        int count = cells.Count, source = cells.IndexOf(start), target = cells.IndexOf(goal);
        var distances = new long[count]; Array.Fill(distances, long.MaxValue);
        var links = new int[count]; Array.Fill(links, -1);
        var parent = new int[count]; Array.Fill(parent, -1);
        var queue = new PriorityQueue<int, (long Cost, int Node)>();
        distances[source] = 0; queue.Enqueue(source, (0, source));
        while (queue.TryDequeue(out int node, out var priority))
        {
            if (priority.Cost != distances[node]) continue;
            for (int next = 0; next < count; next++)
            {
                if (next == node || !TryRouteBase(cells[node], cells[next], out long baseCost, out _, out _)) continue;
                Relax(node, next, baseCost, -1);
            }
            for (int i = 0; i < _transitPortals.Count; i++)
            {
                var link = _transitPortals[i];
                if (cells[node] != link.EntryCell) continue;
                int next = cells.IndexOf(link.ExitCell);
                if (next >= 0) Relax(node, next, link.Cost, i);
            }
        }
        if (distances[target] == long.MaxValue) return false;
        cost = distances[target];
        for (int node = target; node != source; node = parent[node]) if (links[node] >= 0) used++;
        return true;

        void Relax(int from, int next, long edge, int link)
        {
            long value = distances[from] + edge;
            if (value >= distances[next]) return;
            distances[next] = value; parent[next] = from;
            if (link >= 0) links[next] = link;
            queue.Enqueue(next, (value, next));
        }
    }

    internal bool TryGroundCrossings(int start, int goal, out List<(WorldPosition Entry, WorldPosition Exit)> crossings,
        CancellationToken token)
    {
        crossings = [];
        if (!IsOpen(start) || !IsOpen(goal)) return false;
        if (ZoneAt(start) == ZoneAt(goal)) return true;
        return TryRouteBase(start, goal, out _, out _, out _, crossings, token);
    }

    private bool TryRouteBase(int start, int goal, out long cost, out int[] zones, out int[] portals,
        List<(WorldPosition Entry, WorldPosition Exit)>? crossings = null, CancellationToken token = default)
    {
        cost = long.MaxValue; zones = []; portals = [];
        if (!IsOpen(start) || !IsOpen(goal)) return false;
        int zoneS = _cellZone[start], zoneG = _cellZone[goal];
        if (zoneS < 0 || zoneG < 0) return false;
        if (zoneS == zoneG)
        {
            var same = DijkstraCells(start, zoneS);
            cost = same[goal];
            if (cost == long.MaxValue) return false;
            zones = [zoneS]; portals = [];
            return true;
        }
        if (crossings is null && _zoneMiddles.TryGetValue((zoneS, zoneG), out var planned) &&
            TryRouteViaPortals(start, goal, planned.Entry, planned.Exit, out cost, out portals))
        {
            MiddleRouteHits++;
            zones = ZonePath(zoneS, portals);
            return true;
        }
        var startDist = DistanceToPortals(zoneS, start, token);
        var goalDist = DistanceToPortals(zoneG, goal, token);
        int count = _portals.Count;
        if (count == 0) return false;
        int source = count * 2, target = source + 1;
        var distances = new long[target + 1];
        Array.Fill(distances, long.MaxValue);
        var parent = new int[target + 1]; Array.Fill(parent, -1);
        var queue = new PriorityQueue<int, (long Cost, int Node)>();
        distances[source] = 0;
        for (int p = 0; p < count; p++)
        {
            if (startDist[p] == long.MaxValue) continue;
            int node = SideNode(p, zoneS);
            if (startDist[p] < distances[node]) { distances[node] = startDist[p]; parent[node] = source; queue.Enqueue(node, (startDist[p], node)); }
        }
        while (queue.TryDequeue(out int node, out var priority))
        {
            if (priority.Cost != distances[node]) continue;
            if (node == target) break;
            int portal = node >> 1, side = node & 1;
            var info = _portals[portal];
            int zone = side == 0 ? info.ZoneA : info.ZoneB;
            // Cross the portal to its other side; the boundary itself has a cost.
            int other = portal * 2 + (side ^ 1);
            long crossing = TerrainCost.Travel(Grid, Profile, Grid.Center(info.CellA), Grid.Center(info.CellB));
            if (crossing == long.MaxValue) continue;
            long crossed = distances[node] + crossing;
            if (crossed < distances[other]) { distances[other] = crossed; parent[other] = node; queue.Enqueue(other, (crossed, other)); }
            // Walk between portals of this zone.
            if (_portalCosts[zone] is { } matrix && _portalIndex.TryGetValue((zone, portal), out int from))
            {
                foreach (int otherPortal in _zones[zone].Portals)
                {
                    int to = _portalIndex[(zone, otherPortal)];
                    long edge = matrix[from, to];
                    if (edge == long.MaxValue) continue;
                    int next = SideNode(otherPortal, zone);
                    long value = distances[node] + edge;
                    if (value < distances[next]) { distances[next] = value; parent[next] = node; queue.Enqueue(next, (value, next)); }
                }
            }
            if (zone == zoneG && goalDist[portal] != long.MaxValue)
            {
                long value = distances[node] + goalDist[portal];
                if (value < distances[target]) { distances[target] = value; parent[target] = node; queue.Enqueue(target, (value, target)); }
            }
        }
        if (distances[target] == long.MaxValue) return false;
        cost = distances[target];
        if (crossings is not null)
        {
            for (int node = parent[target]; node >= 0 && parent[node] != source; node = parent[node])
            {
                int previous = parent[node];
                if (previous < 0 || (previous >> 1) != (node >> 1)) continue;
                var portal = _portals[node >> 1];
                bool fromA = (previous & 1) == 0;
                crossings.Add((Grid.Center(fromA ? portal.CellA : portal.CellB), Grid.Center(fromA ? portal.CellB : portal.CellA)));
            }
            crossings.Reverse();
            return true;
        }
        var portalPath = new List<int>();
        for (int node = parent[target]; node >= 0 && node != source; node = parent[node]) portalPath.Add(node >> 1);
        portalPath.Reverse();
        portals = portalPath.ToArray();
        var zonePath = new List<int> { zoneS };
        int current = zoneS;
        foreach (int p in portals)
        {
            var info = _portals[p];
            current = current == info.ZoneA ? info.ZoneB : info.ZoneA;
            zonePath.Add(current);
        }
        zones = zonePath.ToArray();
        if (portals.Length >= 2)
        {
            _zoneMiddles[(zoneS, zoneG)] = (portals[0], portals[^1]);
            TryPortalRoute(portals[0], portals[^1], out _, out _);
        }
        return true;
    }

    private int[] ZonePath(int startZone, int[] portalPath)
    {
        var path = new List<int> { startZone };
        int current = startZone;
        foreach (int portal in portalPath)
        {
            var info = _portals[portal];
            current = current == info.ZoneA ? info.ZoneB : info.ZoneA;
            path.Add(current);
        }
        return path.ToArray();
    }

    /// <summary>L2 handoff points: start, intermediate zone-gate cells and exact goal.</summary>
    public WorldPosition[] Waypoints(int start, int goal, int[] portals)
    {
        var points = new List<WorldPosition> { Grid.Center(start) };
        int zone = _cellZone[start];
        foreach (int portal in portals)
        {
            if ((uint)portal >= (uint)_portals.Count) continue;
            var info = _portals[portal];
            int cell = info.ZoneA == zone ? info.CellA : info.CellB;
            var point = Grid.Center(cell);
            if (points[^1] != point) points.Add(point);
            zone = info.ZoneA == zone ? info.ZoneB : info.ZoneA;
        }
        var target = Grid.Center(goal);
        if (points[^1] != target) points.Add(target);
        return points.ToArray();
    }

    /// <summary>Middle cache: portal-to-portal path independent of the concrete start/goal cells.</summary>
    public bool TryPortalRoute(int entry, int exit, out long cost, out int[] portals)
    {
        cost = long.MaxValue; portals = [];
        if ((uint)entry >= (uint)_portals.Count || (uint)exit >= (uint)_portals.Count) return false;
        if (_middleRoutes.TryGetValue((entry, exit), out var cached))
        {
            MiddleHits++; cost = cached.Cost; portals = cached.Portals; return cost != long.MaxValue;
        }
        MiddleMisses++;
        int count = _portals.Count;
        int nodes = count * 2;
        var distances = new long[nodes]; Array.Fill(distances, long.MaxValue);
        var parent = new int[nodes]; Array.Fill(parent, -1);
        var queue = new PriorityQueue<int, (long Cost, int Node)>();
        for (int side = 0; side < 2; side++)
        {
            int start = entry * 2 + side;
            distances[start] = 0; parent[start] = -1; queue.Enqueue(start, (0, start));
        }
        while (queue.TryDequeue(out int node, out var priority))
        {
            if (priority.Cost != distances[node]) continue;
            int portal = node >> 1, side = node & 1;
            if (portal == exit) break;
            var info = _portals[portal];
            int zone = side == 0 ? info.ZoneA : info.ZoneB;
            int other = portal * 2 + (side ^ 1);
            long crossing = TerrainCost.Travel(Grid, Profile, Grid.Center(info.CellA), Grid.Center(info.CellB));
            if (crossing != long.MaxValue)
            {
                long crossed = distances[node] + crossing;
                if (crossed < distances[other]) { distances[other] = crossed; parent[other] = node; queue.Enqueue(other, (crossed, other)); }
            }
            if (_portalCosts[zone] is { } matrix && _portalIndex.TryGetValue((zone, portal), out int from))
            {
                foreach (int otherPortal in _zones[zone].Portals)
                {
                    int to = _portalIndex[(zone, otherPortal)];
                    long edge = matrix[from, to];
                    if (edge == long.MaxValue) continue;
                    int next = otherPortal * 2 + (_portals[otherPortal].ZoneA == zone ? 0 : 1);
                    long value = distances[node] + edge;
                    if (value < distances[next]) { distances[next] = value; parent[next] = node; queue.Enqueue(next, (value, next)); }
                }
            }
        }
        int target = distances[exit * 2] <= distances[exit * 2 + 1] ? exit * 2 : exit * 2 + 1;
        cost = distances[target];
        if (cost != long.MaxValue)
        {
            var path = new List<int>();
            for (int node = target; node >= 0; node = parent[node])
            {
                int portal = node >> 1;
                if (path.Count == 0 || path[^1] != portal) path.Add(portal);
            }
            path.Reverse(); portals = path.ToArray();
        }
        _middleRoutes[(entry, exit)] = (cost, portals);
        return cost != long.MaxValue;
    }

    /// <summary>Composes start→entry, cached middle and exit→goal. Endpoints remain caller-selected.</summary>
    public bool TryRouteViaPortals(int start, int goal, int entry, int exit, out long cost, out int[] portals)
    {
        cost = long.MaxValue; portals = [];
        if (!IsOpen(start) || !IsOpen(goal) || (uint)entry >= (uint)_portals.Count || (uint)exit >= (uint)_portals.Count) return false;
        int zoneStart = _cellZone[start], zoneGoal = _cellZone[goal];
        var startInfo = _portals[entry]; var goalInfo = _portals[exit];
        if (startInfo.ZoneA != zoneStart && startInfo.ZoneB != zoneStart) return false;
        if (goalInfo.ZoneA != zoneGoal && goalInfo.ZoneB != zoneGoal) return false;
        var startDist = DistanceToPortals(zoneStart, start);
        var goalDist = DistanceToPortals(zoneGoal, goal);
        if (startDist[entry] == long.MaxValue || goalDist[exit] == long.MaxValue) return false;
        if (!TryPortalRoute(entry, exit, out long middle, out int[] middlePortals)) return false;
        cost = startDist[entry] + middle + goalDist[exit];
        portals = middlePortals;
        return true;
    }

    private void BuildZones(CancellationToken token)
    {
        for (int cell = 0; cell < Grid.CellCount; cell++)
        {
            if ((cell & 1023) == 0) token.ThrowIfCancellationRequested();
            var point = Grid.Center(cell);
            _open[cell] = !Grid.IsBlocked(cell) && Profile.At(Grid, cell).Traverse &&
                TerrainGeometry.Clear(Grid, point, point, Profile.Body, Profile);
            if (_open[cell]) OpenCells++;
        }
        if (ChokepointClearance > 0) BuildChokepointZones(token);
        else BuildConnectedZones(token);
    }

    private void BuildConnectedZones(CancellationToken token)
    {
        for (int seed = 0; seed < Grid.CellCount; seed++)
        {
            if (!_open[seed] || _cellZone[seed] >= 0) continue;
            var zone = NewZone(Grid.TerrainAt(seed), isGate: false);
            Flood(seed, zone, cell => _open[cell], MaxZoneCells, token);
        }
    }

    /// <summary>Split open space at narrow passages: clearance to unsafe cells is measured in cells.</summary>
    private void BuildChokepointZones(CancellationToken token)
    {
        var clearance = new int[Grid.CellCount];
        Array.Fill(clearance, int.MaxValue);
        var queue = new Queue<int>();
        for (int cell = 0; cell < Grid.CellCount; cell++)
        {
            if (_open[cell]) continue;
            clearance[cell] = 0; queue.Enqueue(cell);
        }
        while (queue.Count > 0)
        {
            if ((queue.Count & 1023) == 0) token.ThrowIfCancellationRequested();
            int cell = queue.Dequeue();
            int x = cell % Grid.Width, y = cell / Grid.Width;
            for (int direction = 0; direction < 4; direction++)
            {
                int nx = x + (direction == 1 ? -1 : direction == 2 ? 1 : 0);
                int ny = y + (direction == 0 ? -1 : direction == 3 ? 1 : 0);
                if ((uint)nx >= (uint)Grid.Width || (uint)ny >= (uint)Grid.Height) continue;
                int next = ny * Grid.Width + nx;
                if (clearance[next] <= clearance[cell] + 1) continue;
                clearance[next] = clearance[cell] + 1; queue.Enqueue(next);
            }
        }
        bool Narrow(int cell) => _open[cell] && clearance[cell] <= ChokepointClearance;
        for (int seed = 0; seed < Grid.CellCount; seed++)
        {
            if (!Narrow(seed) || _cellZone[seed] >= 0) continue;
            var zone = NewZone(Grid.TerrainAt(seed), isGate: true);
            Flood(seed, zone, cell => Narrow(cell), 0, token);
        }
        for (int seed = 0; seed < Grid.CellCount; seed++)
        {
            if (!_open[seed] || Narrow(seed) || _cellZone[seed] >= 0) continue;
            var zone = NewZone(Grid.TerrainAt(seed), isGate: false);
            Flood(seed, zone, cell => _open[cell] && !Narrow(cell), MaxZoneCells, token);
        }
    }

    private Zone NewZone(byte terrain, bool isGate)
    {
        var zone = new Zone(_zones.Count, terrain, isGate);
        _zones.Add(zone);
        return zone;
    }

    private void Flood(int seed, Zone zone, Func<int, bool> allowed, int cap, CancellationToken token)
    {
        var queue = new Queue<int>(); queue.Enqueue(seed); _cellZone[seed] = zone.Id;
        while (queue.Count > 0)
        {
            if ((zone.Cells.Count & 1023) == 0) token.ThrowIfCancellationRequested();
            int cell = queue.Dequeue(); zone.Cells.Add(cell);
            // Soft cap: drain already-discovered frontier cells, then stop expanding.
            if (cap > 0 && zone.Cells.Count >= cap) continue;
            int x = cell % Grid.Width, y = cell / Grid.Width;
            for (int direction = 0; direction < 4; direction++)
            {
                int nx = x + (direction == 1 ? -1 : direction == 2 ? 1 : 0);
                int ny = y + (direction == 0 ? -1 : direction == 3 ? 1 : 0);
                if ((uint)nx >= (uint)Grid.Width || (uint)ny >= (uint)Grid.Height) continue;
                int next = ny * Grid.Width + nx;
                if (_cellZone[next] >= 0 || !allowed(next) || Grid.TerrainAt(next) != zone.Terrain) continue;
                _cellZone[next] = zone.Id; queue.Enqueue(next);
            }
        }
    }

    private void BuildPortals(CancellationToken token)
    {
        var vertical = new SortedDictionary<(int A, int B, int X), List<(int Y, int CellA, int CellB)>>();
        var horizontal = new SortedDictionary<(int A, int B, int Y), List<(int X, int CellA, int CellB)>>();
        for (int cell = 0; cell < Grid.CellCount; cell++)
        {
            if ((cell & 1023) == 0) token.ThrowIfCancellationRequested();
            int zone = _cellZone[cell]; if (zone < 0) continue;
            int x = cell % Grid.Width, y = cell / Grid.Width;
            if (x + 1 < Grid.Width) AddEdge(cell, cell + 1, isVertical: true);
            if (y + 1 < Grid.Height) AddEdge(cell, cell + Grid.Width, isVertical: false);
        }
        foreach (var (key, edges) in vertical) AddPortals(key.A, key.B, edges.Select(e => (e.CellA, e.CellB, e.Y)).ToArray(), true, token);
        foreach (var (key, edges) in horizontal) AddPortals(key.A, key.B, edges.Select(e => (e.CellA, e.CellB, e.X)).ToArray(), false, token);

        void AddEdge(int a, int b, bool isVertical)
        {
            int za = _cellZone[a], zb = _cellZone[b];
            if (za < 0 || zb < 0 || za == zb) return;
            int low = Math.Min(za, zb), high = Math.Max(za, zb);
            int line = isVertical ? a % Grid.Width : a / Grid.Width;
            int coordinate = isVertical ? a / Grid.Width : a % Grid.Width;
            if (za == low)
            {
                if (isVertical) vertical.TryAdd((low, high, line), []);
                else horizontal.TryAdd((low, high, line), []);
                var list = isVertical ? vertical[(low, high, line)] : horizontal[(low, high, line)];
                list.Add((coordinate, a, b));
            }
            else
            {
                if (isVertical) vertical.TryAdd((low, high, line), []);
                else horizontal.TryAdd((low, high, line), []);
                var list = isVertical ? vertical[(low, high, line)] : horizontal[(low, high, line)];
                list.Add((coordinate, b, a));
            }
        }
    }

    private void AddPortals(int zoneA, int zoneB, (int CellA, int CellB, int Coordinate)[] edges, bool vertical, CancellationToken token)
    {
        Array.Sort(edges, (a, b) => a.Coordinate.CompareTo(b.Coordinate));
        int start = 0;
        for (int i = 1; i <= edges.Length; i++)
        {
            if (i < edges.Length && edges[i].Coordinate == edges[i - 1].Coordinate + 1) continue;
            var first = edges[start];
            var portal = new Portal(_portals.Count, zoneA, zoneB, first.CellA, first.CellB,
                (i - start) * Grid.CellSize, vertical);
            _portals.Add(portal); _zones[zoneA].Portals.Add(portal.Id); _zones[zoneB].Portals.Add(portal.Id);
            start = i;
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
        }
    }

    private void BuildPortalCosts(CancellationToken token)
    {
        for (int id = 0; id < _zones.Count; id++)
        {
            var zone = _zones[id];
            if (zone.Portals.Count == 0) continue;
            int count = zone.Portals.Count;
            var matrix = new long[count, count];
            for (int a = 0; a < count; a++)
                for (int b = 0; b < count; b++) matrix[a, b] = long.MaxValue;
            var distances = new long[Grid.CellCount];
            for (int a = 0; a < count; a++)
            {
                int portal = zone.Portals[a];
                var info = _portals[portal];
                int start = info.ZoneA == id ? info.CellA : info.CellB;
                FillDistances(start, id, distances, token);
                for (int b = 0; b < count; b++)
                {
                    var other = _portals[zone.Portals[b]];
                    int goal = other.ZoneA == id ? other.CellA : other.CellB;
                    matrix[a, b] = distances[goal];
                }
                _portalIndex[(id, portal)] = a;
                if ((a & 255) == 0) token.ThrowIfCancellationRequested();
            }
            _portalCosts[id] = matrix;
        }
    }

    private long[] DistanceToPortals(int zone, int start, CancellationToken token = default)
    {
        var result = new long[_portals.Count]; Array.Fill(result, long.MaxValue);
        if (_zones[zone].Portals.Count == 0) return result;
        var distances = DijkstraCells(start, zone, token);
        foreach (int portal in _zones[zone].Portals)
        {
            var info = _portals[portal];
            int cell = info.ZoneA == zone ? info.CellA : info.CellB;
            result[portal] = distances[cell];
        }
        return result;
    }

    private int SideNode(int portal, int zone) => portal * 2 + (_portals[portal].ZoneA == zone ? 0 : 1);

    private long[] DijkstraCells(int start, int zone, CancellationToken token = default)
    {
        var distances = new long[Grid.CellCount];
        FillDistances(start, zone, distances, token);
        return distances;
    }

    private void FillDistances(int start, int zone, long[] distances, CancellationToken token = default)
    {
        Array.Fill(distances, long.MaxValue);
        var queue = new PriorityQueue<int, (long Cost, int Cell)>();
        distances[start] = 0; queue.Enqueue(start, (0, start));
        int visited = 0;
        while (queue.TryDequeue(out int cell, out var priority))
        {
            if (priority.Cost != distances[cell]) continue;
            if ((visited++ & 1023) == 0) token.ThrowIfCancellationRequested();
            int x = cell % Grid.Width, y = cell / Grid.Width;
            for (int direction = 0; direction < 4; direction++)
            {
                int nx = x + (direction == 1 ? -1 : direction == 2 ? 1 : 0);
                int ny = y + (direction == 0 ? -1 : direction == 3 ? 1 : 0);
                if ((uint)nx >= (uint)Grid.Width || (uint)ny >= (uint)Grid.Height) continue;
                int next = ny * Grid.Width + nx;
                if (!_open[next] || zone >= 0 && _cellZone[next] != zone) continue;
                long edge = TerrainCost.Travel(Grid, Profile, Grid.Center(cell), Grid.Center(next));
                if (edge == long.MaxValue) continue;
                long value = priority.Cost + edge;
                if (value >= distances[next]) continue;
                distances[next] = value; queue.Enqueue(next, (value, next));
            }
        }
    }
}
