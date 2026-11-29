using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;

/// <summary>L0 baseline: current exact-body navigation on three size classes, two profiles and three terrain complexities.</summary>
internal static partial class NavigationBaselineBenchmark
{
    private sealed record Case(string Name, int Ticks, Func<SimulationWorld> Create, Func<SimulationWorld, WorldCommand[]> Commands,
        Func<SimulationWorld, int, WorldCommand[]>? PerTick = null);

    internal static void Run(int workers, bool reverse, int ticks, TextWriter output)
    {
        // Warm JIT on a separate world; every reported case still measures its own cold initialization and first tick.
        Warmup(workers, reverse);
        foreach (var item in Cases(workers, reverse, ticks))
            Measure(item, workers, reverse, output);
    }

    private static IEnumerable<Case> Cases(int workers, bool reverse, int requestedTicks, bool coarseCorridors = false)
    {
        int ticks = Math.Max(32, requestedTicks);
        yield return Single("open-S", "infantry", 64, 48, 4, 40, 58, 40, ticks, workers, reverse, coarseCorridors);
        yield return Single("open-M", "vehicle", 64, 48, 4, 40, 58, 40, ticks, workers, reverse, coarseCorridors);
        yield return Single("open-L", "heavy", 64, 48, 4, 40, 56, 40, ticks, workers, reverse, coarseCorridors);
        yield return Wall("wall-S", "infantry", 1, ticks, workers, reverse, coarseCorridors);
        yield return Wall("wall-M", "vehicle", 3, ticks, workers, reverse, coarseCorridors);
        yield return Wall("wall-L", "heavy", 3, ticks, workers, reverse, coarseCorridors);
        yield return Wall("narrow-L", "heavy", 1, ticks, workers, reverse, coarseCorridors);
        yield return MazeCase(ticks, workers, reverse, coarseCorridors);
        yield return TerrainCase("terrain-tracked", "vehicle", ticks, workers, reverse, coarseCorridors);
        yield return TerrainCase("terrain-amphibious", "amphibious", ticks, workers, reverse, coarseCorridors);
        yield return ManyGoals(ticks, workers, reverse, coarseCorridors);
        yield return GroupCase(ticks, workers, reverse, coarseCorridors);
        yield return RevisionCase(ticks, workers, reverse, coarseCorridors);
    }

    private static Case Single(string name, string typeId, int width, int height, int fromX, int fromY, int toX, int toY,
        int ticks, int workers, bool reverse, bool coarseCorridors = false) => new(name, ticks,
        () =>
        {
            var grid = NavigationBaselineScenario.Open(width, height);
            var world = World(grid, workers, reverse, initial: 1, coarseCorridors: coarseCorridors);
            world.AddInitialUnit(Type(typeId), grid.Center(grid.Index(new(fromX, fromY))));
            return world;
        },
        world => [Move(1, 1, Target(world, toX, toY))]);

