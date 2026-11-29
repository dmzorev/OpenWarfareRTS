using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Samples;

/// <summary>Measures cold global builds, stable graph reuse, route hits and multi-state bridge/building revisions.</summary>
internal static class NavigationCacheBenchmark
{
    internal static void Run(TextWriter output)
    {
        Warmup();
        RepeatedGroups(output);
        BridgeStates(output);
        ProfileAndSize(output);
        BuildingRevision(output);
    }

    private static void Warmup()
    {
        var grid = NavigationBaselineScenario.Wall(24, 16, 12, 7, 2);
        var cache = new GlobalNavigationCache();
        cache.Prewarm([new("warm", grid)], NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
        cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
            grid.Index(new(2, 8)), grid.Index(new(21, 8)));
    }

    private static void RepeatedGroups(TextWriter output)
    {
        var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
        int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
        var cache = new GlobalNavigationCache();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        cache.Prewarm([new("current", grid)], NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
        double prewarm = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long buildAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        started = Stopwatch.GetTimestamp();
        cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
        double first = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var samples = new double[1000];
        for (int i = 0; i < samples.Length; i++)
        {
            started = Stopwatch.GetTimestamp();
            cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            samples[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        Write(output, "repeated-group", cache, prewarm, buildAllocated, first, samples, 1);
    }

    private static void BridgeStates(TextWriter output)
    {
        var open = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
        int start = open.Index(new(4, 24)), goal = open.Index(new(58, 24));
        var broken = open;
        for (int y = 20; y < 25; y++) broken = broken.WithBlocked(broken.Index(new(33, y)), true);
        var repaired = broken;
        for (int y = 20; y < 25; y++) repaired = repaired.WithBlocked(repaired.Index(new(33, y)), false);
        var cache = new GlobalNavigationCache();
        long started = Stopwatch.GetTimestamp();
        cache.Prewarm([new("current", open, true), new("broken", broken), new("repaired", repaired)],
            NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
        double prewarm = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        started = Stopwatch.GetTimestamp();
        var currentRoute = cache.Query(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
        double first = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var results = cache.QueryStates([
            new("current", open, true), new("broken", broken), new("repaired", repaired)],
            NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
        var samples = new double[30];
        for (int i = 0; i < samples.Length; i++)
        {
            var grid = i % 3 == 0 ? open : i % 3 == 1 ? broken : repaired;
            started = Stopwatch.GetTimestamp();
            cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            samples[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        Write(output, "bridge-states", cache, prewarm, 0, first, samples, results.Count(value => value.Route.Found));
    }

    private static void ProfileAndSize(TextWriter output)
    {
        var water = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
        int start = water.Index(new(4, 24)), goal = water.Index(new(58, 24));
        var cache = new GlobalNavigationCache();
        long started = Stopwatch.GetTimestamp();
        cache.Prewarm([new("current", water)], NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
        cache.Prewarm([new("current", water)], NavigationBaselineScenario.Amphibious.Locomotor, NavigationSizeClass.Cell);
        cache.Prewarm([new("current", water)], NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.DoubleCell);
        double prewarm = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        started = Stopwatch.GetTimestamp();
        cache.Query(water, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
        double first = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var samples = new double[30];
        for (int i = 0; i < samples.Length; i++)
        {
            started = Stopwatch.GetTimestamp();
            cache.Query(water, i % 3 == 0 ? NavigationBaselineScenario.Vehicle.Locomotor : NavigationBaselineScenario.Amphibious.Locomotor,
                i % 3 == 2 ? NavigationSizeClass.DoubleCell : NavigationSizeClass.Cell, start, goal);
            samples[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        Write(output, "profile-size", cache, prewarm, 0, first, samples, 3);
    }

    private static void BuildingRevision(TextWriter output)
    {
        var open = NavigationBaselineScenario.Open(64, 48);
        int start = open.Index(new(4, 24)), goal = open.Index(new(56, 24));
        var blocked = open.WithBlocked(open.Index(new(32, 24)), true);
        var cache = new GlobalNavigationCache();
        long started = Stopwatch.GetTimestamp();
        cache.Prewarm([new("open", open), new("building", blocked)], NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
        double prewarm = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        started = Stopwatch.GetTimestamp();
        cache.Query(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
        double first = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var samples = new double[100];
        for (int i = 0; i < samples.Length; i++)
        {
            started = Stopwatch.GetTimestamp();
            cache.Query(i % 2 == 0 ? open : blocked, NavigationBaselineScenario.Vehicle.Locomotor,
                NavigationSizeClass.Cell, start, goal);
            samples[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        Write(output, "building-revision", cache, prewarm, 0, first, samples, 2);
    }

    private static void Write(TextWriter output, string name, GlobalNavigationCache cache, double prewarmMs,
        long buildAllocated, double firstQuery, double[] samples, int expectedFound)
    {
        Array.Sort(samples);
        output.WriteLine("OPENRTS_NAVIGATION_CACHE:" + JsonSerializer.Serialize(new
        {
            Case = name, Graphs = cache.GraphCount, Routes = cache.RouteCount, GraphBuilds = cache.GraphBuilds,
            GraphEvictions = cache.GraphEvictions, RouteEvictions = cache.RouteEvictions,
            GraphHits = cache.GraphHits, RouteHits = cache.RouteHits, RouteMisses = cache.RouteMisses,
            PrewarmMilliseconds = prewarmMs, BuildAllocatedBytes = buildAllocated,
            Queries = samples.Length + 1, FirstQueryMilliseconds = firstQuery,
            P50Milliseconds = samples[(samples.Length - 1) / 2],
            P95Milliseconds = samples[(int)Math.Ceiling(samples.Length * .95) - 1],
            MaximumQueryMilliseconds = samples[^1],
            ExpectedFound = expectedFound, StableStates = cache.GraphCount
        }));
    }
}
