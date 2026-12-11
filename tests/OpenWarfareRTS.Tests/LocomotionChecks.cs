using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class LocomotionChecks
{
    internal static ContentSource Fixture(string name) => new(name, File.ReadAllText(Path.Combine("tests/OpenWarfareRTS.Tests/Fixtures", name)));
    internal static LocomotionCatalog Catalog() => LocomotionCatalog.Load([Fixture("terrain.yaml")]);
    internal static WeaponCatalog Weapons() => WeaponCatalog.Load([Fixture("weapons.yaml")]);
    internal static UnitCatalog Units(LocomotionCatalog? terrain = null, WeaponCatalog? weapons = null) =>
        UnitCatalog.Load([Fixture("units.yaml")], terrain ?? Catalog(), weapons ?? Weapons());
    private static SimulationWorld World(NavigationGrid grid, Locomotor profile, int speed = 128, int workers = 1) =>
        new([new("unit", 100, locomotor: profile)], grid.Width * grid.CellSize, grid.Height * grid.CellSize,
            navigationGrid: grid, speedPerTick: speed, navigationWorkers: workers);
    public static void Run(Action<string, Action> test, Action<string, Action> stress)
    {
        test("Terrain catalog validates profiles and canonical gameplay fingerprints", () =>
        {
            var catalog = Catalog(); var units = Units();
            NavigationChecks.Check(catalog.Terrains.Count == 7 && catalog.Terrains[0] == "road" && catalog.Profiles.Count == 4, "Missing N1 definitions");
            NavigationChecks.Check(units.Units.Single(u => u.Id == "tank").Locomotor.Id == "tracked", "Movement binding lost");
            NavigationChecks.Check(catalog.Profiles["air"].Pathfinding == PathfindingStrategy.AirDirect &&
                units.Units.Single(u => u.Id == "fighter").Locomotor.Id == "air" &&
                units.Units.Single(u => u.Id == "tiltrotor").Locomotor.Id == "air", "Air pathfinding strategy binding lost");
            var terrain = Fixture("terrain.yaml");
            var changed = LocomotionCatalog.Load([terrain with { Text = terrain.Text.Replace("Speed: 384", "Speed: 383", StringComparison.Ordinal) }]);
            NavigationChecks.Check(units.Summary != Units(changed).Summary, "Speed change did not enter content fingerprint");
            NavigationChecks.Reject<ContentException>(() => UnitCatalog.Load([new("units", "u: {Health: {HP: 1}, Movement: {Locomotor: typo}}")], catalog));
            NavigationChecks.Reject<ArgumentException>(() => new Locomotor("p", [new(true, true, 0, 1024)]));
            NavigationChecks.Reject<ArgumentException>(() => new Locomotor("p", [new(false, true, 0, 0)]));
            NavigationChecks.Reject<ArgumentException>(() => new NavigationGrid(2, 2, terrain: [0]));
        });
        test("Terrain catalog defaults to full speed and blocks tiles with zero speed", () =>
        {
            const string yaml = """
                road: {Terrain: {Default: true}}
                sand: {Terrain: {}}
                water: {Terrain: {}}
                wheels: {Locomotor: {Terrain: {sand: {Cost: 2048}, water: {Speed: 0, CanStop: true, Cost: 1024}}}}
                tracks: {Locomotor: {}}
                """;
            var catalog = LocomotionCatalog.Load([new("terrain.yaml", yaml)]);
            var wheels = catalog.Profiles["wheels"];
            byte sand = catalog.TerrainIndex("sand"), water = catalog.TerrainIndex("water");
            NavigationChecks.Check(wheels.Rules[0] == TerrainRule.Ground &&
                wheels.Rules[sand] == new TerrainRule(true, true, 1024, 2048) &&
                wheels.Rules[water] == TerrainRule.Blocked &&
                catalog.Profiles["tracks"].Rules.All(rule => rule == TerrainRule.Ground), "Default terrain or zero speed compiled incorrectly.");
            var grid = new NavigationGrid(7, 5, terrain: Enumerable.Range(0, 35).Select(i => i % 7 == 3 ? water : (byte)0));
            var nav = new WeightedNavigator(grid, [wheels, catalog.Profiles["tracks"]], 1, 2, 4, false);
            NavigationChecks.Check(!nav.CanReach(0, 15, 19) && nav.CanReach(1, 15, 19), "Zero speed did not block travel for the right profile.");
            NavigationChecks.Reject<ContentException>(() => LocomotionCatalog.Load([new("terrain.yaml", yaml.Replace("sand: {Cost", "typo: {Cost"))]));
        });
        test("Air pathfinding: YAML selects AirDirect for fighters and tiltrotors", () =>
        {
            var units = TestContent.Manifest("topdown/game.yaml").LoadUnits();
            foreach (string id in new[] { "fighter", "tiltrotor", "missile-tiltrotor", "engineering-tiltrotor", "supply-tiltrotor" })
                NavigationChecks.Check(units.Units.Single(u => u.Id == id).Locomotor.Pathfinding == PathfindingStrategy.AirDirect,
                    "Aircraft did not use the declared air strategy: " + id);
        });
        test("Profile components distinguish water, forest, swamp and static edits", () =>
        {
            var catalog = Catalog(); var names = new[] { "infantry", "amphibious", "tracked" };
            foreach (string terrain in new[] { "water", "forest", "swamp", "mountains" })
            {
                byte type = catalog.TerrainIndex(terrain);
                var grid = new NavigationGrid(7, 5, terrain: Enumerable.Range(0, 35).Select(i => i % 7 == 3 ? type : (byte)0));
                var profiles = names.Select(n => catalog.Profiles[n]).ToArray();
                var nav = new WeightedNavigator(grid, profiles, 1, 2, 4, false);
                for (int p = 0; p < profiles.Length; p++)
                    NavigationChecks.Check(nav.CanReach(p, 15, 19) == profiles[p].Rules[type].Traverse, "Wrong profile connectivity: " + names[p] + "/" + terrain);
                if (terrain == "water")
                {
                    var blocked = grid;
                    for (int y = 0; y < 5; y++) blocked = blocked.WithBlocked(y * 7 + 3, true);
                    nav.SetGrid(blocked); NavigationChecks.Check(!nav.CanReach(1, 15, 19), "Component cache survived closed crossing");
                    nav.SetGrid(grid); NavigationChecks.Check(nav.CanReach(1, 15, 19), "Component cache failed to recover");
                }
            }
        });
        test("Reverse weighted fields match an independent Dijkstra oracle for every cell", () =>
        {
            var profile = new Locomotor("oracle", [TerrainRule.Ground, new(true, true, 512, 4096), TerrainRule.Blocked]);
            var random = new Random(461);
            for (int sample = 0; sample < 8; sample++)
            {
                byte[] terrain = Enumerable.Range(0, 63).Select(_ => (byte)random.Next(3)).ToArray(); terrain[31] = 0;
                var grid = new NavigationGrid(9, 7, terrain: terrain);
                var nav = new WeightedNavigator(grid, [profile], 1, 2, 4, false); nav.Prepare([new(0, 31)]);
                var expected = Oracle(grid, profile, 31);
                for (int cell = 0; cell < grid.CellCount; cell++)
                    NavigationChecks.Check(nav.TryCost(new(0, 31), cell, out long value) && value == expected[cell], "Oracle mismatch at " + cell);
            }
            var large = new NavigationGrid(40000, 1);
            var expensive = new Locomotor("large", [new(true, true, 1, 65536)]);
            var longNav = new WeightedNavigator(large, [expensive], 1, 1, 1, false); longNav.Prepare([new(0, 39999)]);
            NavigationChecks.Check(longNav.TryCost(new(0, 39999), 0, out long cost) && cost == 39999L * 131072 && cost > int.MaxValue, "Route price overflowed Int32");
        });
        test("Weighted keys include locomotor and FIFO budgets survive parallel completion order", () =>
        {
            var grid = new NavigationGrid(9, 7, terrain: Enumerable.Range(0, 63).Select(i => (byte)(i % 2)));
            Locomotor[] profiles = [new("a", [TerrainRule.Ground, new(true, true, 512, 4096)]), new("b", [TerrainRule.Ground, new(true, true, 1024, 1024)])];
            var a = new WeightedNavigator(grid, profiles, 1, 2, 3, false);
            var b = new WeightedNavigator(grid, profiles, 4, 2, 3, true);
            RouteRequest[] keys = [new(0, 0), new(1, 0), new(0, 62), new(1, 62)];
            var served = new HashSet<RouteRequest>();
            for (int tick = 0; tick < 8; tick++)
            {
                a.Prepare(keys); b.Prepare(keys);
                NavigationChecks.Check(a.Builds <= 2 && a.Builds == b.Builds, "Field work budget changed");
                foreach (var key in keys)
                {
                    bool found = a.TryCost(key, 31, out long x), other = b.TryCost(key, 31, out long y);
                    NavigationChecks.Check(found == other && x == y, "Parallel field/cache result changed"); if (found) served.Add(key);
                }
            }
            NavigationChecks.Check(served.Count == keys.Length, "A profile request starved");
        });
        test("World follows the cheap detour instead of smoothing through expensive swamp", () =>
        {
            byte[] terrain = new byte[11 * 7];
            for (int x = 3; x <= 7; x++) terrain[3 * 11 + x] = 1;
            var grid = new NavigationGrid(11, 7, terrain: terrain);
            var profile = new Locomotor("detour", [TerrainRule.Ground, new(true, true, 128, 16384)]);
            using var world = World(grid, profile); world.AddInitialUnit(0, new(1536, 3584));
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), new(9728, 3584))]);
            for (int tick = 1; tick < 200; tick++)
            {
                var pose = Poses(world)[0];
                NavigationChecks.Check(grid.TerrainAt(grid.CellAt(pose.Current)) == 0, "Smoothing entered the costly shortcut");
                if (world.MovingCount == 0) break;
                world.Step();
            }
            NavigationChecks.Check(Poses(world)[0].Current == new WorldPosition(9728, 3584), "Cheap detour did not arrive");
        });
        test("Physical speed is independent of route price and retains fractional movement", () =>
        {
            var grid = new NavigationGrid(8, 4, terrain: Enumerable.Repeat((byte)0, 32));
            foreach (int factor in new[] { 1024, 768, 512, 1 })
            {
                var profile = new Locomotor("speed", [new(true, true, factor, 1024)]);
                using var world = World(grid, profile); world.AddInitialUnit(0, new(1536, 1536));
                world.Step([new(1, 0, 1, CommandKind.Move, new(1), new(6656, 1536))]);
                for (int tick = 1; tick < 8; tick++) world.Step();
                NavigationChecks.Check(Poses(world)[0].Current.X == 1536 + factor, "Fractional speed lost distance: " + factor);
            }
        });
        test("Transit-only ground permits crossing, redirects goals and rejects spawning", () =>
        {
            var grid = new NavigationGrid(7, 5, terrain: Enumerable.Range(0, 35).Select(i => i % 7 == 3 ? (byte)1 : (byte)0));
            var profile = new Locomotor("bridge", [TerrainRule.Ground, new(true, false, 1024, 1024)]);
            using var world = World(grid, profile);
            NavigationChecks.Reject<ArgumentException>(() => world.AddInitialUnit(0, new(3584, 2560)));
            world.AddInitialUnit(0, new(1536, 2560));
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), new(5632, 2560))]);
            for (int i = 0; i < 40; i++) world.Step();
            NavigationChecks.Check(Poses(world)[0].Current.X == 5632, "Transit-only ground became a wall");
            world.Step([new(42, 0, 1, CommandKind.Move, new(1), new(3584, 2560)),
                new(42, 0, 2, CommandKind.Spawn, Position: new(3584, 1536))]);
            NavigationChecks.Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.DestinationAdjusted) && world.Count == 1 && profile.Rules[grid.TerrainAt(grid.CellAt(Poses(world)[0].Order.Destination))].CanStop, "Forbidden stopping position was accepted");
        });
        test("Profile-aware geometry keeps a tracked body's edge out of water", () =>
        {
            var grid = new NavigationGrid(6, 5, terrain: Enumerable.Range(0, 30).Select(i => i % 6 >= 3 ? (byte)1 : (byte)0));
            var profile = new Locomotor("land", [TerrainRule.Ground, TerrainRule.Blocked]);
            using var world = World(grid, profile);
            NavigationChecks.Reject<ArgumentException>(() => world.AddInitialUnit(0, new(3000, 1536)));
            world.AddInitialUnit(0, new(1536, 1536));
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), new(3000, 1536))]);
            NavigationChecks.Check(Poses(world)[0].Order.Destination.X < 2816 && world.Events.ToArray().Any(e => e.Kind == WorldEventKind.DestinationAdjusted), "Body entered a forbidden terrain edge");
        });
        test("Mixed groups project incompatible stop areas and preserve worker parity", () =>
        {
            var land = new Locomotor("land", [TerrainRule.Ground, TerrainRule.Blocked]);
            var amphibian = new Locomotor("amphibian", [TerrainRule.Ground, new(true, true, 512, 2048)]);
            var grid = new NavigationGrid(12, 8, terrain: Enumerable.Range(0, 96).Select(i => i % 12 >= 8 ? (byte)1 : (byte)0));
            SimulationWorld Create(int workers) {
                var w = new SimulationWorld([new("land", 100, locomotor: land), new("amphibian", 100, locomotor: amphibian)], 12288, 8192, navigationGrid: grid, navigationWorkers: workers);
                w.AddInitialUnit(0, new(1536, 2560)); w.AddInitialUnit(1, new(1536, 4608)); return w;
            }
            using var a = Create(1); using var b = Create(4);
            for (int tick = 1; tick <= 80; tick++)
            {
                WorldCommand[] commands = tick == 1 ? [new(1, 0, 1, CommandKind.MoveGroup, Position: new(9728, 3584))] :
                    tick == 2 ? [new(2, 0, 1, CommandKind.MoveGroup, Position: new(6656, 3584))] : [];
                a.Step(commands); b.Step(commands);
                if (tick == 1) NavigationChecks.Check(a.MovingCount == 2 && a.Events.ToArray().Single().Kind == WorldEventKind.DestinationAdjusted, "Incompatible group partly changed orders");
                NavigationChecks.Check(a.Report() == b.Report(), "Mixed group changed with worker count");
            }
            NavigationChecks.Check(a.MovingCount == 0, "Compatible mixed group did not finish");
        });
        test("Weighted point orders retain tick hashes with parallel and reversed field jobs", () =>
        {
            var grid = new NavigationGrid(24, 16, terrain: Enumerable.Repeat((byte)1, 384));
            Locomotor[] profiles = [new("a", [TerrainRule.Ground, new(true, true, 768, 2048)]), new("b", [TerrainRule.Ground, new(true, true, 512, 1536)])];
            SimulationWorld Create(int workers, bool reverse)
            {
                var world = new SimulationWorld(profiles.Select((p, i) => new UnitDefinition("u" + i, 100, locomotor: p)),
                    24576, 16384, navigationGrid: grid, navigationWorkers: workers, reverseNavigationJobs: reverse);
                for (int i = 0; i < 8; i++) world.AddInitialUnit(i % 2, new(2560 + i % 4 * 2048, 2560 + i / 4 * 2048));
                return world;
            }
            using var a = Create(1, false); using var b = Create(4, true);
            for (int tick = 1; tick <= 64; tick++)
            {
                WorldCommand[] commands = tick == 1 ? [new(1, 0, 1, CommandKind.MoveAll, Position: new(20992, 12800))] : [];
                a.Step(commands); b.Step(commands);
                NavigationChecks.Check(a.Report() == b.Report(), "Weighted world/field publication changed with workers");
                if (tick == 1) NavigationChecks.Check(a.NavigationBuiltFields == 2, "Expected one shared field per locomotor");
            }
        });
        test("Clicking the current transit cell resolves a legal stopping point", () =>
        {
            var grid = new NavigationGrid(7, 5, terrain: Enumerable.Range(0, 35).Select(i => i % 7 == 3 ? (byte)1 : (byte)0));
            var profile = new Locomotor("bridge", [TerrainRule.Ground, new(true, false, 1024, 1024)]);
            using var world = World(grid, profile); world.AddInitialUnit(0, new(1536, 2560));
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), new(5632, 2560))]);
            for (int i = 1; i < 13; i++) world.Step();
            var position = Poses(world)[0].Current;
            NavigationChecks.Check(grid.TerrainAt(grid.CellAt(position)) == 1, "Fixture did not reach transit ground");
            world.Step([new(14, 0, 1, CommandKind.Move, new(1), position)]);
            NavigationChecks.Check(world.MovingCount == 1 && Poses(world)[0].Current != position && world.Events.ToArray().Any(e => e.Kind == WorldEventKind.DestinationAdjusted), "Illegal endpoint stopped a unit on transit ground");
        });
        test("Queued group legs turn early through a shared tree for the next destination", () =>
        {
            const int width = 24, height = 19, cell = WorldPosition.UnitsPerCell;
            var grid = new NavigationGrid(width, height,
                Enumerable.Range(0, height).Where(y => y is < 11 or > 15).Select(y => new GridCell(11, y)),
                terrain: Enumerable.Repeat((byte)0, width * height));
            var profile = new Locomotor("queue", [TerrainRule.Ground]);
            SimulationWorld Create(int workers = 1, bool reverse = false)
            {
                var world = new SimulationWorld([new("u", 100, locomotor: profile)], width * cell, height * cell,
                    navigationGrid: grid, speedPerTick: 160, navigationWorkers: workers, reverseNavigationJobs: reverse);
                world.AddInitialUnit(0, Point(6, 8), 1);
                world.AddInitialUnit(0, Point(4, 9), 1);
                world.AddInitialUnit(0, Point(2, 7), 1);
                return world;
            }

            WorldCommand[] commands =
            [
                new(1, 0, 1, CommandKind.MoveGroup, Position: Point(8, 8)),
                new(1, 0, 2, CommandKind.MoveGroup, Position: Point(17, 8), Queued: true)
            ];
            using var world = Create();
            using var parallel = Create(4, true);
            world.Step(commands);
            parallel.Step(commands);
            var positions = Poses(world);
            var firstCohort = positions[0].Guide!.Value.Cohort;
            int builds = world.GroupRouteBuilds, cold = 0, warmEarly = 0;
            var switched = new HashSet<EntityId>();
            var final = new HashSet<WorldPosition>();
            SimulationWorld? restored = null;
            try
            {
                for (int tick = 2; tick < 380; tick++)
                {
                    world.Step(); parallel.Step(); restored?.Step();
                    builds += world.GroupRouteBuilds;
                    NavigationChecks.Check(world.Report() == parallel.Report(), "Worker order changed formation queue state.");
                    if (restored is not null)
                        NavigationChecks.Check(world.Report() == restored.Report(), "Snapshot lost ready trees or queued leg state.");
                    if (world.GroupRouteBuilds > 0 && restored is null)
                        restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(4, true));

                    var after = Poses(world);
                    for (int i = 0; i < after.Length; i++)
                    {
                        if (positions[i].Guide is not { } previous || previous.Cohort != firstCohort ||
                            after[i].Guide is not { } next || next.Cohort == firstCohort || !switched.Add(after[i].Id)) continue;
                        final.Add(next.Position);
                        if (positions[i].Current == previous.Position) cold++;
                        else
                        {
                            long dx = positions[i].Current.X - previous.Position.X, dy = positions[i].Current.Y - previous.Position.Y;
                            NavigationChecks.Check(dx * dx + dy * dy <= cell * cell / 4 && world.GroupRouteBuilds == 0,
                                "The early transition cut the corner too far or built a new tree.");
                            warmEarly++;
                        }
                    }
                    positions = after;
                    if (switched.Count == 3 && world.MovingCount == 0) break;
                }
            }
            finally { restored?.Dispose(); }
            NavigationChecks.Check(switched.Count == 3 && cold > 0 && warmEarly > 0 && builds == 1 &&
                final.Count == 3 && positions.Select(p => p.Current).ToHashSet().SetEquals(final),
                $"Expected distinct final slots and one reusable tree, with cold and warm transitions. Cold={cold}, warm={warmEarly}, trees={builds}.");

            static WorldPosition Point(int x, int y) => new(x * cell + cell / 2, y * cell + cell / 2);
        });
        stress("10000 weighted group members share terrain trees instead of individual global fields", () =>
        {
            var catalog = Units(); var ground = catalog.Locomotion!;
            var grid = new NavigationGrid(240, 132, terrain: Enumerable.Range(0, 240 * 132).Select(i =>
                i % 240 is >= 115 and <= 122 && i / 240 is not (>= 64 and <= 68) ? ground.TerrainIndex("mud") : (byte)0));
            using var world = new SimulationWorld(catalog.Units, 240 * 1024, 132 * 1024, initialCapacity: 10000, navigationGrid: grid);
            int[] types = new[] { "amphibian", "infantry", "tank" }.Select(id => catalog.Units.ToList().FindIndex(u => u.Id == id)).ToArray();
            for (int i = 0; i < 10000; i++) world.AddInitialUnit(types[i % types.Length], new((i % 100 + 4) * 1024 + 512, (i / 100 + 4) * 1024 + 512));
            int trees = 0, fields = 0; double elapsed = 0; var samples = new double[8]; long allocated = GC.GetTotalAllocatedBytes(true);
            for (int tick = 1; tick <= 8; tick++)
            {
                var commands = tick == 1 ? new WorldCommand[] { new(1, 0, 1, CommandKind.MoveGroup, Position: new(190 * 1024 + 512, 66 * 1024 + 512)) } : [];
                long start = System.Diagnostics.Stopwatch.GetTimestamp(); world.Step(commands);
                samples[tick - 1] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                elapsed += samples[tick - 1];
                trees += world.GroupRouteBuilds; fields += world.NavigationBuiltFields;
            }
            allocated = GC.GetTotalAllocatedBytes(true) - allocated;
            NavigationChecks.Check(trees == 3 && fields == 0 && world.MovingCount == 10000, "Weighted group built per-unit global fields or lost members");
            Console.WriteLine("OPENRTS_N1_SAMPLE:" + System.Text.Json.JsonSerializer.Serialize(new { Entities = 10000, Ticks = 8, Trees = trees, Fields = fields, StepMilliseconds = elapsed, TickMilliseconds = samples, AllocatedBytes = allocated }));
        });
    }

    // Deliberately slow O(V²) oracle, independent of the production priority queue/cache/path extraction.
    private static long[] Oracle(NavigationGrid grid, Locomotor profile, int goal)
    {
        var costs = Enumerable.Repeat(long.MaxValue, grid.CellCount).ToArray(); var done = new bool[costs.Length]; costs[goal] = 0;
        while (true)
        {
            int best = -1;
            for (int i = 0; i < costs.Length; i++) if (!done[i] && costs[i] != long.MaxValue && (best < 0 || costs[i] < costs[best])) best = i;
            if (best < 0) return costs;
            done[best] = true;
            for (int next = 0; next < costs.Length; next++)
            {
                if (Math.Abs(best % grid.Width - next % grid.Width) + Math.Abs(best / grid.Width - next / grid.Width) != 1 ||
                    grid.IsBlocked(next) || !profile.Rules[grid.TerrainAt(next)].Traverse) continue;
                long cost = costs[best] + profile.Rules[grid.TerrainAt(best)].Cost + profile.Rules[grid.TerrainAt(next)].Cost;
                costs[next] = Math.Min(costs[next], cost);
            }
        }
    }
}
