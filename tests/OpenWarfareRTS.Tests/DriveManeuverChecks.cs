using System.Buffers.Binary;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

internal static class DriveManeuverChecks
{
    private const int Cell = WorldPosition.UnitsPerCell;
    private static readonly string[] Vehicles = ["supply-truck", "radar-buggy"];

    public static void Run(Action<string, Action> test)
    {
        test("Drive maneuver: chassis turn and reverse with their original terrain access in both catalogs", VerifyChassis);
        test("Drive maneuver: the 3D engineer waits in a pocket until an APC passes in a one-cell lane", () => VerifyVehicleYield(1));
        test("Drive maneuver: a 3D engineer on HoldPosition yields only after Stop", () => VerifyVehicleYield(1, hold: true));
        test("Drive maneuver: oversized vehicles yield in a two-cell lane", () => VerifyVehicleYield(2));
        test("Drive maneuver: vehicle and ship U-turn widths survive a snapshot on open terrain", VerifyStartTurns);
        test("Drive maneuver: a blocked return to the route rules out a start arc", VerifyBlockedExit);
        test("Drive maneuver: excess simultaneous starts pivot immediately and stay on route", VerifyStartBudget);
        test("Drive maneuver: a neighbour or a late obstruction cancels the start arc", VerifyTraffic);
        test("Drive maneuver: wheeled vehicles and tank turn out of a one-cell dead end", () => VerifyTurns(elbow: false));
        test("Drive maneuver: wheeled vehicles and tank turn through a one-cell L-shaped passage", () => VerifyTurns(elbow: true));
        test("Drive maneuver: profiles without pivot retain the reverse phase across restore", () =>
        {
            VerifyTurns(elbow: false, strict: true);
            VerifyTurns(elbow: true, strict: true);
        });
        test("Drive maneuver: both wheeled vehicles wait while the bridge exit is occupied", VerifyBridge);
    }

    private static void VerifyChassis()
    {
        var iso = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var three = GameManifest.Load("sandbox3d/game.yaml").LoadUnits();
        Verify(iso, "wheeled", "tracked", "shield-truck", "stealth-truck", "mobile-aa", "howitzer", "mlrs", "tomahawk", "scud");
        Verify(iso, "wheeled", "amphibious", "engineer", "construction-engineer");
        Verify(iso, "tracked-tank", "amphibious", "apc-mg", "apc-rocket");
        Verify(three, "wheeled", "vehicle", "radar-buggy", "match-radar-buggy", "engineer", "match-engineer",
            "stealth-truck", "ridge-howitzer", "howitzer");
        Verify(three, "tracked-tank", "vehicle", "apc", "match-apc", "terrain-apc");
        Verify(three, "tracked-tank", "amphibious", "amphibious-apc");

        static void Verify(UnitCatalog catalog, string drive, string terrain, params string[] names)
        {
            var profiles = catalog.Locomotion!;
            var water = profiles.TerrainIndex("water");
            bool crossesWater = terrain == "amphibious";
            var grid = new NavigationGrid(16, 16, terrain: Enumerable.Range(0, 256)
                .Select(i => crossesWater && i / 16 is 8 or 9 ? water : (byte)0));
            var start = Point(8, 5);
            var goal = Point(8, 12);
            foreach (string name in names)
            {
                var unit = catalog.Units.Single(u => u.Id == name);
                NavigationChecks.Check(unit.Locomotor.Drive == profiles.Profiles[drive].Drive &&
                    unit.Locomotor.Rules.SequenceEqual(profiles.Profiles[terrain].Rules),
                    $"{name} has the wrong chassis or terrain rules.");
                using var world = new SimulationWorld(catalog.Units, 16 * Cell, 16 * Cell, navigationGrid: grid);
                var id = world.AddInitialUnit(catalog.Units.IndexOf(unit), start);
                world.Step([new(1, 0, 1, CommandKind.Move, id, goal)]);
                var first = Pose(world, id);
                NavigationChecks.Check(first.Presentation.BodyFacing.X != 0 &&
                    (drive == "wheeled" ? first.Current.Y < start.Y : first.Current == start),
                    $"{name} did not start with the expected turn.");
                while (world.Tick < 120 && Pose(world, id).Current != goal) world.Step();
                NavigationChecks.Check(Pose(world, id).Current == goal, $"{name} could not reach the far side.");
                var back = Point(8, 11);
                world.Step([new(world.Tick + 1, 0, 2, CommandKind.Move, id, back)]);
                while (world.Tick < 160 && Pose(world, id).Current != back) world.Step();
                var final = Pose(world, id);
                NavigationChecks.Check(final.Current == back && final.Presentation.BodyFacing.Y > 0,
                    $"{name} did not reverse to a nearby point.");
            }
        }
    }

