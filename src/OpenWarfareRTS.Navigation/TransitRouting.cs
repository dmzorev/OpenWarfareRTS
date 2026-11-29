namespace OpenWarfareRTS.Core.Navigation;

internal sealed class TransitRouting
{
    internal const long TransitTimeScale = 1024;
    private readonly Dictionary<(RouteGeometry Graph, int Goal), long[]> _transitFields = [];
    private int _transitFieldCells;

    internal readonly record struct Passage(int Entry, int Exit, long Duration);

    internal static Passage Find(WorldPosition from, WorldPosition goal, IReadOnlyList<WorldPosition> candidates,
        Func<WorldPosition, WorldPosition, bool, long> groundCost, Func<int, int, long?> travelTicks, out bool groundReachable)
    {
        groundReachable = false;
        if (candidates.Count < 2) return default;
        long ground = groundCost(from, goal, false);
        groundReachable = ground != long.MaxValue;
        int count = candidates.Count;
        var costs = new long[count];
        var first = new Passage[count];
        var queue = new PriorityQueue<int, (long Cost, int Index)>();
        for (int i = 0; i < count; i++)
        {
            costs[i] = groundCost(from, candidates[i], false);
            if (costs[i] < ground) queue.Enqueue(i, (costs[i], i));
        }
        Passage result = default;
        while (queue.TryDequeue(out int index, out var priority))
        {
            if (priority.Cost != costs[index]) continue;
            if (priority.Cost >= ground) break;
            var a = candidates[index];
            var route = first[index];
            if (route.Duration != 0)
            {
                long walk = groundCost(a, goal, true);
                if (walk < ground - priority.Cost) { ground = priority.Cost + walk; result = route; }
            }
            for (int next = 0; next < count; next++)
            {
                if (next == index || costs[next] <= priority.Cost) continue;
                var b = candidates[next];
                if (travelTicks(index, next) is { } ticks)
                {
                    Relax(next, ticks * TransitTimeScale, route.Duration == 0
                        ? new(index, next, ticks) : route);
                }
                if (route.Duration != 0) Relax(next, groundCost(a, b, false), route);
            }
            void Relax(int next, long cost, Passage step)
            {
                if (cost >= Math.Min(ground, costs[next]) - priority.Cost) return;
                costs[next] = priority.Cost + cost;
                first[next] = step;
                queue.Enqueue(next, (costs[next], next));
            }
        }
        return result;
    }

    internal long GroundCost(TerrainRoutePlanner planner, int unitType, Locomotor locomotor, int speed,
        WorldPosition from, WorldPosition to, bool cacheAtOrigin, CancellationToken token)
    {
        var locator = planner.Resolver(unitType, locomotor);
        var grid = planner.Grid;
        var profile = locator.Profile;
        if (TerrainGeometry.Clear(grid, from, to, profile.Body, profile))
        {
            long direct = TerrainCost.Travel(grid, profile, from, to);
            return direct == long.MaxValue ? direct : direct * TransitTimeScale / speed;
        }
        var graph = locator.Geometry;
        int start = locator.NodeAt(from, token), goal = locator.NodeAt(to, token);
        if (start < 0 || goal < 0 || !locator.CanReach(from, to, token)) return long.MaxValue;
        var key = (Graph: graph, Goal: cacheAtOrigin ? start : goal);
        int query = cacheAtOrigin ? goal : start;
        if (!_transitFields.TryGetValue(key, out var field))
        {
            int cells = graph.Nodes.CellCount;
            if (_transitFieldCells + cells > NavigationGrid.MaximumCells || _transitFields.Count >= 32)
            { _transitFields.Clear(); _transitFieldCells = 0; }
            field = new long[cells];
            WeightedNavigator.Build(graph, key.Goal, field, token, travelTime: true);
            _transitFields.Add(key, field); _transitFieldCells += cells;
        }
        if (field[query] == long.MaxValue) return long.MaxValue;
        long intoGraph = TerrainCost.Travel(grid, profile, from, graph.Point(start));
        long outOfGraph = TerrainCost.Travel(grid, profile, graph.Point(goal), to);
        if (intoGraph == long.MaxValue || outOfGraph == long.MaxValue) return long.MaxValue;
        return (field[query] + intoGraph + outOfGraph) * TransitTimeScale / speed;
    }
}
