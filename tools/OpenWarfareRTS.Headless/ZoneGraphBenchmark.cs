using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Samples;

/// <summary>L1: zone/portal graph versus the exact cell-center oracle.</summary>
internal static class ZoneGraphBenchmark
{
    private sealed record Case(string Name, NavigationGrid Grid, Locomotor Profile, NavigationSizeClass Size,
        int Start, int Goal, int[]? ExtraGoals = null, int MaxZoneCells = 0, int ChokepointClearance = 0);

    internal static void Run(int workers, bool reverse, TextWriter output)
    {
        _ = workers; _ = reverse; // L1 graph build is deterministic and currently sequential.
        foreach (var item in Cases())
            Measure(item, output);
    }

    private static IEnumerable<Case> Cases()
    {
        var open = NavigationBaselineScenario.Open(64, 48);
        yield return new("open-M", open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            open.Index(new(4, 24)), open.Index(new(58, 24)));
        var wall = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
        yield return new("open-cap64", open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            open.Index(new(4, 24)), open.Index(new(58, 24)), MaxZoneCells: 64);
        yield return new("open-choke2", open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            open.Index(new(4, 24)), open.Index(new(58, 24)), ChokepointClearance: 2);
        yield return new("wall-S", wall, NavigationBaselineScenario.Infantry.Locomotor, NavigationSizeClass.HalfCell,
            wall.Index(new(4, 24)), wall.Index(new(58, 24)));
        yield return new("wall-M", wall, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            wall.Index(new(4, 24)), wall.Index(new(58, 24)));
        yield return new("wall-L", wall, NavigationBaselineScenario.Heavy.Locomotor, NavigationSizeClass.DoubleCell,
            wall.Index(new(4, 24)), wall.Index(new(58, 24)));
        yield return new("wall-cap64", wall, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            wall.Index(new(4, 24)), wall.Index(new(58, 24)), MaxZoneCells: 64);
        yield return new("wall-choke2", wall, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            wall.Index(new(4, 24)), wall.Index(new(58, 24)), ChokepointClearance: 2);
        var narrow = NavigationBaselineScenario.Wall(64, 48, 32, 22, 1);
        yield return new("narrow-S", narrow, NavigationBaselineScenario.Infantry.Locomotor, NavigationSizeClass.HalfCell,
            narrow.Index(new(4, 24)), narrow.Index(new(58, 24)));
        yield return new("narrow-L", narrow, NavigationBaselineScenario.Heavy.Locomotor, NavigationSizeClass.DoubleCell,
            narrow.Index(new(4, 24)), narrow.Index(new(58, 24)));
        var maze = NavigationBaselineScenario.Maze(48, 32);
        yield return new("maze-M", maze, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            maze.Index(new(1, 24)), maze.Index(new(46, 16)));
        yield return new("maze-choke2", maze, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            maze.Index(new(1, 24)), maze.Index(new(46, 16)), ChokepointClearance: 2);
        var water = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
        yield return new("water-tracked", water, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            water.Index(new(4, 24)), water.Index(new(58, 24)));
        yield return new("water-amphibious", water, NavigationBaselineScenario.Amphibious.Locomotor, NavigationSizeClass.Cell,
            water.Index(new(4, 24)), water.Index(new(58, 24)));
        var many = NavigationBaselineScenario.Wall(64, 64, 32, 28, 8);
        int[] targets = Enumerable.Range(0, 32).Select(i => many.Index(new(40, 8 + i % 8 * 5))).ToArray();
        yield return new("many-goals", many, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            many.Index(new(4, 8)), targets[0], targets);
        yield return new("many-cap64", many, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            many.Index(new(4, 8)), targets[0], targets, MaxZoneCells: 64);
        yield return new("many-cap256", many, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            many.Index(new(4, 8)), targets[0], targets, MaxZoneCells: 256);
        yield return new("many-choke2", many, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            many.Index(new(4, 8)), targets[0], targets, ChokepointClearance: 2);
        foreach (int cap in new[] { 16, 64, 256 })
            yield return new($"maze-cap{cap}", maze, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                maze.Index(new(1, 24)), maze.Index(new(46, 16)), MaxZoneCells: cap);
    }

    private static void Measure(Case item, TextWriter output)
    {
        long started = Stopwatch.GetTimestamp();
        var graph = ZoneGraph.Build(item.Grid, item.Profile, item.Size, item.MaxZoneCells, item.ChokepointClearance);
        double buildMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long queryAllocated = GC.GetAllocatedBytesForCurrentThread();
        long exactStarted = Stopwatch.GetTimestamp();
        long exact = graph.ExactCost(item.Start, item.Goal);
        bool exactReach = exact != long.MaxValue;
        double exactMs = Stopwatch.GetElapsedTime(exactStarted).TotalMilliseconds;
        started = Stopwatch.GetTimestamp();
        bool routed = graph.TryRoute(item.Start, item.Goal, out long routeCost, out var zones, out var portals);
        double queryMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        double[] extra = [];
        if (item.ExtraGoals is { Length: > 0 } targets)
        {
            extra = new double[targets.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                started = Stopwatch.GetTimestamp();
                graph.TryRoute(item.Start, targets[i], out _, out _, out _);
                extra[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            Array.Sort(extra);
        }
        queryAllocated = GC.GetAllocatedBytesForCurrentThread() - queryAllocated;
        output.WriteLine("OPENRTS_NAVIGATION_ZONES:" + JsonSerializer.Serialize(new
        {
            Case = item.Name, Size = item.Size.ToString(), MaxZoneCells = item.MaxZoneCells, ChokepointClearance = item.ChokepointClearance,
            OpenCells = graph.OpenCells, Zones = graph.ZoneCount, Portals = graph.PortalCount,
            BuildMilliseconds = buildMs, BuildAllocatedBytes = graph.BuildAllocatedBytes,
            ExactReachable = exactReach, ExactCost = exact == long.MaxValue ? -1 : exact, ExactMilliseconds = exactMs,
            Routed = routed, RouteCost = routed ? routeCost : -1,
            Ratio = routed && exact > 0 ? (double)routeCost / exact : 0,
            ZonePath = routed ? zones.Length : 0, PortalPath = routed ? portals.Length : 0,
            QueryMilliseconds = queryMs, ExtraQueries = extra.Length,
            ExtraP50Milliseconds = extra.Length == 0 ? 0 : extra[(extra.Length - 1) / 2],
            ExtraP95Milliseconds = extra.Length == 0 ? 0 : extra[(int)Math.Ceiling(extra.Length * .95) - 1],
            QueryAllocatedBytes = queryAllocated
        }));
    }
}