    private static void VerifyVehicleYield(int width, bool hold = false)
    {
        var catalog = GameManifest.Load("sandbox3d/game.yaml").LoadUnits();
        var units = catalog.Units.ToList();
        if (width == 2)
        {
            // Keep the original multi-cell regression case independent of the playable vehicles' radii.
            var profiles = catalog.Locomotion!.Profiles;
            units = [
                new("match-engineer", 100, locomotor: profiles["wheeled"], body: BodyShape.Circle(850)),
                new("match-apc", 100, locomotor: profiles["tracked-tank"], body: BodyShape.Circle(800))
            ];
        }
        bool Open(int x, int y) => width == 1
            ? y == 4 || x == 7 && y == 3
            : y is 4 or 5 || x is 6 or 7 && y is 2 or 3;
        var blocked = from y in Enumerable.Range(0, 8) from x in Enumerable.Range(0, 14)
                      where !Open(x, y) select new GridCell(x, y);
        var grid = new NavigationGrid(14, 8, blocked);
        using var world = new SimulationWorld(units, 14 * Cell, 8 * Cell, navigationGrid: grid);
        WorldPosition Lane(int x) => width == 1 ? Point(x, 4) : new(x * Cell, 5 * Cell);
        var home = Lane(7);
        var goal = Lane(12);
        var builder = world.AddInitialUnit(units.FindIndex(u => u.Id == "match-engineer"), home, 1);
        var apc = world.AddInitialUnit(units.FindIndex(u => u.Id == "match-apc"), Lane(2), 1);
        var move = new WorldCommand(1, 0, 1, CommandKind.Move, apc, goal);
        if (hold)
        {
            world.Step([move, new(1, 0, 2, CommandKind.HoldPosition, builder)]);
            while (world.Tick < 96)
            {
                world.Step();
                var guard = Pose(world, builder);
                NavigationChecks.Check(guard.Current == home && guard.Order.Kind == UnitActionKind.HoldPosition,
                    $"The engineer left its held post at tick {world.Tick}: {guard.Current}, {guard.Order.Kind}.");
            }
            NavigationChecks.Check(Pose(world, apc).Current.X < home.X, "The APC passed a held one-cell lane.");
            world.Step([new(world.Tick + 1, 0, 3, CommandKind.Stop, builder)]);
        }
        else world.Step([move]);
        bool yielded = false;
        while (world.Tick < 240 && world.MovingCount > 0)
        {
            yielded |= Pose(world, builder).Current.Y < 4 * Cell;
            world.Step();
        }
        NavigationChecks.Check(yielded && Pose(world, apc).Current == goal && Pose(world, builder).Current == home,
            $"The APC and engineer did not clear the lane: {Pose(world, apc).Current}, {Pose(world, builder).Current}.");
    }

