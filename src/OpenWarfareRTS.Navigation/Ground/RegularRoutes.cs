namespace OpenWarfareRTS.Core.Navigation;

// Only immutable terrain and locomotion enter this cache. Joining the route and docking are per actor.
internal sealed class RegularRoutes
{
    private readonly record struct Key(int Type, int First, int Second);
    internal sealed record Pair(WorldPosition[] Forward, WorldPosition[] Back, SupplyPassage? Passage);
    private readonly Dictionary<Key, Pair?> _pairs = [];
    private NavigationGrid? _grid;
    private readonly HashSet<Key> _requested = [];
    private int _connections;

    internal const int MaxPairsPerTick = 8;
    private const int MaxConnectionsPerTick = 32, MaxPairs = 128, MaxExpansions = 2048;

    // Charge requests, including hits, so a cold snapshot has exactly the same budget.
    internal void BeginTick()
    {
        _requested.Clear();
        _connections = 0;
    }

    private readonly PriorityQueue<int, (long Estimate, int Cell)> _queue = new();
    private readonly Dictionary<int, (long Cost, int Previous)> _visited = [];

    internal Pair? Get(NavigationGrid grid, int type, Locomotor profile, RegularLeg leg, CancellationToken token)
    {
        if (!ReferenceEquals(grid, _grid)) { _pairs.Clear(); _grid = grid; }
        var key = new Key(type, grid.CellAt(leg.First), grid.CellAt(leg.Second));
        if (_requested.Count >= MaxPairsPerTick && !_requested.Contains(key)) return null;
        _requested.Add(key);
        if (_pairs.TryGetValue(key, out var cached)) return cached;
        if (_pairs.Count >= MaxPairs) _pairs.Clear();
        return _pairs[key] = Build(grid, profile, key, token);
    }

    private Pair? Build(NavigationGrid grid, Locomotor profile, Key key, CancellationToken token)
    {
        var direct = TerrainGeometry.Clear(grid, grid.Center(key.First), grid.Center(key.Second), profile.Body, profile);
        var forward = Find(grid, profile, key.First, key.Second, null, token, direct);
        if (forward is null) return null;
        var avoid = new HashSet<int>(forward);
        foreach (int cell in forward)
        for (int dy = -2; dy <= 2; dy++)
        for (int dx = -2; dx <= 2; dx++)
            if ((uint)(cell % grid.Width + dx) < grid.Width && (uint)(cell / grid.Width + dy) < grid.Height)
                avoid.Add(cell + dx + dy * grid.Width);
        var back = Find(grid, profile, key.Second, key.First, avoid, token);
        var points = forward.Select(i => grid.Center(i)).ToArray();
        var returning = back is null || back.Length * 2 > forward.Length * 3
            ? points.Reverse().ToArray() : back.Select(i => grid.Center(i)).ToArray();
        return new(points, returning, SupplyPassage.Find(grid, points, returning));
    }

    internal WorldPosition[]? Connect(NavigationGrid grid, Locomotor profile, WorldPosition position, WorldPosition point,
        CancellationToken token) => ++_connections > MaxConnectionsPerTick ? null : Find(grid, profile, grid.CellAt(position), grid.CellAt(point), null, token)?
            .Select(i => grid.Center(i)).ToArray();

    // Bounded eight-neighbour search. A shared section is expensive but never forbidden.
    private int[]? Find(NavigationGrid grid, Locomotor profile, int start, int end, HashSet<int>? avoid, CancellationToken token, bool bias = false)
    {
        _queue.Clear();
        _visited.Clear();
        int width = grid.Width, size = grid.CellSize;
        long axisX = end % width - start % width, axisY = end / width - start / width;
        long margin = bias ? 2 * Math.Max(Math.Abs(axisX), Math.Abs(axisY)) : 0;
        _visited[start] = (0, -1);
        _queue.Enqueue(start, (Estimate(start), start));
        int budget = MaxExpansions;
        while (_queue.TryDequeue(out int current, out var priority) && budget-- > 0)
        {
            token.ThrowIfCancellationRequested();
            long cost = _visited[current].Cost;
            if (cost + Estimate(current) != priority.Estimate) continue;
            if (current == end)
            {
                List<int> cells = [];
                for (int p = end; p >= 0; p = _visited[p].Previous) cells.Add(p);
                cells.Reverse();
                return cells.ToArray();
            }
            var from = grid.Center(current);
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int next = current + dx + dy * width;
                if ((uint)next >= grid.CellCount || (uint)(current % width + dx) >= width || grid.IsBlocked(next)) continue;
                bool known = _visited.TryGetValue(next, out var old);
                if (known && old.Cost <= cost) continue;
                var to = grid.Center(next);
                if (!TerrainGeometry.Clear(grid, from, to, profile.Body, profile)) continue;
                long edge = TerrainCost.Segment(grid, profile, from, to);
                int weight = avoid?.Contains(next) == true && next != end ? 3 : 1;
                // Prefer the same side of the road even when independent service lines overlap.
                long side = axisX * (next / width - start / width) - axisY * (next % width - start % width);
                if ((bias || avoid is not null) && side < margin) weight++;
                if (edge > (long.MaxValue - cost) / weight) continue;
                long total = cost + edge * weight;
                if (known && old.Cost <= total) continue;
                _visited[next] = (total, current);
                _queue.Enqueue(next, (total + Estimate(next), next));
            }
        }
        return null;

        long Estimate(int cell)
        {
            long x = Math.Abs(cell % width - end % width), y = Math.Abs(cell / width - end / width);
            return (Math.Max(x, y) * size + Math.Min(x, y) * size * 41 / 100) * 2 * profile.MinimumCost;
        }
    }
}
