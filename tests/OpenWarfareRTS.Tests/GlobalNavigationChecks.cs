using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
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


        test("GLOBAL L2: cached global waypoints become local group orders", () =>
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
            for (int i = 0; i < 180 && world.MovingCount > 0; i++) { Separated(world); world.Step(); }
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
            for (int i = 0; i < 200 && world.MovingCount > 0; i++) { Separated(world); world.Step(); }
            var end = Poses(world);
            NavigationChecks.Check(world.MovingCount == 0 && end.All(p => p.Current.X > 32 * 1024 && Math.Abs(p.Current.Y - changed.Y) < 6 * 1024),
                $"Group did not follow the retargeted global corridor: moving={world.MovingCount} target={changed} poses=[{string.Join(";", end.Select(p => p.Current))}]");
        });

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