    private static void VerifyStartTurns()
    {
        var iso = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var three = GameManifest.Load("sandbox3d/game.yaml").LoadUnits();
        var start = Point(8, 5);
        var goal = Point(8, 12);
        foreach (var (name, radius) in new[] { ("supply-truck", 768), ("radar-buggy", 768), ("match-truck", 768),
            ("escort-corvette", 1024), ("faceted-frigate", 1536), ("faceted-destroyer", 2048) })
        {
            var catalog = name == "match-truck" ? three : iso;
            int type = catalog.Units.ToList().FindIndex(unit => unit.Id == name);
            bool ship = radius >= Cell;
            byte terrain = ship ? catalog.Locomotion!.TerrainIndex("water") : (byte)0;
            SimulationWorld Create(int workers, bool reverse)
            {
                var grid = new NavigationGrid(16, 16, terrain: Enumerable.Repeat(terrain, 16 * 16));
                var result = new SimulationWorld(catalog.Units, 16 * Cell, 16 * Cell, navigationGrid: grid,
                    navigationWorkers: workers, reverseNavigationJobs: reverse);
                result.AddInitialUnit(type, start);
                return result;
            }
            using var world = Create(1, false);
            world.CaptureSnapshot();
            var id = new EntityId(1);
            world.Step([new(1, 0, 1, CommandKind.Move, id, goal)]);
            var first = Pose(world, id);
            NavigationChecks.Check(first.Current.Y < start.Y && (ship || first.Presentation.BodyFacing.X != 0),
                $"{name} did not steer forward from rest.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(4, true));
            int width = 0;
            while (world.Tick < (ship ? 200 : 110) && Pose(world, id).Current != goal)
            {
                world.Step();
                restored.Step();
                var pose = Pose(world, id);
                NavigationChecks.Check(restored.Report() == world.Report() && Pose(restored, id) == pose,
                    $"{name} lost its arc on restore at tick {world.Tick}.");
                var heading = pose.Presentation.BodyFacing;
                long dot = (long)(pose.Current.X - pose.Previous.X) * heading.X +
                    (long)(pose.Current.Y - pose.Previous.Y) * heading.Y;
                NavigationChecks.Check(dot > 0, $"{name} pivoted or backed up during an open turn at tick {world.Tick}.");
                width = Math.Max(width, Math.Abs(pose.Current.X - start.X));
            }
            NavigationChecks.Check(Pose(world, id).Current == goal && Math.Abs(width - 2 * radius) <= (ship ? radius / 4 : Cell / 10),
                $"{name} missed the goal or exceeded the expected turn width, measured {width}.");
        }
    }

    private static void VerifyStartBudget()
    {
        var truck = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units.Single(u => u.Id == "supply-truck");
        using var world = new SimulationWorld([truck], 52 * Cell, 16 * Cell, navigationGrid: new(52, 16));
        var starts = Enumerable.Range(0, 12).Select(i => Point(4 + 4 * i, 5)).ToArray();
        var orders = starts.Select((p, i) => new WorldCommand(1, 0, i + 1, CommandKind.Move,
            world.AddInitialUnit(0, p), p with { Y = p.Y + 7 * Cell })).ToArray();
        world.Step(orders);
        var poses = NavigationChecks.Poses(world);
        var pivoting = poses.Where(p => p.Current == p.Previous).Select(p => p.Id).ToHashSet();
        NavigationChecks.Check(pivoting.Count == 4 && poses.All(p => p.Presentation.BodyFacing != p.Presentation.PreviousBodyFacing),
            "Expected eight start arcs and four immediate pivots.");
        while (world.Tick < 90)
        {
            world.Step();
            foreach (var pose in NavigationChecks.Poses(world))
                if (pivoting.Contains(pose.Id))
                    NavigationChecks.Check(pose.Current.X == pose.Previous.X, "Retried the arc after the budget reset.");
        }
        NavigationChecks.Check(NavigationChecks.Poses(world).All(p => p.Current.Y == Point(4, 12).Y),
            "Some simultaneous starts failed to reach their goals.");
    }

    private static void VerifyBlockedExit()
    {
        var truck = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units.Single(u => u.Id == "supply-truck");
        var start = Point(8, 5);
        var goal = Point(8, 12);
        // The turning area is clear, but either tangent back to the waypoint would clip a tree.
        var grid = new NavigationGrid(16, 16, [new(7, 9), new(9, 9)]);
        using var world = new SimulationWorld([truck], 16 * Cell, 16 * Cell, navigationGrid: grid);
        var id = world.AddInitialUnit(0, start);
        world.Step([new(1, 0, 1, CommandKind.Move, id, goal)]);
        NavigationChecks.Check(Pose(world, id).Current == start, "Started a turn with no clear exit.");
        while (world.Tick < 75 && Pose(world, id).Current != goal)
        {
            world.Step();
            NavigationChecks.Check(Pose(world, id).Current.X == start.X, "Left the clear lane between trees.");
        }
        NavigationChecks.Check(Pose(world, id).Current == goal, "Failed to pass between the trees.");
    }

    private static void VerifyTraffic()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var truck = catalog.Units.Single(u => u.Id == "supply-truck");
        var obstacle = new UnitDefinition("parked", 100, movable: false);
        var start = Point(8, 5);
        var goal = Point(8, 12);
        foreach (bool late in new[] { false, true })
        {
            using var world = new SimulationWorld([truck, obstacle], 16 * Cell, 16 * Cell, navigationGrid: new(16, 16));
            var id = world.AddInitialUnit(0, start);
            var occupied = Point(7, 4);
            if (!late) world.AddInitialUnit(1, occupied);
            world.Step([new(1, 0, 1, CommandKind.Move, id, goal)]);
            NavigationChecks.Check((Pose(world, id).Current != start) == late, "The initial traffic check chose the wrong turn.");
            bool pivoted = false;
            while (world.Tick < 100 && Pose(world, id).Current != goal)
            {
                if (late && world.Tick == 3)
                    world.Step([new(4, 0, 1, CommandKind.Spawn, Position: occupied, UnitType: 1)]);
                else world.Step();
                var pose = Pose(world, id);
                pivoted |= pose.Current == pose.Previous && pose.Presentation.BodyFacing != pose.Presentation.PreviousBodyFacing;
                NavigationChecks.Check(!BodyGeometry.Overlap(pose.Previous, pose.Current, truck.Body, occupied, occupied, obstacle.Body),
                    "The truck hit the parked unit.");
            }
            NavigationChecks.Check(world.Count == 2 && pivoted && Pose(world, id).Current == goal,
                $"The truck did not recover from traffic (late={late}).");
        }
    }

