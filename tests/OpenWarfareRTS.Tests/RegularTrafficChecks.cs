using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class RegularTrafficChecks
{
    private const int Cell = WorldPosition.UnitsPerCell;
    private static WorldPosition At(int x, int y) => new(x * Cell + Cell / 2, y * Cell + Cell / 2);

    private static SimulationWorld Create(int workers = 1, bool reverse = false)
    {
        UnitDefinition[] types = [
            new("scout", 100), new("slow", 100, locomotor: new("slow", [new(true, true, 512, 1024)], BodyShape.Box(300, 240)))
        ];
        return new(types, 32 * Cell, 26 * Cell, speedPerTick: 256, navigationGrid: new(32, 26),
            navigationWorkers: workers, reverseNavigationJobs: reverse);
    }

    private const int SupplyCell = 1536;

    private static SimulationWorld SupplyWorld(int workers, bool detour = false)
    {
        var dock = new FootprintDefinition(2, 2, [new(0, 0, new(false)), new(1, 0, new(false)),
            new(0, 1, new(false)), new(1, 1, new(false))], SupplyCell);
        UnitDefinition[] types = [
            new("truck", 100, body: BodyShape.Box(320, 384), supply: new(SupplyRole.Truck, 24),
                abilities: [new("harvest", "", AutoCast: true, Kind: AbilityKind.Harvest)]),
            new("depot", 100, movable: false, footprint: dock, supply: new(SupplyRole.Depot)),
            new("mine", 100, movable: false, footprint: dock, destruction: DestructionPolicy.Neutralize,
                supply: new(SupplyRole.Mine, 100000)),
            new("unit", 100)
        ];
        var wall = from x in Enumerable.Range(23, 14) from y in Enumerable.Range(0, 42)
                   where (y != 19 || detour && x == 27) && (y < 30 || y >= 34) select new GridCell(x, y);
        var grid = new NavigationGrid(64, 42, wall, SupplyCell);
        var sim = new SimulationWorld(types, 64 * SupplyCell, 42 * SupplyCell, speedPerTick: 384, navigationGrid: grid,
            navigationWorkers: workers, reverseNavigationJobs: workers == 1, players: [new(1, "Blue", 0)]);
        int mines = detour ? 2 : 3;
        sim.AddInitialUnit(1, new(15 * SupplyCell, 20 * SupplyCell), 1);
        for (int m = 0; m < mines; m++) sim.AddInitialUnit(2, new(48 * SupplyCell, (18 + m * 3) * SupplyCell));
        for (int i = 0; i < 24 / mines; i++)
        for (int m = 0; m < mines; m++)
        {
            var cell = i < 5 ? new GridCell(50 + i * 2, 18 + m * 3) : new GridCell(i, 15 + m * 7);
            sim.AddInitialUnit(0, grid.Center(grid.Index(cell)), 1);
        }
        if (detour)
        {
            for (int i = 0; i < 16; i++)
            {
                sim.AddInitialUnit(3, grid.Center(grid.Index(new(8 + 2 * (i % 4), 8 + 2 * (i / 4)))), 1);
                sim.AddInitialUnit(3, grid.Center(grid.Index(new(53 + 2 * (i % 4), 25 + 2 * (i / 4)))), 1);
            }
        }
        return sim;
    }

    private static WorldCommand[] SupplyOrders(EntityId[] fleet, int mines)
    {
        List<WorldCommand> orders = [];
        for (int m = 0; m < mines; m++)
            orders.Add(new(1, 0, m + 1, CommandKind.UseAbility, TargetEntity: new((uint)(2 + m)),
                Recipients: new EntitySet(fleet.Where((_, i) => i % mines == m)), Action: "harvest"));
        orders.Add(new(1, 0, mines + 1, CommandKind.UseAbility, TargetEntity: new(1), Recipients: new EntitySet(fleet), Action: "harvest"));
        return orders.ToArray();
    }

    public static void Run(Action<string, Action> test)
    {
        test("Regular traffic: supply at three mines shares a refinery without starving a truck after restore", () =>
        {
            const int size = SupplyCell;
            using var world = SupplyWorld(4);
            var fleet = Poses(world).Skip(4).Select(p => p.Id).ToArray();
            world.Step(SupplyOrders(fleet, 3));
            while (world.Tick < 300) world.Step();
            using var replay = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => SupplyWorld(1));
            int[] unloads = new int[fleet.Length];
            var previous = Poses(world);
            var next = new EntityPose[world.Count];
            int loaded = 0, empty = 0;
            while (world.Tick < 1800)
            {
                world.Step();
                replay.Step();
                if (world.Tick % 50 == 0) NavigationChecks.Check(world.Report() == replay.Report(), $"Supply replay diverged at {world.Tick}.");
                world.CopyPoses(next);
                for (int i = 0; i < fleet.Length; i++)
                {
                    var p = next[i + 4];
                    var before = previous[i + 4];
                    if (p.Supply.Amount == 0 && before.Supply.Amount > 0) unloads[i]++;
                    if (before.Current.X >= 30 * size && p.Current.X < 30 * size && p.Current.Y / size == 19 && p.Supply.Amount == 24) loaded++;
                    if (before.Current.X < 30 * size && p.Current.X >= 30 * size && p.Current.Y / size >= 30 && p.Supply.Amount == 0) empty++;
                }
                (previous, next) = (next, previous);
            }
            NavigationChecks.Check(unloads.Min() >= 1 && loaded > 24 && empty > 24,
                $"Supply service lost a route. Unloads {string.Join(",", unloads)}, crossings {loaded}/{empty}.");
        });

        // Income at the same horizon before the turn bypass was introduced.
        foreach (var (shift, baseline) in new[] { (-32, 2032), (-16, 1488), (0, 1968), (16, 1872), (32, 1464) })
            test($"Regular traffic: clear the shared detour across a cold restore, order shift {shift}", () => CheckDetour(shift, baseline));

        static void CheckDetour(int shift, int baseline)
        {
            using var world = SupplyWorld(4, detour: true);
            var initial = Poses(world);
            var trucks = initial.Skip(3).Take(24).Select(p => p.Id).ToArray();
            var columns = initial.Skip(27).Select(p => p.Id).ToArray();
            var west = new EntitySet(columns.Where((_, i) => i % 2 == 0));
            var east = new EntitySet(columns.Where((_, i) => i % 2 != 0));
            var a = new WorldPosition(10 * SupplyCell + SupplyCell / 2, 10 * SupplyCell + SupplyCell / 2);
            var b = new WorldPosition(56 * SupplyCell + SupplyCell / 2, 29 * SupplyCell + SupplyCell / 2);
            world.Step(SupplyOrders(trucks, 2));
            while (world.Tick < 23) world.Step();
            int[] starts = [24, 800 + shift, 1576 + shift];
            int[] ends = [starts[1] - 1, starts[2] - 1, shift == 32 ? 2800 : 2400];
            var previous = Poses(world);
            var current = new EntityPose[world.Count];
            int[] unloads = new int[trucks.Length];
            for (int wave = 0; wave < starts.Length; wave++)
            {
                var left = wave == 1 ? a : b;
                var right = wave == 1 ? b : a;
                Advance([new(starts[wave], 0, 4 + 2 * wave, CommandKind.MoveGroup, Position: left, Recipients: west),
                    new(starts[wave], 0, 5 + 2 * wave, CommandKind.MoveGroup, Position: right, Recipients: east)]);
                while (world.Tick < starts[wave] + 120) Advance();
                using var replay = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => SupplyWorld(1, detour: true));
                while (world.Tick < ends[wave])
                {
                    Advance();
                    replay.Step();
                    if (world.Tick == 2400)
                    {
                        var players = new PlayerPose[world.PlayerCount];
                        world.CopyPlayers(players);
                        long credits = players.Single(player => player.Id == 1).Credits;
                        NavigationChecks.Check(credits >= baseline, $"Shift {shift}, credits {credits} below {baseline} at {world.Tick}.");
                        if (shift == 32)
                            NavigationChecks.Check(InYard() >= 28, $"Late detour crossing, arrived {InYard()} at {world.Tick}.");
                    }
                    if (world.Tick % 50 == 0 || world.Tick == ends[wave])
                        NavigationChecks.Check(world.Report() == replay.Report(), $"Detour replay diverged at {world.Tick}.");
                }
                // The +32 wave still has two stragglers when the next command supersedes it.
                int required = shift == 32 && wave == 1 ? 30 : columns.Length;
                NavigationChecks.Check(InYard() >= required, $"Shift {shift}, wave {wave + 1}, arrived {InYard()} at {world.Tick}.");

                int InYard()
                {
                    int count = 0;
                    for (int i = 0; i < columns.Length; i++)
                    {
                        var pose = previous[27 + i];
                        var yard = i % 2 == 0 ? left : right;
                        long dx = pose.Current.X - yard.X, dy = pose.Current.Y - yard.Y;
                        if (dx * dx + dy * dy <= 9L * SupplyCell * SupplyCell) count++;
                    }
                    return count;
                }
            }
            NavigationChecks.Check(unloads.Min() >= 2 && unloads.Sum() >= 24 * 3, $"Detour unloads {string.Join(",", unloads)}.");

            void Advance(WorldCommand[]? commands = null)
            {
                world.Step(commands ?? []);
                world.CopyPoses(current);
                for (int i = 0; i < trucks.Length; i++)
                    if (previous[i + 3].Supply.Amount > 0 && current[i + 3].Supply.Amount == 0) unloads[i]++;
                (previous, current) = (current, previous);
            }
        }

        test("Regular traffic: park idle allies and neutrals once and respect hold and hostile units", () =>
        {
            foreach (var (owner, hold, park) in new (uint, bool, bool)[] { (1, false, true), (2, false, true),
                (0, false, true), (1, true, false), (3, false, false) })
            {
                using var world = Create();
                world.SetInitialTeams(new Dictionary<uint, uint> { [1] = 1, [2] = 1 });
                var scout = world.AddInitialUnit(0, At(2, 12), 1);
                var idle = world.AddInitialUnit(0, At(8, 12), owner);
                List<WorldCommand> orders = [new(1, 0, 1, CommandKind.Patrol, scout, At(25, 12))];
                if (hold) orders.Add(new(1, 0, 2, CommandKind.HoldPosition, idle));
                world.Step(orders.ToArray());
                int moved = 0;
                for (int tick = 2; tick <= 50; tick++)
                {
                    world.Step();
                    if (moved == 0 && Poses(world)[1].Current != At(8, 12)) moved = tick;
                }
                NavigationChecks.Check(park ? moved is > 0 and < 22 : moved == 0, $"Owner {owner}, hold {hold}, first move {moved}");
                var final = Poses(world)[1].Current;
                if (!park) world.Step([new(51, 0, 1, CommandKind.Destroy, idle)]);
                bool arrived = false, returned = false;
                for (int tick = 0; tick < 200; tick++)
                {
                    world.Step();
                    var poses = Poses(world);
                    if (park) NavigationChecks.Check(poses[1].Current == final, "A parked unit tried to return.");
                    arrived |= poses[0].Current == At(25, 12);
                    returned |= arrived && poses[0].Current == At(2, 12);
                }
                NavigationChecks.Check(returned, "Patrol did not resume.");
            }
        });

        test("Regular traffic: crossing patrols with different locomotors survive a map edit and cold replay", () =>
        {
            static SimulationWorld Setup(int workers, bool reverse)
            {
                var sim = Create(workers, reverse);
                sim.AddInitialUnit(0, At(2, 12), 1);
                sim.AddInitialUnit(1, At(14, 6), 1);
                return sim;
            }
            using var world = Setup(1, false);
            world.Step([new(1, 0, 1, CommandKind.Patrol, new(1), At(26, 12)),
                new(1, 0, 2, CommandKind.Patrol, new(2), At(14, 18))]);
            while (world.Tick < 30) world.Step();
            using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Setup(4, true));
            int a = 0, b = 0;
            for (int tick = 31; tick <= 640; tick++)
            {
                WorldCommand[] commands = tick == 105 ? [new(tick, 0, 1, CommandKind.BlockCell, Position: At(18, 12))] :
                    tick == 320 ? [new(tick, 0, 1, CommandKind.UnblockCell, Position: At(18, 12))] : [];
                world.Step(commands);
                copy.Step(commands);
                NavigationChecks.Check(copy.Report() == world.Report(), $"Traffic replay diverged at {tick}.");
                var poses = Poses(world);
                if (poses[0].Current == At(26, 12) && poses[0].Previous != poses[0].Current) a++;
                if (poses[1].Current == At(14, 18) && poses[1].Previous != poses[1].Current) b++;
                if (tick >= 105 && tick < 320)
                    NavigationChecks.Check(world.NavigationGrid!.IsBlocked(12 * 32 + 18) &&
                        poses[0].Current != At(18, 12), "Patrol reused a closed cell.");
            }
            NavigationChecks.Check(a >= 2 && b >= 2, $"Patrol starvation {a}/{b}.");
        });
    }
}
