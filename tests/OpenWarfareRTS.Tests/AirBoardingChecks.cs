using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Transport;
using static NavigationChecks;

internal static class AirBoardingChecks
{
    private static readonly WorldPosition Center = new(16384, 12288);
    private static EntityPose Pose(SimulationWorld w, EntityId id) => Poses(w).Single(p => p.Id == id);
    private static void Step(SimulationWorld w, int ticks) { for (int i = 0; i < ticks; i++) w.Step(); }
    private static long Squared(WorldPosition a, WorldPosition b) => (long)(a.X - b.X) * (a.X - b.X) + (long)(a.Y - b.Y) * (a.Y - b.Y);
    private static UnitDefinition[] Types(int capacity = 4) =>
    [
        new("carrier", 300, body: BodyShape.Circle(320), flight: new(cruiseAltitude: 1536), transport: new(["infantry"], capacity)),
        new("infantry", 100, passenger: new("infantry")),
        new("obstacle", 100, movable: false, footprint: new(2, 2,
            [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))]), destruction: DestructionPolicy.Invulnerable)
    ];

    public static void Run(Action<string, Action> test)
    {
        test("Carryall follows its vehicle, turns with the cargo and unloads only at a free point", () =>
        {
            var catalog = TestContent.Manifest("isometric/game.yaml").LoadUnits();
            int Type(string name) => catalog.Units.ToList().FindIndex(unit => unit.Id == name);
            byte grass = catalog.Locomotion!.TerrainIndex("grass");
            using var w = SimulationWorld.CreateWithMechanics(new GameplayMechanics { FogCellSize = 1024 }, catalog.Units, 32768, 24576,
                navigationGrid: new(32, 24, terrain: Enumerable.Repeat(grass, 32 * 24)),
                players: [new(1, "Blue"), new(2, "Red")]);
            w.RestrictCommandsToPlayers();
            var carrier = w.AddInitialUnit(Type("carryall"), Center, 1);
            var vehicleStart = new WorldPosition(8192, 8192);
            var vehicle = w.AddInitialUnit(Type("tank"), vehicleStart, 1);
            var second = w.AddInitialUnit(Type("tank"), new(24576, 4096), 1);
            var blocked = new WorldPosition(24576, 16384);
            var enemy = w.AddInitialUnit(Type("supply-truck"), blocked, 2);
            void Command(CommandKind kind, EntityId actor, EntityId target = default, WorldPosition position = default) =>
                w.Step([new(w.Tick + 1, 1, w.Tick + 1, kind, actor, position, TargetEntity: target)]);
            Command(CommandKind.Pickup, carrier, enemy);
            Step(w, 5);
            NavigationChecks.Check(Pose(w, carrier).Current == Center, "The Carryall pursued a foreign vehicle.");
            Command(CommandKind.Enter, vehicle, carrier);
            NavigationChecks.Check(Pose(w, vehicle).Carrier == default && Pose(w, carrier).Current == Center,
                "Ordinary boarding started a Carryall pickup.");
            Command(CommandKind.Pickup, carrier, vehicle);
            Command(CommandKind.Move, vehicle, position: new(8192, 13824));
            bool pickupDescent = false, grippedAtHover = false;
            for (int i = 0; i < 220; i++)
            {
                w.Step();
                var flight = Pose(w, carrier);
                pickupDescent |= flight.Flight.Phase == FlightPhase.CargoTransfer && flight.Current.Elevation < flight.Previous.Elevation;
                grippedAtHover |= flight.Previous.Elevation == TransportDefinition.ExternalTransferClearance &&
                    Pose(w, vehicle).Carrier == carrier && flight.Current.Elevation > flight.Previous.Elevation;
            }
            var loaded = Pose(w, vehicle);
            var airborne = Pose(w, carrier);
            NavigationChecks.Check(pickupDescent && grippedAtHover && loaded.Carrier == carrier && loaded.ExternalCargo &&
                airborne.Current.Elevation == catalog.Units[Type("carryall")].Flight!.CruiseAltitude &&
                loaded.Current == airborne.Current && loaded.Current.Y > vehicleStart.Y,
                "The Carryall failed to catch and pick up the moving vehicle.");
            var frames = new FrameExchange();
            frames.TryPublish(w);
            using (var unseen = frames.AcquireLatest(2)!)
                NavigationChecks.Check(!unseen.Poses.ToArray().Any(p => p.Id == carrier || p.Id == vehicle),
                    "Suspended cargo leaked the position of the Carryall in fog.");
            Command(CommandKind.Pickup, carrier, second);
            NavigationChecks.Check(Pose(w, vehicle).Carrier == carrier && Pose(w, second).Carrier == default,
                "A second pickup replaced the carried vehicle.");
            Command(CommandKind.Move, carrier, position: new(22016, 8192));
            Step(w, 140);
            var turned = Pose(w, carrier).Presentation.BodyFacing;
            var cargoFacing = Pose(w, vehicle).Presentation;
            NavigationChecks.Check(turned != airborne.Presentation.BodyFacing && cargoFacing.BodyFacing == turned &&
                cargoFacing.WeaponFacing == turned && cargoFacing.PreviousBodyFacing == Pose(w, carrier).Presentation.PreviousBodyFacing,
                "The cargo hull and turret did not turn with the aircraft.");
            Command(CommandKind.Move, carrier, position: blocked);
            Step(w, 150);
            Command(CommandKind.UnloadAt, carrier, position: blocked);
            NavigationChecks.Check(Pose(w, vehicle).Carrier == carrier &&
                w.Events.ToArray().Any(e => e.Kind == WorldEventKind.UnloadBlocked && e.Entity == vehicle), "An occupied drop point lost the cargo.");
            frames.TryPublish(w);
            using (var seen = frames.AcquireLatest(2)!)
                NavigationChecks.Check(seen.Poses.ToArray().Any(p => p.Id == vehicle && p.Carrier == carrier && p.ExternalCargo),
                    "An observer could see the aircraft but not its external cargo.");
            var drop = new WorldPosition(23040, 20224);
            int cruise = catalog.Units[Type("carryall")].Flight!.CruiseAltitude;
            Command(CommandKind.UnloadAt, carrier, position: drop);
            for (int i = 0; i < 120 && Pose(w, carrier).Flight.Phase != FlightPhase.CargoTransfer; i++) w.Step();
            NavigationChecks.Check(Pose(w, carrier).Flight.Phase == FlightPhase.CargoTransfer, "Unload never started descending.");
            Command(CommandKind.Stop, carrier);
            Step(w, 40);
            NavigationChecks.Check(Pose(w, vehicle).Carrier == carrier && Pose(w, carrier).Current.Elevation == cruise,
                "Stop during descent left the Carryall low or dropped its cargo.");
            Command(CommandKind.UnloadAt, carrier, position: drop);
            bool unloadingDescent = false, releasedAtHover = false;
            for (int i = 0; i < 180; i++)
            {
                w.Step();
                var flight = Pose(w, carrier);
                unloadingDescent |= Pose(w, vehicle).Carrier == carrier && flight.Flight.Phase == FlightPhase.CargoTransfer &&
                    flight.Current.Elevation < flight.Previous.Elevation;
                releasedAtHover |= flight.Previous.Elevation == TransportDefinition.ExternalTransferClearance &&
                    w.Events.ToArray().Any(e => e.Kind == WorldEventKind.Unloaded && e.Entity == vehicle) &&
                    Pose(w, vehicle).Presentation.PreviousBodyFacing == flight.Presentation.PreviousBodyFacing;
            }
            var released = Pose(w, vehicle);
            NavigationChecks.Check(unloadingDescent && releasedAtHover && released.Carrier == default && !released.ExternalCargo && released.Current == drop &&
                Pose(w, carrier).Current.Elevation == cruise,
                "The vehicle did not return to the ordered ground point at the heading held on release.");
            var move = drop with { X = drop.X - 2048 };
            Command(CommandKind.Move, vehicle, position: move);
            Step(w, 100);
            NavigationChecks.Check(Pose(w, vehicle).Current == move, "The released vehicle could not move.");
        });

        test("Carryall cargo modes select independent approach, release and timing, including registered plans", () =>
        {
            var target = new WorldPosition(8192, 8192);
            var drop = new WorldPosition(23040, 16384);
            foreach (var (loading, unloading, expectedGround, chute) in new[]
            {
                ("instant", "parachute", false, true),
                ("landing", "landing", true, false),
                ("test-delayed", "instant", false, false)
            })
            {
                var aircraftType = new UnitDefinition("aircraft", 100, flight: new(cruiseAltitude: 1536),
                    transport: new(["vehicle"], 1, unloadDistance: 384, external: true,
                        loading: new(loading, ticks: 4, verticalSpeed: 81), unloading: new(unloading, ticks: 10, verticalSpeed: 76)));
                var vehicleType = new UnitDefinition("vehicle", 100, passenger: new("vehicle"));
                var mechanics = new GameplayMechanics { CargoTransfers = [new("test-delayed", 1, () => new DelayedCargoMode())] };
                SimulationWorld Create()
                {
                    var world = SimulationWorld.CreateWithMechanics(mechanics, [aircraftType, vehicleType], 32768, 24576,
                        navigationGrid: loading == "test-delayed" ? null : new(32, 24));
                    world.AddInitialUnit(0, Center with { Elevation = 1536 }, 1);
                    world.AddInitialUnit(1, target, 1);
                    return world;
                }
                using var world = Create();
                var carrier = new EntityId(1);
                var vehicle = new EntityId(2);
                world.Step([new(1, 0, 1, CommandKind.Pickup, carrier, TargetEntity: vehicle)]);
                int work = 0;
                for (int i = 0; i < 150 && Pose(world, vehicle).Carrier == default; i++)
                {
                    world.Step();
                    var aircraft = Pose(world, carrier);
                    if (aircraft.Order.Phase == OrderPhase.Engaging) work++;
                    if (work == 1 && loading == "test-delayed" && aircraft.Order.Phase == OrderPhase.Engaging)
                    {
                        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                        Step(restored, 7);
                        NavigationChecks.Check(Pose(restored, vehicle).Carrier == carrier &&
                            restored.Tick == world.Tick + 7, "Restoring a transfer lost the configured work timer.");
                    }
                    if (expectedGround && aircraft.Flight.Phase == FlightPhase.CargoTransfer)
                        NavigationChecks.Check(aircraft.Previous.Elevation - aircraft.Current.Elevation <= 81, "Configured pickup speed was ignored.");
                }
                NavigationChecks.Check(Pose(world, vehicle).Carrier == carrier && work == (loading == "test-delayed" ? 7 : 4) &&
                    (Pose(world, carrier).Current.Elevation == 0) == expectedGround, $"Pickup model '{loading}' was not followed.");
                world.Step([new(world.Tick + 1, 0, 1, CommandKind.UnloadAt, carrier, drop)]);
                int fall = 0;
                for (int i = 0; i < 180 && Pose(world, vehicle).Carrier != default; i++)
                {
                    world.Step();
                    if (Pose(world, vehicle).CargoDrop is { Ticks: > 0 } descent)
                    {
                        fall++;
                        NavigationChecks.Check(descent.Destination == drop && descent.Ticks == 10 &&
                            Pose(world, carrier).Current.Elevation == 1536, "Parachute descent did not retain its destination and duration.");
                    }
                }
                NavigationChecks.Check(Pose(world, vehicle).Current == drop && (Pose(world, carrier).Current.Elevation == 0) == expectedGround &&
                    fall == (chute ? 10 : 0), $"Unload model '{unloading}' was not followed.");
            }
        });

        test("Air boarding: targeted and same-type unload preserve other passengers in flight", () =>
        {
            foreach (var transfer in new CargoTransferSettings?[] { null, new("parachute", ticks: 4) })
            {
                EntityId aircraft = new(1), otherType = new(5);
                EntityId[] riflemen = [new(2), new(3), new(4)];
                SimulationWorld Create()
                {
                    var world = new SimulationWorld([
                        new("carrier", 300, body: BodyShape.Circle(320), flight: new(cruiseAltitude: 1536),
                            transport: new(["infantry"], 4, unloadDistance: 768, unloading: transfer)),
                        new("rifleman", 100, passenger: new("infantry")),
                        new("rocketeer", 100, passenger: new("infantry"))],
                        32768, 24576, navigationGrid: new(32, 24), players: [new(1, "Blue")]);
                    world.AddInitialUnit(0, Center, 1);
                    world.AddInitialUnit(1, Center with { X = Center.X - 768 }, 1);
                    world.AddInitialUnit(1, Center with { X = Center.X + 768 }, 1);
                    world.AddInitialUnit(1, Center with { Y = Center.Y - 768 }, 1);
                    world.AddInitialUnit(2, Center with { Y = Center.Y + 768 }, 1);
                    return world;
                }

                using var world = Create();
                world.Step([new(1, 1, 1, CommandKind.Enter, TargetEntity: aircraft, Recipients: new([.. riflemen, otherType]))]);
                Step(world, 40);
                NavigationChecks.Check(Poses(world).Count(p => p.Carrier == aircraft) == 4, "Cargo failed to board");
                void FlyTo(WorldPosition point)
                {
                    world.Step([new(world.Tick + 1, 1, 1, CommandKind.Move, aircraft, point)]);
                    Step(world, 100);
                    NavigationChecks.Check(Pose(world, aircraft).Current.Elevation > 0, "Transport did not take off");
                }

                FlyTo(Center with { X = Center.X + 4096 });
                world.Step([new(world.Tick + 1, 1, 1, CommandKind.Unload, aircraft, TargetEntity: riflemen[0])]);
                Step(world, 100);
                NavigationChecks.Check(Pose(world, riflemen[0]).Carrier == default && Poses(world).Count(p => p.Carrier == aircraft) == 3,
                    "Targeted unload released more than one passenger");

                FlyTo(Center with { X = Center.X - 4096 });
                world.Step([new(world.Tick + 1, 1, 1, CommandKind.Unload, aircraft, TargetEntity: riflemen[1], Amount: int.MaxValue)]);
                using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                Step(world, 100);
                Step(restored, 100);
                NavigationChecks.Check(riflemen.All(id => Pose(world, id).Carrier == default) &&
                    Pose(world, otherType).Carrier == aircraft && restored.Report() == world.Report(),
                    "Same-type unload released another type or was lost on recovery");
            }
        });

        test("Air boarding: real heavy transport and combat tiltrotor land for a selected passenger", () =>
        {
            var catalog = TestContent.Manifest("topdown/game.yaml").LoadUnits();
            foreach (string name in new[] { "heavy-air-transport", "tiltrotor" })
            {
                SimulationReport? reference = null;
                foreach (int workers in new[] { 1, 4 })
                {
                    using var w = new SimulationWorld(catalog.Units, 32768, 24576, navigationGrid: new(32, 24),
                        navigationWorkers: workers, reverseNavigationJobs: workers > 1, players: [new(1, "Blue")]);
                    w.RestrictCommandsToPlayers();
                    int hostType = catalog.Units.ToList().FindIndex(t => t.Id == name);
                    int passengerType = catalog.Units.ToList().FindIndex(t => t.Id == (name == "tiltrotor" ? "rifleman" : "tank"));
                    var carrier = w.AddInitialUnit(hostType, Center with { Elevation = 3584 }, 1);
                    var passenger = w.AddInitialUnit(passengerType, new(8192, 8192), 1);
                    w.Step([new(1, 1, 1, CommandKind.Enter, passenger, TargetEntity: carrier)]);
                    NavigationChecks.Check(Pose(w, passenger).Carrier == default && Pose(w, carrier).Flight.Airborne,
                        "A passenger boarded before touchdown");
                    var waiting = Pose(w, passenger).Order.Destination;
                    NavigationChecks.Check(ObjectGeometry.DistanceSquared(catalog.Units[passengerType], waiting,
                        catalog.Units[hostType], Center, out _, out _) > 0, "The passenger's waiting point blocks the landing body");
                    Step(w, 300);
                    NavigationChecks.Check(Pose(w, passenger).Carrier == carrier && Pose(w, carrier).Flight.Phase == FlightPhase.Landed,
                        $"{name} failed to land and board its passenger");
                    var report = w.Report(); NavigationChecks.Check(reference is null || reference == report, "Pickup differs by worker count"); reference = report;
                }
            }
        });

        test("Air boarding: an occupied projection chooses the nearest free side toward the passenger", () =>
        {
            using var w = new SimulationWorld(Types(), 32768, 24576, navigationGrid: new(32, 24));
            w.AddInitialUnit(2, Center);
            var carrier = w.AddInitialUnit(0, Center with { Elevation = 1536 }, 1);
            var passenger = w.AddInitialUnit(1, Center with { Y = 6144 }, 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, passenger, TargetEntity: carrier)]); Step(w, 300);
            var landed = Pose(w, carrier);
            NavigationChecks.Check(Pose(w, passenger).Carrier == carrier && landed.Current.X == Center.X && landed.Current.Y < Center.Y,
                "The landing search ignored its passenger-facing tie break");
        });

        test("Air boarding: the landing site must be reachable by the passenger across static components", () =>
        {
            using var w = new SimulationWorld(Types(), 32768, 24576, navigationGrid: new(32, 24,
                Enumerable.Range(0, 24).Select(y => new GridCell(16, y))));
            var carrier = w.AddInitialUnit(0, new(20480, 12288, 1536), 1);
            var passenger = w.AddInitialUnit(1, new(8192, 12288), 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, passenger, TargetEntity: carrier)]); Step(w, 300);
            NavigationChecks.Check(Pose(w, passenger).Carrier == carrier && Pose(w, carrier).Current.X < 16384,
                "The aircraft landed in a component its passenger cannot reach");
        });

        test("Air boarding: a newly blocked landing is replanned without teleporting", () =>
        {
            using var w = new SimulationWorld(Types(), 32768, 24576, navigationGrid: new(32, 24));
            var carrier = w.AddInitialUnit(0, Center with { Elevation = 1536 }, 1);
            var passenger = w.AddInitialUnit(1, new(8192, 12288), 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, passenger, TargetEntity: carrier)]);
            w.Step([new(2, 0, 1, CommandKind.Spawn, UnitType: 2, Position: Center)]);
            var previous = Pose(w, carrier).Current;
            for (int i = 0; i < 300; i++)
            {
                w.Step(); var at = Pose(w, carrier).Current;
                NavigationChecks.Check(Math.Abs(at.Elevation - previous.Elevation) <= 96 && Squared(at, previous) <= 160L * 160,
                    "Replanning teleported its aircraft"); previous = at;
            }
            NavigationChecks.Check(Pose(w, passenger).Carrier == carrier && Pose(w, carrier).Current.X < Center.X,
                "A blocked landing never retried on the passenger side");
        });

        test("Air boarding: no free site waits and retries after terrain opens", () =>
        {
            var blocked = from y in Enumerable.Range(0, 16) from x in Enumerable.Range(0, 16)
                          where (x, y) != (6, 6) select new GridCell(x, y);
            using var w = new SimulationWorld(Types(), 16384, 16384, navigationGrid: new(16, 16, blocked));
            var carrier = w.AddInitialUnit(0, new(8192, 8192, 1536), 1);
            var passenger = w.AddInitialUnit(1, new(6656, 6656), 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, passenger, TargetEntity: carrier)]); Step(w, 9);
            NavigationChecks.Check(Pose(w, passenger).Order is { Kind: UnitActionKind.Enter, Phase: OrderPhase.Waiting } &&
                Pose(w, carrier).Flight.Airborne, "No landing site lost the pickup order or forced a landing");
            w.Step(Enumerable.Range(7, 3).Select((x, i) => new WorldCommand(w.Tick + 1, 0, i + 1, CommandKind.UnblockCell,
                Position: new(x * 1024 + 512, 6656))).ToArray());
            Step(w, 160);
            NavigationChecks.Check(Pose(w, passenger).Carrier == carrier, "Opening a reachable landing site did not resume pickup");
        });

        test("Air boarding: stopping a passenger or moving its transport cancels an automatic pickup", () =>
        {
            foreach (var (moveCarrier, sameTick) in new[] { (false, false), (true, false), (true, true) })
            {
                using var w = new SimulationWorld(Types(), 32768, 24576, navigationGrid: new(32, 24));
                var carrier = w.AddInitialUnit(0, Center with { Elevation = 1536 }, 1);
                var passenger = w.AddInitialUnit(1, new(8192, 12288), 1);
                var enter = new WorldCommand(1, 0, 1, CommandKind.Enter, passenger, TargetEntity: carrier);
                if (sameTick) w.Step([enter, new(1, 0, 2, CommandKind.Move, carrier, new(24576, 12288))]);
                else
                {
                    w.Step([enter]);
                    w.Step([moveCarrier ? new(2, 0, 1, CommandKind.Move, carrier, new(24576, 12288)) :
                        new(2, 0, 1, CommandKind.Stop, passenger)]);
                }
                Step(w, 160);
                NavigationChecks.Check(Pose(w, passenger).Carrier == default && Pose(w, carrier).Current.Elevation == 1536 &&
                    (!moveCarrier || Pose(w, carrier).Current.X == 24576), "An obsolete pickup overrode the new player order");
            }
        });

        test("Air boarding: another waiting passenger can take over a cancelled landing request", () =>
        {
            using var w = new SimulationWorld(Types(), 32768, 24576, navigationGrid: new(32, 24));
            var carrier = w.AddInitialUnit(0, Center with { Elevation = 1536 }, 1);
            var first = w.AddInitialUnit(1, new(8192, 12288), 1);
            var second = w.AddInitialUnit(1, new(24576, 12288), 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, Recipients: new([first, second]), TargetEntity: carrier)]);
            w.Step([new(2, 0, 1, CommandKind.Stop, first)]); Step(w, 300);
            NavigationChecks.Check(Pose(w, first).Carrier == default && Pose(w, second).Carrier == carrier,
                "Cancelling one passenger lost another passenger's request");
        });

        test("Air boarding: moving a carrier cancels pickup even before a landing site is found", () =>
        {
            var blocked = from y in Enumerable.Range(0, 16) from x in Enumerable.Range(0, 16)
                          where (x, y) != (6, 6) select new GridCell(x, y);
            using var w = new SimulationWorld(Types(), 16384, 16384, navigationGrid: new(16, 16, blocked));
            var carrier = w.AddInitialUnit(0, new(8192, 8192, 1536), 1);
            var passenger = w.AddInitialUnit(1, new(6656, 6656), 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, passenger, TargetEntity: carrier)]);
            w.Step([new(2, 0, 1, CommandKind.Move, carrier, new(12288, 12288))]); Step(w, 80);
            NavigationChecks.Check(Pose(w, passenger).Order.Phase == OrderPhase.Idle && Pose(w, carrier).Current.X == 12288,
                "A failed site search left an Enter request capable of overriding a new carrier order");
        });

        test("Air boarding: full or foreign aircraft cannot be forced to land by Enter", () =>
        {
            using (var foreign = new SimulationWorld(Types(), 32768, 24576, navigationGrid: new(32, 24)))
            {
                var carrier = foreign.AddInitialUnit(0, Center with { Elevation = 1536 }, 2);
                var passenger = foreign.AddInitialUnit(1, new(8192, 12288), 1);
                foreign.Step([new(1, 1, 1, CommandKind.Enter, passenger, TargetEntity: carrier)]); Step(foreign, 40);
                NavigationChecks.Check(Pose(foreign, carrier).Flight.Airborne && Pose(foreign, passenger).Carrier == default,
                    "An enemy pickup request changed the aircraft's flight");
            }
            using var w = new SimulationWorld(Types(capacity: 1), 32768, 24576, navigationGrid: new(32, 24));
            var host = w.AddInitialUnit(0, Center, 1);
            var loaded = w.AddInitialUnit(1, Center with { X = Center.X - 768 }, 1);
            var extra = w.AddInitialUnit(1, new(8192, 12288), 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, loaded, TargetEntity: host)]);
            NavigationChecks.Check(Pose(w, loaded).Carrier == host, "The full transport fixture did not load");
            w.Step([new(2, 0, 1, CommandKind.Move, host, new(24576, 12288))]); Step(w, 100);
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.Enter, extra, TargetEntity: host)]);
            NavigationChecks.Check(w.Events.ToArray().Any(e => e.Kind == WorldEventKind.TransportFull), "A full aircraft did not reject the extra passenger");
            Step(w, 40);
            NavigationChecks.Check(Pose(w, host).Flight.Airborne && Pose(w, loaded).Carrier == host && Pose(w, extra).Carrier == default,
                "A full aircraft started an unnecessary landing or lost cargo");
        });
    }

    private sealed class DelayedCargoMode : ICargoTransferMode
    {
        public CargoTransferPlan Plan(CargoTransferContext context) =>
            new(CargoMotion.Immediate, context.Settings.Ticks!.Value + 3, context.Settings.VerticalSpeed!.Value);
    }
}