    private static void VerifyTurns(bool elbow, bool strict = false)
    {
        const int size = 14;
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        bool Open(int x, int y) => y >= 3 && (!strict
            ? x == 5 || elbow && y == 3 && x is >= 6 and <= 12
            : elbow
            ? x is >= 4 and <= 6 || y <= 4 && x is >= 7 and <= 12
            : x is >= 4 and <= 7);
        var blocked = from y in Enumerable.Range(0, size) from x in Enumerable.Range(0, size) where !Open(x, y) select new GridCell(x, y);
        var grid = new NavigationGrid(size, size, blocked);
        var destination = elbow ? Point(11, strict ? 4 : 3) : Point(5, 11);

        foreach (string name in strict ? Vehicles : [.. Vehicles, "tank"])
        {
            int type = catalog.Units.ToList().FindIndex(unit => unit.Id == name);
            var profile = catalog.Units[type].Locomotor;
            if (strict) profile = profile.WithDrive(new(128, 48, 16, 20, 32, 768, 1536));
            var start = new WorldPosition(5 * Cell + Cell / (strict ? 4 : 2), 3 * Cell + profile.Body.HalfHeight + 12);
            using var world = Create(1, false);
            world.CaptureSnapshot();
            var id = new EntityId(1);
            world.Step([new(1, 0, 1, CommandKind.Move, id, destination)]);
            SimulationWorld? restored = null;
            bool reversed = false, pivoted = false;
            try
            {
                for (int tick = 0; tick < 240; tick++)
                {
                    var pose = Pose(world, id);
                    CheckStep(name, grid, profile, pose);
                    var heading = pose.Presentation.BodyFacing;
                    bool backing = (long)(pose.Current.X - pose.Previous.X) * heading.X +
                        (long)(pose.Current.Y - pose.Previous.Y) * heading.Y < 0;
                    reversed |= backing;
                    pivoted |= pose.Current == pose.Previous && heading != pose.Presentation.PreviousBodyFacing;
                    if (!strict && tick == 6)
                        NavigationChecks.Check(pose.Current != start, $"{name}: pivot took more than six ticks.");
                    if ((strict ? backing : pivoted) && restored is null)
                    {
                        var snapshot = world.CaptureSnapshot();
                        // v26 introduced maneuver state. Other catalog features can require a newer envelope.
                        NavigationChecks.Check(BinaryPrimitives.ReadInt32LittleEndian(snapshot.AsSpan(13)) >= 26,
                            $"{name}: snapshot cannot store a reverse maneuver.");
                        restored = SimulationWorld.RestoreSnapshot(snapshot, () => Create(4, true));
                    }
                    if (restored is not null)
                        NavigationChecks.Check(restored.Report() == world.Report() && Pose(restored, id) == pose,
                            $"{name}: restored phase diverged at tick {world.Tick}.");
                    if (pose.Current == destination) break;
                    world.Step();
                    restored?.Step();
                }
                var final = Pose(world, id);
                NavigationChecks.Check(final.Current == destination, $"{name}: did not reach {destination}; stopped at {final.Current} with {final.Presentation.BodyFacing}.");
                NavigationChecks.Check(restored is not null && (strict ? reversed && !pivoted : pivoted && !reversed),
                    $"{name}: failed to restore the expected turn (strict={strict}).");
            }
            finally { restored?.Dispose(); }

            SimulationWorld Create(int workers, bool reverseJobs)
            {
                var result = new SimulationWorld(strict ? [new UnitDefinition(name, 100, locomotor: profile)] : catalog.Units,
                    size * Cell, size * Cell, navigationGrid: grid, navigationWorkers: workers, reverseNavigationJobs: reverseJobs);
                result.AddInitialUnit(strict ? 0 : type, start);
                return result;
            }
        }
    }