    private static Case Wall(string name, string typeId, int gapHeight, int ticks, int workers, bool reverse, bool coarseCorridors = false) => new(name, ticks,
        () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, gapHeight);
            var world = World(grid, workers, reverse, initial: 1, coarseCorridors: coarseCorridors);
            world.AddInitialUnit(Type(typeId), grid.Center(grid.Index(new(4, 24))));
            return world;
        },
        world => [Move(1, 1, Target(world, 58, 24))]);

    private static Case MazeCase(int ticks, int workers, bool reverse, bool coarseCorridors = false) => new("maze-M", ticks,
        () =>
        {
            var grid = NavigationBaselineScenario.Maze(48, 32);
            var world = World(grid, workers, reverse, initial: 1, coarseCorridors: coarseCorridors);
            world.AddInitialUnit(Type("vehicle"), grid.Center(grid.Index(new(1, 24))));
            return world;
        },
        world => [Move(1, 1, Target(world, 44, 16))]);

    private static Case TerrainCase(string name, string typeId, int ticks, int workers, bool reverse, bool coarseCorridors = false) => new(name, ticks,
        () =>
        {
            var grid = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
            var world = World(grid, workers, reverse, initial: 1, coarseCorridors: coarseCorridors);
            world.AddInitialUnit(Type(typeId), grid.Center(grid.Index(new(4, 24))));
            return world;
        },
        world => [Move(1, 1, Target(world, 58, 24))]);

    private static Case ManyGoals(int ticks, int workers, bool reverse, bool coarseCorridors = false) => new("many-goals", ticks,
        () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 64, 32, 28, 8);
            var world = World(grid, workers, reverse, initial: 32, coarseCorridors: coarseCorridors);
            for (int i = 0; i < 32; i++)
                world.AddInitialUnit(Type("vehicle"), grid.Center(grid.Index(new(4 + i % 8 * 2, 4 + i / 8 * 2))));
            return world;
        },
        world =>
        {
            var grid = world.NavigationGrid!;
            return Enumerable.Range(0, 32).Select(i => Move(1, i + 1,
                grid.Center(grid.Index(new(32 + i % 8 * 3, 48 + i / 8 * 3))))).ToArray();
        });

    private static Case GroupCase(int ticks, int workers, bool reverse, bool coarseCorridors = false) => new("group-M", ticks,
        () =>
        {
            var grid = NavigationBaselineScenario.Wall(80, 64, 40, 30, 4);
            var world = World(grid, workers, reverse, initial: 64, coarseCorridors: coarseCorridors);
            for (int i = 0; i < 64; i++)
                world.AddInitialUnit(Type("vehicle"), grid.Center(grid.Index(new(4 + i % 8 * 2, 4 + i / 8 * 2))));
            return world;
        },
        world => [new WorldCommand(1, 0, 1, CommandKind.MoveGroup, Position: Target(world, 76, 32))]);

    private static Case RevisionCase(int ticks, int workers, bool reverse, bool coarseCorridors = false) => new("revision-M", ticks,
        () =>
        {
            var grid = NavigationBaselineScenario.Open(64, 48);
            var world = World(grid, workers, reverse, initial: 16, coarseCorridors: coarseCorridors);
            for (int i = 0; i < 16; i++)
                world.AddInitialUnit(Type("vehicle"), grid.Center(grid.Index(new(4 + i % 4 * 2, 20 + i / 4 * 2))));
            return world;
        },
        world =>
        {
            var grid = world.NavigationGrid!;
            return Enumerable.Range(0, 16).Select(i => Move(1, i + 1,
                grid.Center(grid.Index(new(58, 20 + i / 4 * 2))))).ToArray();
        },
        (world, tick) => tick == 20
            ? [new WorldCommand(20, 0, 1, CommandKind.Spawn, Position: Target(world, 32, 24), UnitType: 4)]
            : []);

    private static SimulationWorld World(NavigationGrid grid, int workers, bool reverse, int initial, bool coarseCorridors = false) =>
        SimulationWorld.CreateWithMechanics(new() { UseCoarseCorridors = coarseCorridors },
            NavigationBaselineScenario.Types, grid.Width * grid.CellSize, grid.Height * grid.CellSize,
            initialCapacity: initial + 1, navigationGrid: grid, navigationWorkers: workers,
            speedPerTick: 1024, fieldsPerTick: 4, cachedFields: 8, reverseNavigationJobs: reverse);

    private static int Type(string id) => id switch
    {
        "infantry" => 0,
        "vehicle" => 1,
        "heavy" => 2,
        "amphibious" => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    private static WorldPosition Target(SimulationWorld world, int x, int y) =>
        world.NavigationGrid!.Center(world.NavigationGrid.Index(new(x, y)));

    private static WorldCommand Move(int tick, int id, WorldPosition target) =>
        new(tick, 0, id, CommandKind.Move, new((uint)id), target);

    private static void Measure(Case item, int workers, bool reverse, TextWriter output)
    {
        long started = Stopwatch.GetTimestamp();
        using var world = item.Create();
        double initialization = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var firstCommands = item.Commands(world);
        long allocation = GC.GetAllocatedBytesForCurrentThread();
        var samples = new double[item.Ticks];
        long fields = 0, visited = 0, local = 0, yields = 0, exchanges = 0, queueWait = 0, noRoute = 0, adjusted = 0;
        double buildsMs = 0, groupMs = 0;
        long groupBuilds = 0, groupVisited = 0;
        long? completed = null;
        for (int tick = 1; tick <= item.Ticks; tick++)
        {
            var commands = tick == 1 ? firstCommands : item.PerTick?.Invoke(world, tick) ?? [];
            long before = Stopwatch.GetTimestamp();
            world.Step(commands);
            samples[tick - 1] = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
            fields += world.NavigationBuiltFields;
            visited += world.NavigationVisitedCells;
            buildsMs += world.NavigationBuildMilliseconds;
            local += world.NavigationLocalSearches;
            yields += world.NavigationYields;
            exchanges += world.NavigationGoalExchanges;
            queueWait += world.NavigationQueueWaitingCount;
            groupBuilds += world.GroupRouteBuilds;
            groupVisited += world.GroupRouteVisitedCells;
            groupMs += world.GroupRouteBuildMilliseconds;
            foreach (var value in world.Events)
            {
                if (value.Kind == WorldEventKind.NoRoute) noRoute++;
                else if (value.Kind == WorldEventKind.DestinationAdjusted) adjusted++;
            }
            if (completed is null && tick >= 2 && world.MovingCount == 0 && world.NavigationWaitingCount == 0) completed = world.Tick;
        }
        allocation = GC.GetAllocatedBytesForCurrentThread() - allocation;
        double first = samples[0];
        double[] steady = samples.Skip(1).Order().ToArray();
        long hashStarted = Stopwatch.GetTimestamp();
        var report = world.Report();
        double hashMs = Stopwatch.GetElapsedTime(hashStarted).TotalMilliseconds;
        output.WriteLine("OPENRTS_NAVIGATION_BASELINE:" + JsonSerializer.Serialize(new
        {
            Case = item.Name, Ticks = item.Ticks, Workers = workers, Reverse = reverse,
            MapWidthCells = world.Width / NavigationBaselineScenario.Cell,
            MapHeightCells = world.Depth / NavigationBaselineScenario.Cell,
            Entities = world.Count, InitializationMilliseconds = initialization,
            FirstTickMilliseconds = first, P50Milliseconds = steady.Length == 0 ? 0 : steady[(steady.Length - 1) / 2],
            P95Milliseconds = steady.Length == 0 ? 0 : steady[(int)Math.Ceiling(steady.Length * .95) - 1],
            MaximumTickMilliseconds = samples.Max(), MainThreadAllocatedBytes = allocation,
            FieldsBuilt = fields, VisitedCells = visited, BuildMilliseconds = buildsMs,
            LocalSearches = local, Yields = yields, GoalExchanges = exchanges, QueueWaiting = queueWait,
            GroupTreesBuilt = groupBuilds, GroupTreeVisitedCells = groupVisited, GroupRouteMilliseconds = groupMs,
            MovingAtEnd = world.MovingCount, WaitingAtEnd = world.NavigationWaitingCount, NoRoute = noRoute, DestinationAdjusted = adjusted,
            CompletedAtTick = completed, HashMilliseconds = hashMs, StateHash = report.StateHash,
            ExactBodies = true, TieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "runtime"
        }));
    }

    private static void Warmup(int workers, bool reverse)
    {
        var grid = NavigationBaselineScenario.Wall(32, 24, 16, 10, 2);
        using var world = World(grid, workers, reverse, initial: 2);
        world.AddInitialUnit(1, grid.Center(grid.Index(new(2, 12))));
        world.AddInitialUnit(0, grid.Center(grid.Index(new(2, 8))));
        world.Step([Move(1, 1, Target(world, 28, 12)), Move(1, 2, Target(world, 28, 8))]);
        for (int i = 0; i < 16; i++) world.Step();
    }
}
