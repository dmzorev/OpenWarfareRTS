using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class NavigationBaselineChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("L0 sizes: infantry crosses a one-cell gap while 2x2 heavy cannot", () =>
        {
            using var small = World(64, 48, 0, 32, 22, 1, out var smallGrid);
            small.Step([Move(1, 1, smallGrid.Center(smallGrid.Index(new(58, 24))))]);
            for (int i = 0; i < 96; i++) small.Step();
            NavigationChecks.Check(Poses(small)[0].Current.X > 32 * 1024, "Infantry did not cross the one-cell gap");

            using var heavy = World(64, 48, 2, 32, 22, 1, out var heavyGrid);
            heavy.Step([Move(1, 1, heavyGrid.Center(heavyGrid.Index(new(58, 24))))]);
            for (int i = 0; i < 96; i++) heavy.Step();
            NavigationChecks.Check(Poses(heavy)[0].Current.X < 32 * 1024, "2x2 heavy passed a gap that only fits infantry");
        });

        test("L0 sizes: 2x2 heavy uses a three-cell gap", () =>
        {
            using var heavy = World(64, 48, 2, 32, 22, 3, out var grid);
            heavy.Step([Move(1, 1, grid.Center(grid.Index(new(58, 24))))]);
            for (int i = 0; i < 128; i++) heavy.Step();
            NavigationChecks.Check(Poses(heavy)[0].Current.X > 32 * 1024, "2x2 heavy failed to use its wider gap");
        });

        test("L0 terrain: tracked vehicle uses the bridge; amphibious crosses water", () =>
        {
            var grid = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
            using var tracked = World(grid, 1, 4, 24, out _, workers: 1);
            tracked.Step([Move(1, 1, grid.Center(grid.Index(new(58, 24))))]);
            for (int i = 0; i < 160; i++)
            {
                tracked.Step();
                var cell = grid.CellAt(Poses(tracked)[0].Current);
                NavigationChecks.Check(grid.TerrainAt(cell) != NavigationBaselineScenario.Water, "Tracked vehicle entered water outside the bridge");
            }
            var trackedPose = Poses(tracked)[0].Current;
            NavigationChecks.Check(trackedPose.X > 38 * 1024,
                $"Tracked vehicle did not use the bridge: x={trackedPose.X} y={trackedPose.Y} fields={tracked.NavigationBuiltFields} visited={tracked.NavigationVisitedCells} events={string.Join(",", tracked.Events.ToArray().Select(e => e.Kind))}");

            using var amphibious = World(grid, 3, 4, 24, out _, workers: 1);
            amphibious.Step([Move(1, 1, grid.Center(grid.Index(new(58, 24))))]);
            for (int i = 0; i < 160; i++) amphibious.Step();
            NavigationChecks.Check(Poses(amphibious)[0].Current.X > 38 * 1024, "Amphibious unit did not cross water");
        });

        test("L0 determinism: body sizes and terrain complexity match 1/4 workers", () =>
        {
            using var serial = World(64, 48, 2, 32, 22, 3, out var grid, workers: 1);
            using var parallel = World(64, 48, 2, 32, 22, 3, out _, workers: 4, reverse: true);
            var goal = grid.Center(grid.Index(new(58, 24)));
            serial.Step([Move(1, 1, goal)]);
            parallel.Step([Move(1, 1, goal)]);
            for (int i = 0; i < 32; i++) { serial.Step(); parallel.Step(); }
            NavigationChecks.Check(serial.Report() == parallel.Report(), "Body-sized navigation depends on workers or reverse jobs");
        });

        test("L0 many unique goals: fields are bounded and all units arrive", () =>
        {
            var grid = NavigationBaselineScenario.Wall(48, 48, 24, 20, 8);
            using var world = new SimulationWorld(NavigationBaselineScenario.Types, grid.Width * 1024, grid.Height * 1024,
                initialCapacity: 9, navigationGrid: grid, navigationWorkers: 4, speedPerTick: 1024, fieldsPerTick: 2, cachedFields: 4);
            for (int i = 0; i < 8; i++)
                world.AddInitialUnit(1, grid.Center(grid.Index(new(4 + i % 4 * 2, 4 + i / 4 * 2))));
            var commands = Enumerable.Range(0, 8).Select(i => new WorldCommand(1, 0, i + 1, CommandKind.Move,
                new((uint)i + 1), grid.Center(grid.Index(new(40, 8 + i * 4))))).ToArray();
            world.Step(commands);
            long fields = world.NavigationBuiltFields;
            for (int i = 0; i < 96; i++) { world.Step(); fields += world.NavigationBuiltFields; }
            NavigationChecks.Check(world.MovingCount == 0, "Unique-goal baseline did not finish");
            NavigationChecks.Check(fields > 0, "Unique-goal baseline built no fields");
            NavigationChecks.Check(world.Events.ToArray().All(value => value.Kind != WorldEventKind.NoRoute), "A reachable unique goal was rejected");
        });

        test("L0 complexity: maze remains routable and deterministic", () =>
        {
            var grid = NavigationBaselineScenario.Maze(48, 32);
            using var a = new SimulationWorld(NavigationBaselineScenario.Types, grid.Width * 1024, grid.Height * 1024,
                initialCapacity: 1, navigationGrid: grid, navigationWorkers: 1, speedPerTick: 1024);
            using var b = new SimulationWorld(NavigationBaselineScenario.Types, grid.Width * 1024, grid.Height * 1024,
                initialCapacity: 1, navigationGrid: grid, navigationWorkers: 4, speedPerTick: 1024, reverseNavigationJobs: true);
            a.AddInitialUnit(1, grid.Center(grid.Index(new(1, 24)))); b.AddInitialUnit(1, grid.Center(grid.Index(new(1, 24))));
            var target = grid.Center(grid.Index(new(44, 16)));
            a.Step([Move(1, 1, target)]); b.Step([Move(1, 1, target)]);
            for (int i = 0; i < 240; i++) { a.Step(); b.Step(); }
            NavigationChecks.Check(a.Report() == b.Report(), "Maze navigation depends on workers");
            NavigationChecks.Check(a.MovingCount == 0, "Maze baseline did not finish");
        });
    }

    private static SimulationWorld World(int width, int height, int type, int wallX, int gapY, int gapHeight, out NavigationGrid grid,
        int workers = 1, bool reverse = false)
    {
        grid = NavigationBaselineScenario.Wall(width, height, wallX, gapY, gapHeight);
        var world = new SimulationWorld(NavigationBaselineScenario.Types, width * 1024, height * 1024,
            initialCapacity: 1, navigationGrid: grid, navigationWorkers: workers, speedPerTick: 1024, reverseNavigationJobs: reverse);
        world.AddInitialUnit(type, grid.Center(grid.Index(new(4, 24))));
        return world;
    }

    private static SimulationWorld World(NavigationGrid grid, int type, int fromX, int fromY, out NavigationGrid output, int workers = 1)
    {
        output = grid;
        var world = new SimulationWorld(NavigationBaselineScenario.Types, grid.Width * 1024, grid.Height * 1024,
            initialCapacity: 1, navigationGrid: grid, navigationWorkers: workers, speedPerTick: 1024);
        world.AddInitialUnit(type, grid.Center(grid.Index(new(fromX, fromY))));
        return world;
    }

    private static WorldCommand Move(int tick, int id, WorldPosition target) =>
        new(tick, 0, id, CommandKind.Move, new((uint)id), target);
}
