using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class GlobalNavigationCacheChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("GLOBAL cache: prewarm builds topology once and repeated routes hit", () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            var cache = new GlobalNavigationCache();
            cache.Prewarm([new("current", grid, true)], NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            NavigationChecks.Check(cache.GraphBuilds == 1 && cache.GraphCount == 1, "Prewarm did not build one stable graph");
            var first = cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            for (int i = 0; i < 32; i++)
            {
                var repeated = cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
                NavigationChecks.Check(repeated == first, "Repeated route changed while the map revision stayed stable");
            }
            NavigationChecks.Check(cache.RouteMisses == 1 && cache.RouteHits == 32 && cache.GraphBuilds == 1,
                $"Route cache stats are wrong: misses={cache.RouteMisses} hits={cache.RouteHits} builds={cache.GraphBuilds}");
        });

        test("GLOBAL cache: movement profile and size class have independent weights", () =>
        {
            var water = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
            int start = water.Index(new(4, 24)), goal = water.Index(new(58, 24));
            var cache = new GlobalNavigationCache();
            var tracked = cache.Query(water, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            var amphibious = cache.Query(water, NavigationBaselineScenario.Amphibious.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(tracked.Found && amphibious.Found && tracked.Cost != amphibious.Cost,
                "Different movement profiles reused one weight set");
            NavigationChecks.Check(cache.GraphBuilds == 2, "Profile-specific graphs were not cached separately");
            var wall = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
            int wallStart = wall.Index(new(4, 24)), wallGoal = wall.Index(new(58, 24));
            var small = cache.Query(wall, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, wallStart, wallGoal);
            var large = cache.Query(wall, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.DoubleCell, wallStart, wallGoal);
            var smallGraph = cache.Get(wall, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            var largeGraph = cache.Get(wall, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.DoubleCell);
            NavigationChecks.Check(small.Found && large.Found && smallGraph.OpenCells != largeGraph.OpenCells,
                "Size classes reused one clearance/weight set");
            NavigationChecks.Check(cache.GraphBuilds == 4, "Size-class graphs were not cached separately");
        });

        test("GLOBAL cache: bridge states stay cached and AI can compare current/potential", () =>
        {
            var open = NavigationBaselineScenario.WaterBridge(64, 48, 28, 38, 20, 5);
            int start = open.Index(new(4, 24)), goal = open.Index(new(58, 24));
            var broken = open;
            for (int y = 20; y < 25; y++) broken = broken.WithBlocked(broken.Index(new(33, y)), true);
            var cache = new GlobalNavigationCache();
            var states = new[] { new GlobalRouteState("current", open, true), new GlobalRouteState("broken", broken) };
            var results = cache.QueryStates(states, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(results.Length == 2 && results[0].Route.Found && !results[1].Route.Found, "Bridge state cache lost the current or broken route");
            NavigationChecks.Check(cache.GraphBuilds == 2 && cache.GraphCount == 2, "Bridge states did not build two stable graphs");
            var currentOnly = cache.Query(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(currentOnly.Found, "Player/current path was not available after AI saw both states");
            var repaired = broken;
            for (int y = 20; y < 25; y++) repaired = repaired.WithBlocked(repaired.Index(new(33, y)), false);
            var repairedRoute = cache.Query(repaired, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(repairedRoute.Found, "Repaired bridge did not get a new reachable revision");
            NavigationChecks.Check(cache.GraphCount == 3, "Repair erased cached bridge states");
        });

        test("GLOBAL cache: a building revision misses only its graph, old states remain", () =>
        {
            var open = NavigationBaselineScenario.Open(64, 48);
            int start = open.Index(new(4, 24)), goal = open.Index(new(56, 24));
            var cache = new GlobalNavigationCache();
            var before = cache.Query(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            var blocked = open.WithBlocked(open.Index(new(32, 24)), true);
            var after = cache.Query(blocked, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(before.Found && after.Found, "Building revision lost a reachable detour");
            NavigationChecks.Check(after.Cost > before.Cost, "Building did not change the global route cost");
            var oldAgain = cache.Query(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(oldAgain == before, "Old map revision was not retained");
            NavigationChecks.Check(cache.GraphBuilds == 2 && cache.GraphCount == 2 && cache.RouteHits == 1,
                "Revision cache did not keep a stable old state");
        });

        test("GLOBAL cache: repeated group objectives use the same route cache", () =>
        {
            var grid = NavigationBaselineScenario.Wall(64, 48, 32, 22, 3);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            var cache = new GlobalNavigationCache();
            cache.Prewarm([new("current", grid)], NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            for (int group = 0; group < 64; group++)
                NavigationChecks.Check(cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor,
                    NavigationSizeClass.Cell, start, goal).Found, "Group objective was rejected");
            NavigationChecks.Check(cache.RouteMisses == 1 && cache.RouteHits == 63,
                "Repeated group objectives did not hit the route cache");
        });



        test("GLOBAL cache: transit links are owner/state scoped and reused", () =>
        {
            var grid = NavigationBaselineScenario.Open(64, 48);
            int start = grid.Index(new(4, 24)), goal = grid.Index(new(58, 24));
            int entry = grid.Index(new(8, 24)), exit = grid.Index(new(54, 24));
            var link = new TransitPortalLink(1, "blue", entry, exit, 256);
            var options = new GlobalGraphOptions(Owner: 1, Network: "blue", PortalState: "open");
            var cache = new GlobalNavigationCache();
            var first = cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                start, goal, options, transitPortals: [link]);
            var second = cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                start, goal, options, transitPortals: [link]);
            NavigationChecks.Check(first.Found && second.Cost == first.Cost && cache.RouteHits == 1,
                "Owner-scoped transit route was not cached");
            var enemy = cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell,
                start, goal, options with { Owner = 2 }, transitPortals: [link]);
            NavigationChecks.Check(enemy.Found && enemy.Cost > first.Cost && cache.GraphBuilds == 2,
                "Foreign transit link was not isolated in the global cache");
        });

        test("GLOBAL cache: owner, network and portal state are part of the key", () =>
        {
            var grid = NavigationBaselineScenario.Open(32, 24);
            var cache = new GlobalNavigationCache();
            var blue = new GlobalGraphOptions(Owner: 1, Network: "blue-portals", PortalState: "open");
            var red = blue with { Owner = 2, Network = "red-portals" };
            cache.Get(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, blue);
            cache.Get(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, blue);
            cache.Get(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, red);
            NavigationChecks.Check(cache.GraphBuilds == 2 && cache.GraphCount == 2 && cache.GraphHits == 1,
                "Owner/network/portal state did not isolate global cache entries");
            var state = new GlobalRouteState("blue-open", grid, true, Owner: 1, Network: "blue-portals", PortalState: "open");
            int start = grid.Index(new(3, 3)), goal = grid.Index(new(28, 20));
            var route = cache.QueryState(state, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(route.Route.Found && route.Current, "Owner-aware global state did not route");
        });


        test("GLOBAL cache: Gameplay prewarm builds profiles before first query", () =>
        {
            var grid = NavigationBaselineScenario.Open(32, 24);
            using var world = new SimulationWorld(NavigationBaselineScenario.Types, grid.Width * grid.CellSize,
                grid.Height * grid.CellSize, navigationGrid: grid, navigationWorkers: 1);
            int built = world.PrewarmGlobalNavigation();
            NavigationChecks.Check(built >= 3 && world.GlobalNavigation.GraphCount == built && world.GlobalNavigation.GraphBuilds == built,
                "Gameplay prewarm did not build the global profile/class graphs");
        });

        test("GLOBAL cache: LRU keeps current pinned and evicts old potential states", () =>
        {
            var open = NavigationBaselineScenario.Open(32, 24);
            var first = open.WithBlocked(open.Index(new(10, 10)), true);
            var second = open.WithBlocked(open.Index(new(20, 12)), true);
            var cache = new GlobalNavigationCache(graphCapacity: 2, routeCapacity: 4);
            cache.Get(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, current: true);
            cache.Get(first, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            cache.Get(second, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            NavigationChecks.Check(cache.GraphCount == 2 && cache.GraphEvictions == 1 && cache.PinnedGraphCount == 1,
                "LRU did not evict one unpinned graph");
            cache.Get(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, current: true);
            NavigationChecks.Check(cache.GraphHits > 0, "Pinned current graph was not retained");
            NavigationChecks.Check(cache.Unpin(open, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell) &&
                cache.PinnedGraphCount == 0, "Current graph could not be unpinned after replacement");
            cache.Get(first, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell);
            NavigationChecks.Check(cache.GraphCount == 2 && cache.GraphEvictions == 2,
                "Re-requesting an evicted state did not rebuild under the LRU budget");
        });

        test("GLOBAL cache: route LRU evicts old start/goal pairs independently", () =>
        {
            var grid = NavigationBaselineScenario.Open(32, 24);
            var cache = new GlobalNavigationCache(graphCapacity: 2, routeCapacity: 2);
            int start = grid.Index(new(2, 2));
            foreach (int goal in new[] { grid.Index(new(28, 2)), grid.Index(new(28, 12)), grid.Index(new(28, 20)) })
                cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, goal);
            NavigationChecks.Check(cache.RouteCount == 2 && cache.RouteEvictions == 1 && cache.RouteMisses == 3,
                "Route LRU did not evict the oldest objective");
            cache.Query(grid, NavigationBaselineScenario.Vehicle.Locomotor, NavigationSizeClass.Cell, start, grid.Index(new(28, 20)));
            NavigationChecks.Check(cache.RouteHits == 1, "Most recent route objective did not hit after LRU");
        });
    }
}
