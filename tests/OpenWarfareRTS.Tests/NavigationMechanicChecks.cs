using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class NavigationMechanicChecks
{
    private const int Wall = 8, NorthGap = 2, SouthGap = 9;

    public static void Run(Action<string, Action> test)
    {
        test("Navigation registration: alternate field, pending route, grid revision and worker parity", () =>
        {
            var grid = new NavigationGrid(16, 12, Enumerable.Range(0, 12)
                .Where(y => y is not (NorthGap or SouthGap)).Select(y => new GridCell(Wall, y)));
            var start = grid.Center(grid.Index(new(4, 4)));
            var goal = grid.Center(grid.Index(new(12, 4)));
            var corner = grid.Center(0);
            var first = new SouthPassageFields(grid, 1);
            var parallel = new SouthPassageFields(grid, 4);
            using var builtIn = Create(grid, new(), start);
            using var a = Create(grid, Mechanics(() => first), start);
            using var b = Create(grid, Mechanics(() => parallel), start);
            using var revised = Create(grid, Mechanics(() => new SouthPassageFields(grid, 1), version: 2), start);
            NavigationChecks.Check(a.Report() != builtIn.Report() && a.Report() != revised.Report(), "The report omits the pathfinder registration");

            int builtInCrossing = -1, customCrossing = -1;
            for (int tick = 1; tick <= 64; tick++)
            {
                WorldCommand[] commands = tick switch
                {
                    1 => [new(1, 0, 1, CommandKind.Move, new(1), goal)],
                    3 => [new(3, 0, 1, CommandKind.BlockCell, Position: corner)],
                    _ => []
                };
                builtIn.Step(commands);
                a.Step(commands);
                b.Step(commands);
                var stock = Poses(builtIn).Single().Current;
                var custom = Poses(a).Single().Current;
                if (tick == 1) NavigationChecks.Check(custom == start && a.NavigationWaitingCount == 1, "A pending field rejected or moved the unit");
                if (stock.X >= Wall * grid.CellSize && builtInCrossing < 0) builtInCrossing = stock.Y / grid.CellSize;
                if (custom.X >= Wall * grid.CellSize && customCrossing < 0) customCrossing = custom.Y / grid.CellSize;
                NavigationChecks.Check(!a.NavigationGrid!.IsBlocked(a.NavigationGrid.CellAt(custom)), "The unit entered a blocked cell");
                NavigationChecks.Check(a.Report() == b.Report() && a.Events.SequenceEqual(b.Events), "Registered fields differ by worker count");
            }
            NavigationChecks.Check(builtInCrossing == NorthGap && customCrossing == SouthGap && Poses(a).Single().Current == goal,
                "The follower did not consume the registered field's detour");
            NavigationChecks.Check(first.GridChanges == 1 && parallel.GridChanges == 1 && ReferenceEquals(first.Grid, a.NavigationGrid) &&
                first.Grid.IsBlocked(0), "The pathfinder did not receive the committed effective grid");
        });

        test("Navigation registration: incompatible worlds fail during creation", () =>
        {
            var grid = new NavigationGrid(8, 8);
            var start = grid.Center(0);
            int calls = 0;
            var mechanics = Mechanics(() => { calls++; return new SouthPassageFields(grid, 1); });
            NavigationChecks.Reject<ArgumentException>(() => { using var _ = SimulationWorld.CreateWithMechanics(mechanics, [new("unit", 100)], 8192, 8192); });
            var weighted = new NavigationGrid(8, 8, terrain: new byte[64]);
            NavigationChecks.Reject<ArgumentException>(() => { using var _ = Create(weighted, mechanics, start); });
            NavigationChecks.Check(calls == 0, "An incompatible world invoked the pathfinder factory");
            NavigationChecks.Reject<ArgumentException>(() => { using var _ = Create(grid, Mechanics(() => new GridNavigator(new(8, 8))), start); });
        });

        test("Navigation corridors: pending work, terrain revision and retarget survive snapshot across workers", () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 5);
            var first = grid.Center(grid.Index(new(58, 8)));
            var second = grid.Center(grid.Index(new(56, 17)));
            var changed = grid.Center(grid.Index(new(58, 32)));
            var starts = new[] { grid.Center(grid.Index(new(4, 8))), grid.Center(grid.Index(new(7, 17))) };
            SimulationWorld CreateWorld(int workers, bool corridors = true) => CorridorWorld(grid, starts, workers, corridors);
            using var world = CreateWorld(1);
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), first), new(1, 0, 2, CommandKind.Move, new(2), second)]);
            var firstTick = Poses(world).OrderBy(pose => pose.Id.Value).ToArray();
            NavigationChecks.Check(world.NavigationBuiltFields == 0 && world.NavigationWaitingCount == 1 &&
                firstTick[0].Current != starts[0] && firstTick[1].Current == starts[1],
                "The corridor budget must release the first field key and leave the second pending.");
            var snapshot = world.CaptureSnapshot();
            NavigationChecks.Reject<InvalidDataException>(() => { using var _ = SimulationWorld.RestoreSnapshot(snapshot, () => CreateWorld(1, corridors: false)); });
            using var restored = SimulationWorld.RestoreSnapshot(snapshot, () => CreateWorld(4));
            for (int tick = 2; tick <= 160; tick++)
            {
                WorldCommand[] commands = tick switch
                {
                    2 => [new(2, 0, 1, CommandKind.BlockCell, Position: grid.Center(grid.Index(new(32, 22))))],
                    7 => [new(7, 0, 1, CommandKind.Move, new(1), changed)],
                    _ => []
                };
                world.Step(commands);
                restored.Step(commands);
                NavigationChecks.Check(restored.Report() == world.Report() && restored.Events.SequenceEqual(world.Events), "Corridor snapshot diverged.");
            }
            var end = Poses(world).OrderBy(pose => pose.Id.Value).ToArray();
            NavigationChecks.Check(world.MovingCount == 0 && end[0].Current == changed && end[1].Current == second, "Exact destinations did not arrive.");
        });

        test("Navigation corridors: simultaneous and staggered shared targets retain a distance field", () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 5);
            var target = grid.Center(grid.Index(new(58, 8)));
            var starts = new[] { grid.Center(grid.Index(new(4, 8))), grid.Center(grid.Index(new(7, 17))) };
            using var simultaneous = CorridorWorld(grid, starts, 1);
            simultaneous.Step([new(1, 0, 1, CommandKind.Move, new(1), target), new(1, 0, 2, CommandKind.Move, new(2), target)]);
            NavigationChecks.Check(simultaneous.NavigationBuiltFields == 1, "A shared target did not build one field.");
            using var staggered = CorridorWorld(grid, starts, 1);
            staggered.Step([new(1, 0, 1, CommandKind.Move, new(1), target)]);
            NavigationChecks.Check(staggered.NavigationBuiltFields == 0, "The first distant target should use a corridor.");
            staggered.Step([new(2, 0, 1, CommandKind.Move, new(2), target)]);
            NavigationChecks.Check(staggered.NavigationBuiltFields == 1, "A target already in use should select a field.");

            var thirdStart = grid.Center(grid.Index(new(13, 6)));
            var thirdTarget = grid.Center(grid.Index(new(56, 17)));
            using var mixed = CorridorWorld(grid, [.. starts, thirdStart], 1);
            mixed.Step([new(1, 0, 1, CommandKind.Move, new(1), target), new(1, 0, 2, CommandKind.Move, new(2), target),
                new(1, 0, 3, CommandKind.Move, new(3), thirdTarget)]);
            NavigationChecks.Check(mixed.NavigationBuiltFields == 1 && Poses(mixed).Single(pose => pose.Id.Value == 3).Current == thirdStart,
                "The shared field and individual corridor must compete for the same budget.");
            mixed.Step();
            NavigationChecks.Check(mixed.NavigationBuiltFields == 0 && Poses(mixed).Single(pose => pose.Id.Value == 3).Current != thirdStart,
                "The pending corridor did not start after the shared field.");
        });
    }

    private static SimulationWorld CorridorWorld(NavigationGrid grid, WorldPosition[] starts, int workers, bool corridors = true)
    {
        var world = SimulationWorld.CreateWithMechanics(new() { UseCoarseCorridors = corridors }, NavigationBaselineScenario.Types,
            grid.Width * grid.CellSize, grid.Height * grid.CellSize, speedPerTick: 1024, navigationGrid: grid,
            navigationWorkers: workers, reverseNavigationJobs: workers > 1, fieldsPerTick: 1);
        foreach (var position in starts) world.AddInitialUnit(1, position);
        return world;
    }

    private static GameplayMechanics Mechanics(Func<IGridPathfinder> create, int version = 1) =>
        new() { GridPathfinder = new("example.south-passage-fields", version, create) };

    private static SimulationWorld Create(NavigationGrid grid, GameplayMechanics mechanics, WorldPosition start)
    {
        var world = SimulationWorld.CreateWithMechanics(mechanics, [new("unit", 100)],
            grid.Width * grid.CellSize, grid.Height * grid.CellSize, speedPerTick: 512, navigationGrid: grid);
        world.AddInitialUnit(0, start);
        return world;
    }

    private sealed class SouthPassageFields(NavigationGrid grid, int workers) : IGridPathfinder
    {
        private readonly GridNavigator _fields = new(WithoutNorthPassage(grid), workers, reverseJobs: workers > 1);
        private bool _delayed;
        public int GridChanges { get; private set; }
        public NavigationGrid Grid { get; private set; } = grid;
        public int LastBuildCount => _fields.LastBuildCount;
        public int LastVisitedCells => _fields.LastVisitedCells;
        public double LastBuildMilliseconds => _fields.LastBuildMilliseconds;

        public void SetGrid(NavigationGrid next)
        {
            Grid = next;
            _fields.SetGrid(WithoutNorthPassage(next));
            GridChanges++;
        }

        public void Prepare(ReadOnlySpan<int> goals, CancellationToken cancellationToken)
        {
            if (!_delayed && !goals.IsEmpty)
            {
                _delayed = true;
                goals = [];
            }
            _fields.Prepare(goals, cancellationToken);
        }

        public bool TryDistance(int goal, int cell, out int distance) => _fields.TryDistance(goal, cell, out distance);

        public void WriteState(BinaryWriter writer)
        {
            writer.Write(_delayed);
            _fields.WriteState(writer);
        }

        private static NavigationGrid WithoutNorthPassage(NavigationGrid source) =>
            source.WithBlocked(source.Index(new(Wall, NorthGap)), true);
    }
}
