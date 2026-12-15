using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Samples;

internal static class DriveChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Drive: supply truck and radar buggy brake, reverse and turn on the same map", () =>
        {
            Verify(new NavigationGrid(22, 18), globalRoutes: false);
            Verify(new NavigationGrid(22, 18), globalRoutes: true);
            Verify(null, globalRoutes: false);
            VerifySurfaceEdge();
        });
        test("Drive: unit overrides inherit profile defaults and control movement", VerifyUnitOverrides);
        test("Drive: a new order stops forward drift before a short reverse", VerifyMovingReverse);
        test("Drive: tank pivots and reverses while corvette and destroyer take different arcs", () =>
        {
            var scenario = new DriveScenario(LiveContent.Manifest("isometric/game.yaml").LoadUnits());
            using var serial = scenario.CreateWorld();
            serial.CaptureSnapshot();
            SimulationWorld? restored = null;
            try
            {
                scenario.Verify(serial, (poses, tick) =>
                {
                    var tank = poses[0];
                    if (restored is null && tank.Current == tank.Previous && tank.Presentation.BodyFacing != tank.Presentation.PreviousBodyFacing)
                        restored = SimulationWorld.RestoreSnapshot(serial.CaptureSnapshot(), () => scenario.CreateWorld(4, reverseJobs: true));
                    if (restored is null) return;
                    if (restored.Tick < tick) restored.Step();
                    NavigationChecks.Check(serial.Report() == restored.Report() && NavigationChecks.Poses(restored).SequenceEqual(poses),
                        $"Tank and ship movement diverged after restoring a pivot at tick {tick}.");
                });
                NavigationChecks.Check(restored is not null, "The test never captured a tank pivot.");
            }
            finally { restored?.Dispose(); }
        });
        test("Drive: ships pivot inside channels and turn underway after clearing the banks", () =>
        {
            var scenario = new DriveScenario(LiveContent.Manifest("isometric/game.yaml").LoadUnits());
            scenario.VerifyFleetTurns();
        });
        DriveManeuverChecks.Run(test);
    }

    private static void VerifyMovingReverse()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        foreach (var name in new[] { "supply-truck", "tank" })
        {
            using var world = new SimulationWorld(catalog.Units, 12288, 12288, navigationGrid: new(12, 12));
            int type = catalog.Units.ToList().FindIndex(unit => unit.Id == name);
            var actor = world.AddInitialUnit(type, new(6144, 10240));
            world.Step([new(1, 0, 1, CommandKind.Move, actor, new(6144, 2048))]);
            while (world.Tick < 10) world.Step();
            var moving = NavigationChecks.Poses(world).Single();
            NavigationChecks.Check(moving.Previous.Y - moving.Current.Y == catalog.Units[type].Locomotor.Drive!.Value.ForwardSpeed,
                $"{name} did not reach cruising speed.");
            var goal = moving.Current with { Y = moving.Current.Y + 1024 };
            world.Step([new(world.Tick + 1, 0, 2, CommandKind.Move, actor, goal)]);
            var pose = NavigationChecks.Poses(world).Single();
            NavigationChecks.Check(pose.Current == moving.Current, $"{name} coasted past the turn.");
            while (world.Tick < 50 && pose.Current != goal)
            {
                world.Step();
                pose = NavigationChecks.Poses(world).Single();
                NavigationChecks.Check(pose.Current.X == goal.X && pose.Current.Y > pose.Previous.Y &&
                    pose.Presentation.BodyFacing == moving.Presentation.BodyFacing, $"{name} lost its reverse approach.");
            }
            NavigationChecks.Check(pose.Current == goal, $"{name} missed the new goal.");
        }
    }

    private static void VerifyUnitOverrides()
    {
        var locomotion = LocomotionCatalog.Load([new("terrain.yaml", """
            road: { Terrain: { Default: true } }
            tracked: { Locomotor: {} }
            wheeled:
              Locomotor:
                Drive: { ForwardSpeed: 128, ReverseSpeed: 48, Acceleration: 16, Braking: 20, TurnRate: 32, MinTurnRadius: 768, ReverseApproachDistance: 1536 }
            """)]);
        const string units = """
            ^vehicle:
              Health: { HP: 100 }
              Body: { Radius: 320 }
              Movement: { Locomotor: wheeled }
            standard: { Inherits: ^vehicle }
            tuned:
              Inherits: ^vehicle
              Movement: { Drive: { ForwardSpeed: 64, PivotTurnRate: 16, StartTurnRadius: 800 } }
            forward-only:
              Inherits: tuned
              Movement: { Drive: { ReverseSpeed: 0, ReverseApproachDistance: 0 } }
            """;
        UnitCatalog Load(string yaml) => UnitCatalog.Load([new("units.yaml", yaml)], locomotion);
        var catalog = Load(units);
        var standard = catalog.Units.Single(unit => unit.Id == "standard");
        var tuned = catalog.Units.Single(unit => unit.Id == "tuned");
        var forwardOnly = catalog.Units.Single(unit => unit.Id == "forward-only");
        var defaults = new DriveSettings(128, 48, 16, 20, 32, 768, 1536);
        NavigationChecks.Check(locomotion.Profiles["wheeled"].Drive == defaults && standard.Locomotor.Drive == defaults,
            "A unit override must preserve the shared profile and other units' defaults.");
        NavigationChecks.Check(tuned.Locomotor.Drive == defaults with { ForwardSpeed = 64, PivotTurnRate = 16, StartTurnRadius = 800 } &&
            forwardOnly.Locomotor.Drive == defaults with { ForwardSpeed = 64, PivotTurnRate = 16, StartTurnRadius = 800, ReverseSpeed = 0, ReverseApproachDistance = 0 },
            "Per-field overrides, including zero and inherited overrides, must reach each unit's locomotor.");
        NavigationChecks.Check(Load(units.Replace("ForwardSpeed: 64", "ForwardSpeed: 63")).Summary.Fingerprint != catalog.Summary.Fingerprint,
            "Changing a Drive override must change the rules fingerprint.");
        NavigationChecks.Check(Load(units.Replace("StartTurnRadius: 800", "StartTurnRadius: 0")).Summary.Fingerprint != catalog.Summary.Fingerprint,
            "The optional start arc must participate in the rules fingerprint.");
        var movingTurns = Load(units.Replace("StartTurnRadius: 800", "StartTurnRadius: 800, ArcOnCourseChange: true"));
        NavigationChecks.Check(movingTurns.Units.Single(u => u.Id == "tuned").Locomotor.Drive is { ArcOnCourseChange: true } &&
            movingTurns.Summary.Fingerprint != catalog.Summary.Fingerprint, "Course change arcs must participate in the rules fingerprint.");
        NavigationChecks.Reject<ContentException>(() => Load(units.Replace("StartTurnRadius: 800", "StartTurnRadius: 512")));
        NavigationChecks.Reject<ContentException>(() => Load(units.Replace("PivotTurnRate: 16", "PivotTurnRate: 0")));
        NavigationChecks.Reject<ContentException>(() => Load(units.Replace("Locomotor: wheeled", "Locomotor: tracked")));
        NavigationChecks.Reject<ContentException>(() => Load(units.Replace("PivotTurnRate: 16", "PivotTurnRate: -1")));
        NavigationChecks.Reject<ContentException>(() => Load(units.Replace("ForwardSpeed: 64", "ForwardSpeed: 32")));

        using var world = new SimulationWorld([standard, tuned], 12288, 12288, navigationGrid: new(12, 12));
        var first = world.AddInitialUnit(0, new(2048, 10240));
        var second = world.AddInitialUnit(1, new(4096, 10240));
        world.Step([new(1, 0, 1, CommandKind.Move, first, new(2048, 2048)),
            new(1, 0, 2, CommandKind.Move, second, new(4096, 2048))]);
        for (int tick = 0; tick < 10; tick++) world.Step();
        var poses = NavigationChecks.Poses(world);
        NavigationChecks.Check(poses[0].Previous.Y - poses[0].Current.Y == 128 && poses[1].Previous.Y - poses[1].Current.Y == 64,
            "Vehicles sharing a navigation profile must follow their own resolved Drive settings.");
    }

    private static void VerifySurfaceEdge()
    {
        var grid = new NavigationGrid(8, 8, surface: Enumerable.Repeat(new SurfaceSample(64), 64));
        var locomotor = new Locomotor("edge", [TerrainRule.Ground], BodyShape.Circle(16),
            drive: new(128, 48, 128, 20, 32, 768, 1536));
        using var world = new SimulationWorld([new("wheel", 100, locomotor: locomotor)], 8192, 8192, navigationGrid: grid);
        var start = new WorldPosition(4096, 32, 64);
        var actor = world.AddInitialUnit(0, start);
        world.Step([new(1, 0, 1, CommandKind.Move, actor, new(6144, 96, 64))]);
        var pose = NavigationChecks.Poses(world).Single();
        NavigationChecks.Check(pose.Current == start && pose.Presentation.BodyFacing == pose.Presentation.PreviousBodyFacing,
            "An off-map arc must be rejected before sampling the surface or committing a turn.");
    }

    private static void Verify(NavigationGrid? grid, bool globalRoutes)
    {
        string[] names = ["supply-truck", "radar-buggy"];
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var types = names.Select(name => catalog.Units.Single(unit => unit.Id == name)).ToArray();
        NavigationChecks.Check(types.All(type => type.Locomotor is { Id: "wheeled", Drive: not null }), "Both live vehicles must use the wheeled profile.");
        var drive = types[0].Locomotor.Drive!.Value;
        WorldPosition[] starts = [new(4600, 12000), new(14200, 12000)];
        EntityId[] vehicles = [new(1), new(2)];

        SimulationWorld Create(int workers = 1, bool reverseJobs = false)
        {
            // Use the entire catalog so the buggy's drone type is available to the normal scenario loader.
            var world = SimulationWorld.CreateWithMechanics(new() { UseGlobalRoutes = globalRoutes }, catalog.Units,
                22 * 1024, 18 * 1024, navigationGrid: grid,
                navigationWorkers: workers, reverseNavigationJobs: reverseJobs);
            for (int i = 0; i < vehicles.Length; i++) world.AddInitialUnit(catalog.Units.IndexOf(types[i]), starts[i]);
            return world;
        }

        EntityPose[] Vehicles(SimulationWorld world) => NavigationChecks.Poses(world).Where(pose => vehicles.Contains(pose.Id)).ToArray();

        WorldCommand[] Moves(SimulationWorld world, WorldPosition[] points) => vehicles.Select((id, i) =>
            new WorldCommand(world.Tick + 1, 0, i + 1, CommandKind.Move, id, points[i])).ToArray();

        using var serial = Create();
        serial.CaptureSnapshot();
        var forward = starts.Select(p => p with { Y = p.Y - 3000 }).ToArray();
        var moves = Moves(serial, forward);
        int[] fastest = new int[2], lastStep = new int[2];
        for (int tick = 0; tick < 96; tick++)
        {
            if (tick == 0) serial.Step(moves); else serial.Step();
            var poses = Vehicles(serial);
            for (int i = 0; i < poses.Length; i++)
            {
                int step = poses[i].Previous.Y - poses[i].Current.Y;
                NavigationChecks.Check(step >= 0 && step <= drive.ForwardSpeed && poses[i].Current.X == starts[i].X, $"{names[i]} left its straight approach.");
                if (step > 0) lastStep[i] = step;
                fastest[i] = Math.Max(fastest[i], step);
            }
            if (poses.Select(p => p.Current).SequenceEqual(forward)) break;
        }
        NavigationChecks.Check(Vehicles(serial).Select(p => p.Current).SequenceEqual(forward), "Both vehicles must stop at their exact forward goals.");
        NavigationChecks.Check(fastest.Zip(lastStep).All(pair => pair.First == drive.ForwardSpeed && pair.Second < pair.First), "Both vehicles must brake at the destination.");

        WorldPosition[] rear = [forward[0] with { Y = forward[0].Y + 900 },
            forward[1] with { X = forward[1].X + 192, Y = forward[1].Y + 900 }];
        serial.Step(Moves(serial, rear));
        using var restored = SimulationWorld.RestoreSnapshot(serial.CaptureSnapshot(), () => Create(4, true));
        for (int tick = 0; tick < 80; tick++)
        {
            var poses = Vehicles(serial);
            NavigationChecks.Check(poses.SequenceEqual(Vehicles(restored)), "The restored reverse trajectory diverged.");
            for (int i = 0; i < poses.Length; i++)
            {
                int x = poses[i].Current.X - poses[i].Previous.X, y = poses[i].Current.Y - poses[i].Previous.Y;
                var facing = poses[i].Presentation.BodyFacing;
                NavigationChecks.Check(x * x + y * y <= (drive.ReverseSpeed + 1) * (drive.ReverseSpeed + 1) &&
                    facing.Y < 0 && (long)x * facing.X + (long)y * facing.Y <= 0,
                    $"{names[i]} should back up with its nose still pointing north.");
            }
            if (poses.Select(p => p.Current).SequenceEqual(rear)) break;
            serial.Step(); restored.Step();
        }
        NavigationChecks.Check(Vehicles(serial).Select(p => p.Current).SequenceEqual(rear), "Both vehicles must reach their rear goals.");

        var side = rear.Select(p => p with { X = p.X + 3200 }).ToArray();
        moves = Moves(serial, side);
        bool[] pivoted = new bool[2], curved = new bool[2];
        for (int tick = 0; tick < 128; tick++)
        {
            if (tick == 0) { serial.Step(moves); restored.Step(moves); }
            else { serial.Step(); restored.Step(); }
            var poses = Vehicles(serial);
            NavigationChecks.Check(poses.SequenceEqual(Vehicles(restored)), "The restored turning trajectory diverged.");
            for (int i = 0; i < poses.Length; i++)
            {
                var pose = poses[i];
                curved[i] |= pose.Current.Y < rear[i].Y - 256;
                NavigationChecks.Check(pose.Current.X >= rear[i].X - 128 && pose.Current.Y >= rear[i].Y - 1024,
                    $"{names[i]} went wide while turning.");
                pivoted[i] |= pose.Current == pose.Previous && pose.Presentation.BodyFacing != pose.Presentation.PreviousBodyFacing;
            }
            if (poses.Select(p => p.Current).SequenceEqual(side)) break;
        }
        NavigationChecks.Check(Vehicles(serial).Select(p => p.Current).SequenceEqual(side), "Both vehicles must reach their side goals after turning.");
        NavigationChecks.Check(grid is null ? pivoted.All(value => value) && !curved.Any(value => value)
            : curved.All(value => value) && !pivoted.Any(value => value),
            "Only a navigation map can confirm room for a moving start turn.");
        NavigationChecks.Check(serial.Report() == restored.Report(), "Drive state differs after restoring on four workers in reverse job order.");
    }
}
