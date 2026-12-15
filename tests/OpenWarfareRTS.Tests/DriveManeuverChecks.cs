using System.Buffers.Binary;
using OpenWarfareRTS.Core;

internal static class DriveManeuverChecks
{
    private const int Cell = WorldPosition.UnitsPerCell;
    private static readonly string[] Vehicles = ["supply-truck", "radar-buggy"];

    public static void Run(Action<string, Action> test)
    {
        test("Drive maneuver: wheeled vehicles and tank turn out of a one-cell dead end", () => VerifyTurns(elbow: false));
        test("Drive maneuver: wheeled vehicles and tank turn through a one-cell L-shaped passage", () => VerifyTurns(elbow: true));
        test("Drive maneuver: profiles without pivot retain the reverse phase across restore", () =>
        {
            VerifyTurns(elbow: false, strict: true);
            VerifyTurns(elbow: true, strict: true);
        });
        test("Drive maneuver: both wheeled vehicles wait while the bridge exit is occupied", VerifyBridge);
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
