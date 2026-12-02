using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class GlobalNavigationChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("GLOBAL zones: open map has one zone and exact same-zone cost", () =>
        {
            var grid = NavigationBaselineScenario.Open(32, 24);
            var graph = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            NavigationChecks.Check(graph.ZoneCount == 1 && graph.PortalCount == 0, "Open map should be one zone");
            int start = grid.Index(new(3, 3)), goal = grid.Index(new(28, 20));
            NavigationChecks.Check(graph.TryRoute(start, goal, out long cost, out _, out _), "Open zone route missing");
            NavigationChecks.Check(cost == graph.ExactCost(start, goal), "Same-zone cost differs from exact");
        });

        test("GLOBAL zones: wall routes match exact reachability for S/M/L", () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            foreach (var (profile, size) in new[]
            {
                (NavigationBaselineScenario.Infantry.Locomotor, NavigationSizeClass.HalfCell),
                (NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell),
                (NavigationBaselineScenario.Heavy.Locomotor, NavigationSizeClass.DoubleCell)
            })
            {
                var graph = ZoneGraph.Build(grid, profile, size);
                long exact = graph.ExactCost(start, goal);
                bool route = graph.TryRoute(start, goal, out long cost, out _, out _);
                NavigationChecks.Check(exact != long.MaxValue && route, $"Zone route missing for {size}");
                NavigationChecks.Check(cost >= exact && cost <= exact * 4 + 4, $"Zone cost ratio too high for {size}: {cost}/{exact}");
            }
        });

        test("GLOBAL zones: one-cell gap separates S from L like the exact graph", () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 1);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            var small = ZoneGraph.Build(grid, NavigationBaselineScenario.Infantry.Locomotor, NavigationSizeClass.HalfCell);
            var large = ZoneGraph.Build(grid, NavigationBaselineScenario.Heavy.Locomotor, NavigationSizeClass.DoubleCell);
            NavigationChecks.Check(small.ExactCost(start, goal) != long.MaxValue && small.TryRoute(start, goal, out _, out _, out _), "S graph lost the narrow pass");
            NavigationChecks.Check(large.ExactCost(start, goal) == long.MaxValue, "Exact 2x2 unexpectedly passed the narrow gap");
            NavigationChecks.Check(!large.TryRoute(start, goal, out _, out _, out _), "Zone graph falsely connected 2x2 through the narrow gap");
        });

        test("GLOBAL zones: water bridge keeps tracked and amphibious routes", () =>
        {
            var grid = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            var tracked = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            var amphibious = ZoneGraph.Build(grid, NavigationBaselineScenario.Amphibious.Locomotor, NavigationSizeClass.Cell);
            NavigationChecks.Check(tracked.ExactCost(start, goal) != long.MaxValue && tracked.TryRoute(start, goal, out _, out _, out _), "Tracked graph lost the bridge");
            NavigationChecks.Check(amphibious.ExactCost(start, goal) != long.MaxValue && amphibious.TryRoute(start, goal, out _, out _, out _), "Amphibious graph lost water");
        });

        test("GLOBAL zones: zone cap keeps the route and remains deterministic", () =>
        {
            var grid = NavigationBaselineScenario.Maze(48, 32);
            int start = grid.Index(new(1, 24)), goal = grid.Index(new(46, 16));
            var first = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, maxZoneCells: 16);
            var second = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, maxZoneCells: 16);
            NavigationChecks.Check(first.ZoneCount > 1, "Zone cap did not split the maze");
            NavigationChecks.Check(first.PortalCount > 0, "Capped zones have no portals");
            NavigationChecks.Check(first.ZoneCount == second.ZoneCount && first.PortalCount == second.PortalCount,
                "Zone cap build is not deterministic");
            bool routed;
            long cost;
            try { routed = first.TryRoute(start, goal, out cost, out _, out _); }
            catch (Exception error) { throw new Exception("Capped route threw: " + error); }
            NavigationChecks.Check(routed,
                $"Capped zone route missing: zones={first.ZoneCount} portals={first.PortalCount} startZone={first.ZoneAt(start)} goalZone={first.ZoneAt(goal)} exact={first.ExactCost(start, goal)}");
            NavigationChecks.Check(cost >= first.ExactCost(start, goal), "Capped zone route undercuts exact cost");
        });



        test("GLOBAL transit portals: owner/state links join the global route, not zone gates", () =>
        {
            var grid = NavigationBaselineScenario.Open(64, 48);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            int entry = grid.Index(new(8, 24)), exit = grid.Index(new(54, 24));
            var baseline = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            NavigationChecks.Check(baseline.TryRoute(start, goal, out long groundCost, out _, out _), "Ground route missing");
            var link = new TransitPortalLink(1, "blue", entry, exit, 256);
            var blue = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                transitPortals: [link], owner: 1);
            NavigationChecks.Check(blue.TryRoute(start, goal, out long portalCost, out _, out _) && portalCost < groundCost && blue.TransitHits == 1,
                "Player transit portal did not improve the global route");
            var red = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                transitPortals: [link], owner: 2);
            NavigationChecks.Check(red.TryRoute(start, goal, out long enemyCost, out _, out _) && enemyCost == groundCost && red.TransitHits == 0,
                "Enemy/foreign transit portal entered the global route");
            var closed = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                transitPortals: [link with { Open = false }], owner: 1);
            NavigationChecks.Check(closed.TryRoute(start, goal, out long closedCost, out _, out _) && closedCost == groundCost && closed.TransitHits == 0,
                "Closed transit portal stayed in the global route");
        });


        test("GLOBAL transit portals: chained links are considered together", () =>
        {
            var grid = NavigationBaselineScenario.Open(64, 48);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            int first = grid.Index(new(20, 24)), second = grid.Index(new(40, 24));
            var graph = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                transitPortals:
                [
                    new TransitPortalLink(1, "chain", start, first, 64),
                    new TransitPortalLink(1, "chain", first, goal, 64)
                ], owner: 1);
            NavigationChecks.Check(graph.TryRoute(start, goal, out long cost, out _, out _) && cost < 1024 && graph.TransitHits >= 2,
                "Chained transit links were not composed");
        });


        test("GLOBAL transit portals: ally mask admits allied portal links", () =>
        {
            var grid = NavigationBaselineScenario.Open(64, 48);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            int entry = grid.Index(new(8, 24)), exit = grid.Index(new(54, 24));
            var link = new TransitPortalLink(2, "ally", entry, exit, 256);
            var own = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                transitPortals: [link], owner: 1);
            NavigationChecks.Check(own.TryRoute(start, goal, out long ownCost, out _, out _) && own.TransitHits == 0,
                "Unowned ally portal entered without a mask");
            var ally = ZoneGraph.Build(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                transitPortals: [link], owner: 1, allyMask: 1u << 1);
            NavigationChecks.Check(ally.TryRoute(start, goal, out long allyCost, out _, out _) && allyCost < ownCost && ally.TransitHits == 1,
                "Ally mask did not admit the allied portal");
        });


        test("GLOBAL L2: the follower crosses a wall under one move per actor", () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
            using var world = new SimulationWorld(NavigationBaselineScenario.Types, grid.Width * grid.CellSize,
                grid.Height * grid.CellSize, speedPerTick: 1024, navigationGrid: grid, navigationWorkers: 4);
            var members = new[]
            {
                world.AddInitialUnit(1, grid.Center(grid.Index(new(4, 24)))),
                world.AddInitialUnit(1, grid.Center(grid.Index(new(6, 24)))),
                world.AddInitialUnit(1, grid.Center(grid.Index(new(8, 24))))
            };
            world.PrewarmGlobalNavigation();
            var target = grid.Center(grid.Index(new(58, 24)));
            NavigationChecks.Check(world.IssueGlobalRoute(members, target), "Global route was not handed to local orders");
            for (int i = 0; i < 180; i++)
            {
                world.Step();
                Separated(world);
                NavigationChecks.Check(world.Events.ToArray().All(e => e.Kind != WorldEventKind.NoRoute), "Global handoff produced NoRoute");
                NavigationChecks.Check(Poses(world).All(p => p.Order.QueuedCount == 0), "Intermediate points entered the order queue");
            }
            var end = Poses(world);
            NavigationChecks.Check(world.MovingCount == 0 && end.All(p => p.Current.X > 32 * 1024),
                $"Local group did not finish the global corridor: moving={world.MovingCount} poses=[{string.Join(";", end.Select(p => p.Current))}]");
            NavigationChecks.Check(world.Events.ToArray().All(e => e.Kind != WorldEventKind.NoRoute), "Global handoff produced NoRoute");
        });


        test("GLOBAL L2: a new global command interrupts and retargets the group", () =>
        {
            var grid = NavigationBaselineScenario.Open(64, 48);
            using var world = new SimulationWorld(NavigationBaselineScenario.Types, grid.Width * grid.CellSize,
                grid.Height * grid.CellSize, speedPerTick: 1024, navigationGrid: grid, navigationWorkers: 4);
            var members = new[]
            {
                world.AddInitialUnit(1, grid.Center(grid.Index(new(30, 20)))),
                world.AddInitialUnit(1, grid.Center(grid.Index(new(32, 22)))),
                world.AddInitialUnit(1, grid.Center(grid.Index(new(34, 24))))
            };
            world.PrewarmGlobalNavigation();
            NavigationChecks.Check(world.IssueGlobalRoute(members, grid.Center(grid.Index(new(58, 24)))), "First global route failed");
            for (int i = 0; i < 12; i++) world.Step();
            var changed = grid.Center(grid.Index(new(58, 10)));
            NavigationChecks.Check(world.IssueGlobalRoute(members, changed), "Retarget global route failed");
            for (int i = 0; i < 200; i++) { world.Step(); Separated(world); }
            var end = Poses(world);
            NavigationChecks.Check(world.MovingCount == 0 && end.All(p => p.Current.X > 32 * 1024 && Math.Abs(p.Current.Y - changed.Y) < 6 * 1024),
                $"Group did not follow the retargeted global corridor: moving={world.MovingCount} target={changed} poses=[{string.Join(";", end.Select(p => p.Current))}]");
        });

        test("GLOBAL L2: long transit-only corridor uses one Shift slot and survives a snapshot", () =>
        {
            const int size = WorldPosition.UnitsPerCell;
            const int width = 74, depth = 5;
            byte[] terrain = Enumerable.Range(0, width * depth).Select(i => (byte)(i % width % 2)).ToArray();
            var grid = new NavigationGrid(width, depth, terrain: terrain);
            var profile = new Locomotor("passage", [TerrainRule.Ground, new(true, false, 1024, 4096)]);
            var start = new WorldPosition(2 * size + 300, 2 * size + 430);
            var goal = new WorldPosition(70 * size + 311, 2 * size + 405);
            SimulationWorld Create()
            {
                var world = new SimulationWorld([new("scout", 100, locomotor: profile)], width * size, depth * size,
                    navigationGrid: grid, speedPerTick: 640);
                world.AddInitialUnit(0, start);
                return world;
            }

            using var world = Create();
            world.CaptureSnapshot();
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), start with { Y = start.Y + size })]);
            NavigationChecks.Check(world.IssueGlobalRoute([new(1)], goal, queued: true), "Shift global route was rejected");
            NavigationChecks.Check(Poses(world)[0].Order.QueuedCount == 1, "Global route occupied extra Shift slots");
            for (int i = 0; i < 15; i++) world.Step();
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            for (int i = 0; i < 230; i++)
            {
                world.Step(); restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report(), "Restored global route diverged");
                NavigationChecks.Check(world.Events.ToArray().All(e => e.Kind is not (WorldEventKind.QueueFull or WorldEventKind.NoRoute)), "Long route was rejected during movement");
            }
            NavigationChecks.Check(Poses(world)[0].Current == goal, "The follower missed the exact destination");
        });

        test("GLOBAL L2: blocking the planned gap replans from the current position", () =>
        {
            const int size = WorldPosition.UnitsPerCell;
            var grid = new NavigationGrid(22, 13, Enumerable.Range(0, 13).Where(y => y != 3 && y != 9).Select(y => new GridCell(11, y)));
            using var world = new SimulationWorld([new("scout", 100, body: BodyShape.Box(256, 256))], 22 * size, 13 * size,
                navigationGrid: grid, speedPerTick: 512);
            var scout = world.AddInitialUnit(0, grid.Center(grid.Index(new(3, 3))));
            var goal = grid.Center(grid.Index(new(18, 3)));
            NavigationChecks.Check(world.IssueGlobalRoute([scout], goal), "Global route rejected");
            for (int i = 0; i < 5; i++) world.Step();
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.BlockCell, Position: grid.Center(grid.Index(new(11, 3))))]);
            NavigationChecks.Check(world.NavigationGrid!.IsBlocked(grid.Index(new(11, 3))),
                $"Gap edit failed: {string.Join(", ", world.Events.ToArray().Select(e => e.Kind))}");
            NavigationChecks.Check(world.Events.ToArray().All(e => e.Kind != WorldEventKind.NoRoute), "Revision rejected a reachable move in the edit tick");
            bool usedSecondGap = false;
            for (int i = 0; i < 100; i++)
            {
                world.Step();
                var pos = Poses(world)[0].Current;
                if (pos.X / size == 11 && pos.Y / size == 9) usedSecondGap = true;
                NavigationChecks.Check(world.Events.ToArray().All(e => e.Kind != WorldEventKind.NoRoute), "Revision lost a reachable move");
            }
            NavigationChecks.Check(usedSecondGap && Poses(world)[0].Current == goal, $"The follower did not take the new gap: crossed={usedSecondGap}, position={Poses(world)[0].Current}, phase={Poses(world)[0].Order.Phase}");
        });

        test("GLOBAL L2: pending planning observes the tick budget across workers and restore", () =>
        {
            const int size = WorldPosition.UnitsPerCell;
            var grid = new NavigationGrid(42, 24);
            SimulationWorld Create(int workers)
            {
                var world = new SimulationWorld([new("scout", 100)], 42 * size, 24 * size, navigationGrid: grid,
                    speedPerTick: 512, navigationWorkers: workers, reverseNavigationJobs: workers > 1);
                for (int i = 0; i < 9; i++) world.AddInitialUnit(0, grid.Center(grid.Index(new(4, 3 + i * 2))));
                return world;
            }

            using var serial = Create(1);
            serial.CaptureSnapshot();
            var actors = Poses(serial).Select(p => p.Id).ToArray();
            NavigationChecks.Check(serial.IssueGlobalRoute(actors, grid.Center(grid.Index(new(32, 12)))), "Group route rejected");
            serial.Step();
            NavigationChecks.Check(Poses(serial).Count(p => p.Order.Phase == OrderPhase.Waiting) == 1, "The route preparation budget was bypassed");
            using var parallel = SimulationWorld.RestoreSnapshot(serial.CaptureSnapshot(), () => Create(4));
            serial.Step(); parallel.Step();
            NavigationChecks.Check(Poses(serial).All(p => p.Order.Phase == OrderPhase.Moving), "A waiting route did not start");
            for (int i = 0; i < 200; i++)
            {
                NavigationChecks.Check(serial.Report() == parallel.Report(), "Route publication diverged under worker order or restore");
                serial.Step(); parallel.Step();
            }
            NavigationChecks.Check(Poses(serial).All(p => p.Current == p.Order.Destination), "Group did not reach its final slots");
        });

        test("GLOBAL L2 flag: ordinary Move resolves an invalid stopping point and preserves Shift", () =>
        {
            var grid = new NavigationGrid(24, 12, [new(20, 6)]);
            WorldPosition Cell(int x, int y) => grid.Center(grid.Index(new(x, y)));
            SimulationWorld Create(bool l2)
            {
                var world = SimulationWorld.CreateWithMechanics(new() { UseGlobalRoutes = l2 }, [new("scout", 100)],
                    grid.Width * grid.CellSize, grid.Height * grid.CellSize, navigationGrid: grid, speedPerTick: 512);
                world.AddInitialUnit(0, Cell(3, 6));
                return world;
            }

            using var baseline = Create(false);
            using var l2 = Create(true);
            l2.CaptureSnapshot();
            var first = new WorldCommand(1, 0, 1, CommandKind.Move, new(1), Cell(7, 6));
            var queued = new WorldCommand(1, 0, 2, CommandKind.Move, new(1), Cell(20, 6), Queued: true);
            baseline.Step([first, queued]);
            l2.Step([first, queued]);
            NavigationChecks.Check(Poses(l2)[0].Order.QueuedCount == 1, "Normal Shift lost the pending Move");
            byte[] snapshot = l2.CaptureSnapshot();
            NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => Create(false)));
            using var copy = SimulationWorld.RestoreSnapshot(snapshot, () => Create(true));
            WorldPosition? adjusted = null;
            for (int i = 0; i < 60; i++)
            {
                baseline.Step(); l2.Step(); copy.Step();
                foreach (var entry in l2.Events)
                    if (entry.Kind == WorldEventKind.DestinationAdjusted) adjusted = entry.Position;
                NavigationChecks.Check(l2.Report() == copy.Report(), "Queued Move diverged after restore");
            }
            NavigationChecks.Check(adjusted is not null && Poses(l2)[0].Current == adjusted && Poses(baseline)[0].Current == adjusted,
                "Opt-in Move changed the resolved stopping point");
        });

        test("GLOBAL L2 flag: ordinary MoveGroup honors the route budget and reaches its assigned slots", () =>
        {
            var grid = new NavigationGrid(42, 24);
            using var world = SimulationWorld.CreateWithMechanics(new() { UseGlobalRoutes = true }, [new("scout", 100)],
                grid.Width * grid.CellSize, grid.Height * grid.CellSize, navigationGrid: grid, speedPerTick: 512);
            for (int i = 0; i < 9; i++) world.AddInitialUnit(0, grid.Center(grid.Index(new(4, 3 + i * 2))));
            world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(32, 12))))]);
            NavigationChecks.Check(Poses(world).Count(p => p.Order.Phase == OrderPhase.Waiting) == 1, "MoveGroup bypassed the L2 budget");
            var slots = Poses(world).ToDictionary(p => p.Id, p => p.Order.Destination);
            NavigationChecks.Check(slots.Values.Distinct().Count() == 9, "MoveGroup assigned duplicate slots");
            for (int i = 0; i < 180; i++) world.Step();
            NavigationChecks.Check(Poses(world).All(p => p.Current == slots[p.Id]), "MoveGroup failed to reach the assigned slots");
        });

        foreach (bool enabled in new[] { false, true })
        {
            test($"GLOBAL L2: a live transit edge resumes movement to the original target (flag={enabled})", () =>
            {
                const int size = WorldPosition.UnitsPerCell;
                var grid = new NavigationGrid(30, 14, Enumerable.Range(0, 14).Select(y => new GridCell(14, y)));
                var gate = new UnitDefinition("gate", 100, movable: false,
                    footprint: new(2, 2, [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))]),
                    transit: new("link", TransitKind.Portal, TransitSpeedMode.FixedTicks, 4));
                using var world = SimulationWorld.CreateWithMechanics(new() { UseGlobalRoutes = enabled },
                    [new("scout", 100), gate], 30 * size, 14 * size, navigationGrid: grid, speedPerTick: 512);
                var entry = world.AddInitialUnit(1, new(6 * size, 5 * size), 1);
                var exit = world.AddInitialUnit(1, new(20 * size, 5 * size), 1);
                var scout = world.AddInitialUnit(0, new(6 * size, 9 * size), 1);
                var goal = new WorldPosition(26 * size + 123, 9 * size + 111);
                if (!enabled) NavigationChecks.Check(world.IssueGlobalRoute([scout], goal), "Global transit route rejected");
                var events = new List<WorldEvent>();
                for (int i = 0; i < 90; i++)
                {
                    world.Step(enabled && i == 0 ? [new(1, 0, 1, CommandKind.Move, scout, goal)] : []);
                    events.AddRange(world.Events.ToArray());
                    var pose = Poses(world).Single(p => p.Id == scout);
                    NavigationChecks.Check(pose.Order.QueuedCount == 0, "A transit leg created another order");
                }
                NavigationChecks.Check(events.Where(e => e.Kind == WorldEventKind.TransitEntered).Select(e => e.TargetEntity).SequenceEqual([entry]) &&
                    events.Where(e => e.Kind == WorldEventKind.TransitExited).Select(e => e.TargetEntity).SequenceEqual([exit]),
                    "The follower did not use the live transit link");
                NavigationChecks.Check(Poses(world).Single(p => p.Id == scout).Current == goal, "Transit lost the final destination");
            });
        }

        test("GLOBAL middle cache: portal middle is reused for different endpoints", () =>
        {
            var grid = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
            var graph = ZoneGraph.Build(grid, NavigationBaselineScenario.Amphibious.Locomotor, NavigationSizeClass.Cell);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(33, 10));
            NavigationChecks.Check(graph.TryRoute(start, goal, out _, out _, out int[] routePortals) && routePortals.Length >= 2,
                "Terrain route did not expose a middle portal pair");
            var points = graph.Waypoints(start, goal, routePortals);
            NavigationChecks.Check(points.Length >= 3 && points[0] == grid.Center(start) && points[^1] == grid.Center(goal),
                "L2 handoff did not produce start/gate/goal waypoints");
            int start2 = grid.Index(new(5, 24)), goal2 = grid.Index(new(33, 11));
            NavigationChecks.Check(graph.TryRoute(start2, goal2, out long secondCost, out _, out _),
                "TryRoute failed for different endpoints with a shared middle");
            NavigationChecks.Check(graph.MiddleRouteHits == 1 && graph.MiddleHits >= 1,
                $"TryRoute did not use the portal middle cache: routeHits={graph.MiddleRouteHits} middleHits={graph.MiddleHits}");
            NavigationChecks.Check(secondCost > 0, "Portal middle composition returned an invalid cost");
        });

        test("GLOBAL chokepoints: chokepoints split walls without losing the exact route", () =>
        {
            var wall = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
            int start = wall.Index(new(4, 24)), goal = wall.Index(new(58, 24));
            var graph = ZoneGraph.Build(wall, NavigationBaselineScenario.Vehicle.Locomotor,
                NavigationSizeClass.Cell, chokepointClearance: 2);
            NavigationChecks.Check(graph.ZoneCount > 1 && graph.Zones.Any(z => z.IsGate), "Chokepoint split produced no gate zone");
            NavigationChecks.Check(graph.TryRoute(start, goal, out long cost, out _, out _), "Chokepoint route missing");
            NavigationChecks.Check(cost >= graph.ExactCost(start, goal), "Chokepoint route undercuts exact cost");
            var open = NavigationBaselineScenario.Open(32, 24);
            var flat = ZoneGraph.Build(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                chokepointClearance: 2);
            NavigationChecks.Check(flat.ZoneCount == 1 && !flat.Zones[0].IsGate, "Chokepoints split an open map");
        });
    }
}
