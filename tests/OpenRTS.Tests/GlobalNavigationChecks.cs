using OpenRTS.Core.Navigation;
using OpenRTS.Samples;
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


        test("GLOBAL middle cache: portal middle is reused for different endpoints", () =>
        {
            var grid = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
            var graph = ZoneGraph.Build(grid, NavigationBaselineScenario.Amphibious.Locomotor, NavigationSizeClass.Cell);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(33, 10));
            NavigationChecks.Check(graph.TryRoute(start, goal, out _, out _, out int[] routePortals) && routePortals.Length >= 2,
                "Terrain route did not expose a middle portal pair");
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