    private static void VerifyBridge()
    {
        const int size = 20, column = 9, north = 7, south = 11;
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var tracked = catalog.Locomotion!.Profiles["tracked"];
        UnitDefinition[] types = [.. catalog.Units, new("bridge-fixture", 100, locomotor: tracked, movable: false),
            new("blocker-fixture", 100, locomotor: tracked)];
        var blocked = from y in Enumerable.Range(north, south - north) from x in Enumerable.Range(0, size) select new GridCell(x, y);
        var grid = new NavigationGrid(size, size, blocked);
        var deck = Enumerable.Range(north, south - north).Select(y => new GridCell(column, y)).ToArray();
        var destination = Point(column, 3);

        foreach (string name in Vehicles)
        {
            int type = Array.FindIndex(types, unit => unit.Id == name);
            var profile = types[type].Locomotor;
            using var world = Create(1, false);
            world.CaptureSnapshot();
            var actor = new EntityId(2);
            var block = new EntityId(3);
            world.Step([new(1, 0, 1, CommandKind.Move, actor, destination)]);
            for (int tick = 0; tick < 32; tick++)
            {
                var pose = Pose(world, actor);
                NavigationChecks.Check(pose.Current.Y - profile.Body.HalfHeight >= south * Cell && pose.Order.Destination == destination,
                    $"{name}: entered an occupied crossing or lost the order.");
                NavigationChecks.Check(pose.Current.Y <= pose.Previous.Y, $"{name}: backed into the queue while waiting.");
                world.Step();
            }

            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(4, true));
            WorldCommand[] unblock = [new(world.Tick + 1, 0, 1, CommandKind.Move, block, Point(column + 3, north - 1))];
            world.Step(unblock);
            restored.Step(unblock);
            for (int tick = 0; tick < 160 && Pose(world, actor).Current != destination; tick++)
            {
                var pose = Pose(world, actor);
                NavigationChecks.Check(pose == Pose(restored, actor), $"{name}: restored bridge queue diverged.");
                NavigationChecks.Check(pose.Current.Y <= pose.Previous.Y, $"{name}: reversed against the bridge admission direction.");
                world.Step();
                restored.Step();
            }
            NavigationChecks.Check(Pose(world, actor).Current == destination && restored.Report() == world.Report(),
                $"{name}: did not reach the other bank after the exit cleared.");

            SimulationWorld Create(int workers, bool reverseJobs)
            {
                var result = new SimulationWorld(types, size * Cell, size * Cell, navigationGrid: grid,
                    navigationWorkers: workers, reverseNavigationJobs: reverseJobs);
                var bridge = result.AddInitialUnit(types.Length - 2, Point(column - 3, south));
                result.AddInitialBridge(bridge, deck);
                result.AddInitialUnit(type, Point(column, south + 2), 1);
                result.AddInitialUnit(types.Length - 1, Point(column, north - 1), 2);
                return result;
            }
        }
    }

    private static void CheckStep(string name, NavigationGrid grid, Locomotor profile, EntityPose pose)
    {
        NavigationChecks.Check(TerrainGeometry.Clear(grid, pose.Previous, pose.Current, profile.Body, profile),
            $"{name}: swept a wall during a maneuver.");
    }

    private static EntityPose Pose(SimulationWorld world, EntityId id) => NavigationChecks.Poses(world).Single(p => p.Id == id);
    private static WorldPosition Point(int x, int y) => new(x * Cell + Cell / 2, y * Cell + Cell / 2);
}
