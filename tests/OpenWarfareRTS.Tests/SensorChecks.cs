using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;

internal static class SensorChecks
{
    private const string Radar = "radar.vehicle";
    private static readonly PlayerDefinition[] Players = [new(1, "Blue"), new(2, "Red"), new(3, "Green")];

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    internal static void Run(Action<string, Action> test)
    {
        test("Sensors: an occupied civilian building gives vision until unloading", () =>
        {
            using var world = SimulationWorld.CreateWithMechanics(new() {FogCellSize = 1024},
                [
                    new("infantry", 100, body: BodyShape.None, visionRadius: 1024, passenger: new("infantry")),
                    new("house", 100, movable: false, body: BodyShape.None, visionRadius: 4096,
                        transport: new(["infantry"], 4)),
                    new("enemy", 100, body: BodyShape.None)
                ], 16384, 16384, players: Players);
            var house = world.AddInitialUnit(1, new(4096, 4096));
            var infantry = world.AddInitialUnit(0, new(4096, 4096), 1);
            var enemy = world.AddInitialUnit(2, new(6144, 4096), 2);
            world.SynchronizeVisibility();
            Check(!world.IsVisible(1, enemy), "empty civilian building supplied vision");
            world.Step([new(1, 1, 1, CommandKind.Enter, infantry, TargetEntity: house)]);
            Check(world.IsVisible(1, enemy), "garrison did not supply vision");
            world.Step([new(2, 1, 1, CommandKind.Unload, house)]);
            Check(!world.IsVisible(1, enemy), "empty house kept player vision");
        });

        test("Sensors: jammer protects its owner and stealth deploys again after movement", () =>
        {
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("radar", 100, body: BodyShape.None, visionRadius: 12000, sensors: new(detectors: [new("radar", "radar.ground", 12000)])),
                    new("field", 100, body: BodyShape.None, sensors: new(jamRange: 4096, stealthRange: 4096, deployTicks: 3)),
                    new("target", 100, body: BodyShape.None, sensors: new(["visual", "radar.ground"])),
                    new("counter", 100, body: BodyShape.None, sensors: new(detectors: [new("optical", "visual", 12000, SensorDisplay.Model, ["stealth"])]))
                ], 20000, 16000, players: Players);
            world.AddInitialUnit(0, new(2048, 4096), 1);
            var field = world.AddInitialUnit(1, new(8192, 4096), 2);
            var target = world.AddInitialUnit(2, new(8192, 5120), 2);
            var friendly = world.AddInitialUnit(2, new(8192, 6144), 1);
            world.SynchronizeVisibility();
            Check(world.IsVisible(1, target), "stealth deployed immediately");
            for (int i = 0; i < 3; i++) world.Step();
            Check(!world.IsVisible(1, target) && world.IsVisible(1, friendly), "aura did not respect owner/deploy");
            var frames = new FrameExchange(); frames.TryPublish(world);
            using (var frame = frames.AcquireLatest(1)!) Check(frame.Contacts.Length == 0, "jammed target leaked a radar contact");
            using (var own = frames.AcquireLatest(2)!)
            {
                Check(own.Poses.ToArray().Single(p => p.Id == target).Cloaked, "own cloaked unit lost its visual flag");
                var emitter = own.Poses.ToArray().Single(p => p.Id == field).Emitter;
                Check(emitter.JamRange == 4096 && emitter.StealthRange == 4096 && emitter.HasStealthRotor && !emitter.Moving,
                    "deployed emitter was not projected for its owner");
            }
            world.Step([new(4, 2, 1, CommandKind.Move, field, new(9216, 4096))]);
            Check(world.IsVisible(1, target), "moving generator retained optical stealth");
            for (int i = 0; i < 16; i++) world.Step();
            Check(!world.IsVisible(1, target), "generator did not redeploy");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: new(2048, 5120), UnitType: 3, Owner: 1)]);
            Check(world.IsVisible(1, target), "counter detector did not bypass stealth");
            frames.TryPublish(world);
            using var detected = frames.AcquireLatest(1)!;
            Check(detected.Poses.ToArray().Single(p => p.Id == target).Cloaked &&
                detected.Poses.ToArray().Single(p => p.Id == field).Emitter is { JamRange: 0, StealthRange: 0 },
                "detected cloak was lost or enemy field radii were disclosed");
        });

        test("Sensors: building memory survives hidden destruction until the whole footprint is observed", () =>
        {
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("scout", 100, body: BodyShape.None, visionRadius: 8192, sensors: new()),
                    new("building", 100, movable: false, footprint: new(2, 2,
                        [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))]))
                ], 16384, 16384, navigationGrid: new(16, 16), players: Players);
            var building = world.AddInitialUnit(1, new(4096, 4096), 2);
            var scout = world.AddInitialUnit(0, new(2048, 4096), 1);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            world.Step([new(1, 0, 1, CommandKind.Remove, scout)]);
            frames.TryPublish(world);
            using var remembered = frames.AcquireLatest(1)!;
            Check(remembered.Contacts.Length == 1 && remembered.Contacts[0].Knowledge is { Id: 0, UnitType: 1 } &&
                remembered.Contacts[0].Health is null && remembered.Contacts[0].States is null,
                "building memory was lost or retained live fields");
            world.Step([new(2, 0, 1, CommandKind.Destroy, building)]);
            frames.TryPublish(world);
            using (var hidden = frames.AcquireLatest(1)!)
                Check(hidden.Contacts.Length == 1, "hidden destruction removed memory");
            world.Step([new(3, 0, 1, CommandKind.Spawn, Position: new(2048, 4096), UnitType: 0, Owner: 1)]);
            frames.TryPublish(world);
            using var inspected = frames.AcquireLatest(1)!;
            Check(inspected.Contacts.Length == 0 && remembered.Contacts.Length == 1,
                "inspection did not retire the old snapshot or changed an old lease");
        });

        foreach (var command in new[] { CommandKind.CaptureTarget, CommandKind.UseAbility })
        test($"Sensors: {command} approaches building memory and rebinds on inspection", () =>
        {
            SimulationWorld Create()
            {
                var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, ColoredRadar = true },
                    [
                        new("engineer", 100, body: BodyShape.None, visionRadius: 3072,
                            abilities: [new("capture", "", Kind: AbilityKind.Capture, Range: 1536)]),
                        new("building", 100, movable: false, capturable: new(3),
                            footprint: new(1, 1, [new(0, 0, new(false))])),
                        new("scout", 100, body: BodyShape.None, visionRadius: 4096, sensors: new())
                    ], 16384, 8192, navigationGrid: new(16, 8), players: Players);
                world.AddInitialUnit(0, new(1536, 3584), 1);
                world.AddInitialUnit(1, new(10752, 3584), 2);
                world.AddInitialUnit(2, new(9728, 3584), 1);
                world.RestrictCommandsToPlayers();
                return world;
            }
            using var world = Create();
            var frames = new FrameExchange();
            frames.TryPublish(world);
            var order = new WorldCommand(1, 1, 1, command, new(1), TargetEntity: new(2), Action: "capture");
            if (command == CommandKind.CaptureTarget) world.Step([order]);
            else world.Step();
            world.Step([new(2, 0, 1, CommandKind.Remove, new(3))]);
            frames.TryPublish(world);
            using var memory = frames.AcquireLatest(1)!;
            var mark = memory.Contacts[0].Knowledge;
            Check(mark is { Id: 0, Team: 2, OrderId: > 0 }, "invalid building reference");
            if (command == CommandKind.UseAbility)
                world.Step([order with { Tick = 3, TargetEntity = default, ContactId = mark.OrderId }]);
            for (int i = 0; i < 10; i++) world.Step();
            frames.TryPublish(world);
            using var hidden = frames.AcquireLatest(1)!;
            var engineer = hidden.Poses[0];
            Check(engineer.Current.X > 1536 && engineer.Guide is { Kind: UnitActionKind.Capture } guide &&
                guide.ContactId == mark.OrderId && guide.Target == default, $"lost capture: {engineer.Guide} {engineer.Current}");
            using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            for (int i = 0; i < 120; i++) { world.Step(); copy.Step(); }
            frames.TryPublish(world);
            using var seen = frames.AcquireLatest(1)!;
            Check(seen.Poses.ToArray().Any(p => p.Id == new EntityId(2) && p.Presentation.Owner == 1) &&
                copy.Report() == world.Report(), "capture did not resume deterministically");
        });

        foreach (bool mine in new[] { false, true })
        test($"Sensors: remembered neutral site supports {(mine ? "harvesting" : "garrisoning")}", () =>
        {
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    mine ? new("truck", 100, body: BodyShape.None, visionRadius: 3072, supply: new(SupplyRole.Truck, 10),
                        abilities: [new("harvest", "", Kind: AbilityKind.Harvest)]) :
                        new("infantry", 100, body: BodyShape.None, visionRadius: 3072, passenger: new("infantry")),
                    new("building", 100, movable: false, footprint: new(1, 1, [new(0, 0, new(false))]),
                        destruction: mine ? DestructionPolicy.Neutralize : DestructionPolicy.Destroy,
                        supply: mine ? new(SupplyRole.Mine, 100) : null, transport: mine ? null : new(["infantry"], 4)),
                    new("scout", 100, body: BodyShape.None, visionRadius: 4096, sensors: new())
                ], 16384, 8192, navigationGrid: new(16, 8), players: Players);
            var unit = world.AddInitialUnit(0, new(1536, 3584), 1);
            var site = world.AddInitialUnit(1, new(10752, 3584));
            var scout = world.AddInitialUnit(2, new(9728, 3584), 1);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            world.Step([new(1, 0, 1, CommandKind.Remove, scout)]);
            frames.TryPublish(world);
            using var memory = frames.AcquireLatest(1)!;
            var mark = memory.Contacts[0].Knowledge;
            world.Step([new WorldCommand(2, 1, 1, mine ? CommandKind.UseAbility : CommandKind.Enter, unit,
                Action: mine ? "harvest" : null) { ContactId = mark.OrderId }]);
            for (int i = 0; i < 110; i++) world.Step();
            frames.TryPublish(world);
            using var seen = frames.AcquireLatest()!;
            var actor = seen.Poses.ToArray().Single(p => p.Id == unit);
            Check(mine ? actor.Supply.Automatic && actor.Supply.Mine == site : actor.Carrier == site, "site action did not resume");
        });

        test("Sensors: AttackMove keeps firing on memory until inspection, then resumes", () =>
        {
            var weapon = new WeaponDefinition(8192, 8192, 1, 1, windupTicks: 0);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("gun", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None,
                        sensors: new(detectors: [new("radar", Radar, 8192)])),
                    new("building", 100, movable: false, sensors: new(signatures: ["visual", Radar]),
                        footprint: new(1, 1, [new(0, 0, new(false))])),
                    new("scout", 100, body: BodyShape.None, visionRadius: 4096)
                ], 16384, 8192, navigationGrid: new(16, 8), players: Players);
            WorldPosition site = new(7680, 3584);
            var gun = world.AddInitialUnit(0, new(1536, 3584), 1);
            var building = world.AddInitialUnit(1, site, 2);
            var scout = world.AddInitialUnit(2, new(7680, 4608), 1);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            world.Step([new(1, 1, 1, CommandKind.SetStance, gun, Amount: (int)UnitStance.Aggressive),
                new(1, 1, 2, CommandKind.AttackMove, gun, new(13824, 3584))]);
            world.Step([new(2, 0, 1, CommandKind.Remove, scout)]);
            world.Step([new(3, 0, 1, CommandKind.Destroy, building)]);
            frames.TryPublish(world);
            using var memory = frames.AcquireLatest(1)!;
            var mark = memory.Contacts[0].Knowledge;
            Check(mark.Team == 2 && memory.Poses[0].Guide?.ContactId == mark.OrderId &&
                world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Position == site && e.TargetEntity == default),
                $"AttackMove dropped hidden target: {memory.Poses[0].Guide}");
            world.Step([new WorldCommand(4, 1, 3, CommandKind.CaptureTarget, gun) { ContactId = mark.OrderId }]);
            Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired),
                "invalid replacement interrupted fire on memory");
            world.Step([new(5, 0, 1, CommandKind.Spawn, Position: new(7680, 4608), UnitType: 2, Owner: 1)]);
            frames.TryPublish(world);
            using var inspected = frames.AcquireLatest(1)!;
            Check(inspected.Poses[0].Guide?.Kind == UnitActionKind.AttackMove &&
                !world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired), "inspection failed to resume route");
        });

        test("Sensors: explicit attacks and abilities can start after hidden destruction", () =>
        {
            var weapon = new WeaponDefinition(8192, 8192, 1, 1, windupTicks: 0);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("gun", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None),
                    new("building", 100, movable: false, footprint: new(1, 1, [new(0, 0, new(false))])),
                    new("scout", 100, body: BodyShape.None, visionRadius: 4096, sensors: new()),
                    new("caster", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None,
                        abilities: [new("strike", "main")])
                ], 16384, 8192, navigationGrid: new(16, 8), players: Players);
            WorldPosition site = new(7680, 3584);
            var gun = world.AddInitialUnit(0, new(1536, 3584), 1);
            var caster = world.AddInitialUnit(3, new(1536, 4608), 1);
            var building = world.AddInitialUnit(1, site, 2);
            var scout = world.AddInitialUnit(2, new(7680, 4608), 1);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            world.Step([new(1, 0, 1, CommandKind.Remove, scout)]);
            world.Step([new(2, 0, 1, CommandKind.Destroy, building)]);
            frames.TryPublish(world);
            using var memory = frames.AcquireLatest(1)!;
            long mark = memory.Contacts[0].Knowledge.OrderId;
            world.Step([new WorldCommand(3, 1, 1, CommandKind.AttackContact, gun) { ContactId = mark },
                new WorldCommand(3, 1, 2, CommandKind.UseAbility, caster, Action: "strike") { ContactId = mark }]);
            Check(world.Events.ToArray().Count(e => e.Kind == WorldEventKind.WeaponFired &&
                e.TargetEntity == default && e.Position == site) == 2, "could not issue orders to an empty remembered site");
            world.Step([new(4, 0, 1, CommandKind.Spawn, Position: new(7680, 4608), UnitType: 2, Owner: 1)]);
            world.Step([new WorldCommand(5, 1, 3, CommandKind.AttackContact, gun) { ContactId = mark }]);
            Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.CommandDenied) &&
                !world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired), "expired memory still accepted orders");
        });

        test("Sensors: anonymous tracks require an explicit order, compatible layer and threshold", () =>
        {
            foreach (bool colored in new[] { false, true })
            foreach (bool airborne in new[] { false, true })
            foreach (var minimum in new SensorDisplay?[] { null, SensorDisplay.Contact })
            {
                var weapon = new WeaponDefinition(8192, 8192, 1, 1, windupTicks: 0, minimumContact: minimum);
                using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, ColoredRadar = colored },
                    [
                        new("gun", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None,
                            sensors: new(detectors: [new("radar", Radar, 8192)])),
                        new("target", 100, sensors: new(signatures: ["visual", Radar]),
                            flight: airborne ? new(categories: new(["air", "helicopter"])) : null)
                    ], 16384, 8192, players: Players);
                var gun = world.AddInitialUnit(0, new(1024, 2048), 1);
                world.AddInitialUnit(1, new(4096, 2048, airborne ? 2048 : 0), 2);
                var frames = new FrameExchange();
                frames.TryPublish(world);
                using var frame = frames.AcquireLatest(1)!;
                var mark = frame.Contacts[0].Knowledge;
                Check(mark.Team == (colored ? 2u : null) && mark is { UnitType: null, Level: SensorDisplay.Contact } &&
                    mark.Class == (airborne ? ContactClass.UnknownAir : ContactClass.Unknown), $"wrong anonymous marker {mark}");
                for (int tick = 1; tick <= 6; tick++)
                {
                    if (tick == 1) world.Step([new(1, 1, 1, CommandKind.AttackMove, gun, new(12288, 2048))]);
                    else world.Step();
                    Check(!world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired), "anonymous auto fire");
                }
                world.Step([new WorldCommand(7, 1, 2, CommandKind.AttackContact, gun) { ContactId = mark.OrderId }]);
                Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired) ==
                    (!airborne && minimum == SensorDisplay.Contact), $"wrong direct attack for {mark}/{minimum}");
            }
        });

        test("Sensors: radar rules determine automatic and direct fire after restoring a track", () =>
        {
            foreach (var mode in new CommandKind?[] { CommandKind.AttackMove, CommandKind.Patrol, CommandKind.HoldPosition, null })
            foreach (var style in Enum.GetValues<ContactDisplayStyle>())
            foreach (var (colored, seen, minimum, fires) in new (bool, bool, SensorDisplay?, bool)[]
                {
                    (false, false, null, false), (true, false, null, true), (false, true, null, true),
                    (true, false, SensorDisplay.Identified, false), (true, true, SensorDisplay.Visible, false),
                    (false, true, SensorDisplay.Identified, style == ContactDisplayStyle.IdentifiedModels),
                    (true, true, SensorDisplay.Identified, style == ContactDisplayStyle.IdentifiedModels)
                })
            {
                var weapon = new WeaponDefinition(8192, 8192, 1, 1, windupTicks: 0, minimumContact: minimum);
                Check(weapon.MinimumContact == (minimum ?? SensorDisplay.Affiliated), "wrong default threshold");
                SimulationWorld Create()
                {
                    var w = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, ColoredRadar = colored, RadarStyle = style },
                        [
                            new("gun", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None,
                                sensors: new(detectors: [new("radar", Radar, 8192, SensorDisplay.Classified)])),
                            new("target", 100, sensors: new(signatures: ["visual", Radar])),
                            new("observer", 100, body: BodyShape.None, visionRadius: 2048)
                        ], 16384, 8192, players: Players);
                    w.AddInitialUnit(0, new(1024, 2048), 1);
                    w.AddInitialUnit(1, new(4096, 2048), 2);
                    if (seen) w.AddInitialUnit(2, new(4096, 3072), 1);
                    return w;
                }
                using var original = Create();
                var frames = new FrameExchange();
                frames.TryPublish(original);
                if (seen) original.Step([new(1, 0, 1, CommandKind.Remove, new(3))]);
                using var world = SimulationWorld.RestoreSnapshot(original.CaptureSnapshot(), Create);
                frames.TryPublish(world);
                using var frame = frames.AcquireLatest(1)!;
                var mark = frame.Contacts[0].Knowledge;
                bool model = seen && style == ContactDisplayStyle.IdentifiedModels;
                var level = model ? SensorDisplay.Identified : seen || colored ? SensorDisplay.Affiliated : SensorDisplay.Classified;
                Check(mark.Level == level && mark.ShowsModel == model && !world.IsVisible(1, new(2)) &&
                    mark.UnitType.HasValue == seen && mark.Team == (seen || colored ? 2u : null), $"wrong track {mark}");
                bool fired = false;
                for (int i = 0; i < 6; i++)
                {
                    if (i == 0 && mode.HasValue) world.Step([new(world.Tick + 1, 1, 1, mode.Value, new(1), new(12288, 2048))]);
                    else world.Step();
                    var events = world.Events.ToArray();
                    Check(!events.Any(e => e.Kind == WorldEventKind.CommandDenied), $"denied {mode}");
                    fired |= events.Any(e => e.Kind == WorldEventKind.WeaponFired && e.TargetEntity == default && e.Position == mark.Position);
                }
                Check(fired == fires, $"automatic fire for {mode}/{mark}/{minimum} was {fired}");
                if (mode is null)
                {
                    world.Step([new WorldCommand(world.Tick + 1, 1, 2, CommandKind.AttackContact, new(1)) { ContactId = mark.OrderId }]);
                    var events = world.Events.ToArray();
                    Check(events.Any(e => e.Kind == WorldEventKind.InvalidOrder) != fires &&
                        events.Any(e => e.Kind == WorldEventKind.WeaponFired) == fires, $"direct fire for {mark}/{minimum}");
                }
            }
        });

        test("Sensors: classified ship, drone, helicopter and airplane stay anonymous", () =>
        {
            var signature = new SensorDefinition(signatures: ["visual", Radar]);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("radar", 100, sensors: new(detectors: [new("radar", Radar, 16384, SensorDisplay.Classified)])),
                    new("ship", 100, sensors: signature, targetCategories: new(["ground", "ship"])),
                    new("drone", 100, sensors: signature, flight: new(categories: new(["air", "plane", "drone"]))),
                    new("helicopter", 100, sensors: signature, flight: new(categories: new(["air", "helicopter"]))),
                    new("plane", 100, sensors: signature, flight: new(FlightMode.ForwardFlight, categories: new(["air", "airplane"])))
                ], 16384, 8192, players: Players);
            world.AddInitialUnit(0, new(1024, 2048), 1);
            for (int i = 1; i <= 4; i++) world.AddInitialUnit(i, new(2048 + 2048 * i, 2048), 2);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using var frame = frames.AcquireLatest(1)!;
            var contacts = frame.Contacts.ToArray();
            Check(contacts.All(c => c.Knowledge is { Team: null, UnitType: null }) &&
                contacts.Select(c => c.Knowledge.Class).SequenceEqual(
                    [ContactClass.Ship, ContactClass.AirDrone, ContactClass.Helicopter, ContactClass.Plane]), "wrong radar classes");
        });

        test("Sensors: sandbox howitzer stops on a classified enemy building and ignores closer anonymous marks", () =>
        {
            var howitzer = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units.Single(u => u.Id == "howitzer");
            Check(howitzer.Weapon!.MinimumContact == SensorDisplay.Contact, "howitzer lost direct fire on unknown contacts");
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, ColoredRadar = true },
                [
                    howitzer,
                    new("radar", 100, body: BodyShape.None, sensors: new(detectors: [
                        new("radar", Radar, 18432, SensorDisplay.Classified), new("radar", "unknown", 18432)])),
                    new("building", 500, movable: false, sensors: new(signatures: ["visual", Radar])),
                    new("unknown", 100, sensors: new(signatures: ["visual", "unknown"]))
                ], 24576, 8192, navigationGrid: new(24, 8), players: Players);
            var gun = world.AddInitialUnit(0, new(1536, 3584), 1);
            world.AddInitialUnit(1, new(1536, 1536), 1);
            WorldPosition site = new(15872, 3584);
            var building = world.AddInitialUnit(2, site, 2);
            world.AddInitialUnit(3, new(12800, 3584), 2);
            world.Step([new(1, 1, 1, CommandKind.AttackMove, gun, new(22016, 3584))]);
            var frames = new FrameExchange();
            for (int tick = 0; tick < 50; tick++)
            {
                if (world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == gun))
                {
                    frames.TryPublish(world);
                    using var frame = frames.AcquireLatest(1)!;
                    var mark = frame.Contacts.ToArray().Single(c => c.Knowledge.Position == site).Knowledge;
                    Check(!world.IsVisible(1, building) && mark is { Level: SensorDisplay.Affiliated, Class: ContactClass.Building } &&
                        frame.Poses[0].Guide?.ContactId == mark.OrderId, "howitzer did not lock onto the classified marker");
                    return;
                }
                world.Step();
            }
            throw new Exception("AttackMove failed to fire the sandbox howitzer");
        });

        test("Sensors: AttackMove acquires identified radar targets and obeys stance changes", () =>
        {
            var weapon = new WeaponDefinition(8192, 8192, 1, 1, windupTicks: 0, minimumContact: SensorDisplay.Identified);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("gun", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None,
                        sensors: new(detectors: [new("radar", Radar, 8192, SensorDisplay.Identified)])),
                    new("target", 100, sensors: new(signatures: ["visual", Radar]))
                ], 16384, 8192, players: Players);
            var gun = world.AddInitialUnit(0, new(1024, 2048), 1);
            world.AddInitialUnit(1, new(4096, 2048), 2);
            world.Step([new(1, 1, 1, CommandKind.AttackMove, gun, new(12288, 2048))]);
            for (int i = 0; i < 4; i++) world.Step();
            Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.TargetEntity == default),
                "AttackMove bypassed an identified radar target");
            world.Step([new(6, 1, 2, CommandKind.SetStance, gun, Amount: (int)UnitStance.HoldFire)]);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using var frame = frames.AcquireLatest(1)!;
            Check(frame.Poses[0].Guide?.Kind == UnitActionKind.AttackMove &&
                !world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired), "HoldFire did not resume the route");
        });

        test("Sensors: satellite recon stacks per radar, reveals stealth and survives snapshots", () =>
        {
            WorldPosition first = new(15872, 4608), second = new(15872, 10752);
            EntityId radarA = new(1), radarB = new(2), concealed = new(3), enemyRadar = new(4), spectatorUnit = new(5);
            SimulationWorld Create()
            {
                var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                    [
                        new("radar", 100, movable: false, body: BodyShape.None,
                            sensors: new(detectors: [new("radar", Radar, 20480)]),
                            abilities: [new("sweep", "", GroundTarget: true, Kind: AbilityKind.Recon, Range: 2048, DurationTicks: 3, CooldownTicks: 6)]),
                        new("stealth", 100, movable: false, body: BodyShape.None, sensors: new(stealthRange: 3072)),
                        new("scout", 100, movable: false, body: BodyShape.None, sensors: new(signatures: ["visual", Radar]))
                    ], 24576, 16384, players: Players);
                world.AddInitialUnit(0, new(1536, 1536), 1);
                world.AddInitialUnit(0, new(2560, 1536), 1);
                world.AddInitialUnit(1, first, 2);
                world.AddInitialUnit(0, new(1536, 2560), 2);
                world.AddInitialUnit(2, second, 2);
                world.RestrictCommandsToPlayers();
                return world;
            }

            WorldCommand Cast(long tick, WorldPosition point) =>
                new(tick, 1, 1, CommandKind.UseAbility, radarB, point,
                    Recipients: new([radarB, radarA]), Action: "sweep");

            using var world = Create();
            world.Step([Cast(1, first) with { Entity = enemyRadar, Recipients = null }]);
            Check(!world.IsVisible(1, concealed) && world.VisionSources.IsEmpty,
                "An enemy radar supplied vision to an unauthorized actor");
            world.Step([Cast(2, first)]);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using (var blue = frames.AcquireLatest(1)!)
                Check(blue.AbilityCooldowns.SequenceEqual([new(radarA, 0, 8)]) &&
                    blue.Poses.ToArray().Any(p => p.Id == concealed) &&
                    blue.FogStates[(first.Y / 1024) * blue.FogColumns + first.X / 1024] == CellVisibility.Visible,
                    "First cast did not spend exactly one radar, reveal a concealed unit and expose terrain");
            using (var red = frames.AcquireLatest(2)!)
                Check(red.AbilityCooldowns.IsEmpty, "Another player's frame exposed the cooldown");
            Check(!world.IsVisible(3, concealed) && !world.IsVisible(1, spectatorUnit), "Reveal escaped its owner or radius");

            world.Step([Cast(3, second)]);
            world.Step([Cast(4, new(20992, 4608))]);
            frames.TryPublish(world);
            using (var blue = frames.AcquireLatest(1)!)
                Check(blue.AbilityCooldowns.SequenceEqual([new(radarA, 0, 8), new(radarB, 0, 9)]) &&
                    blue.VisionSources.Length == 2 && blue.Poses.ToArray().Any(p => p.Id == spectatorUnit),
                    "The second caster or cooldown exhaustion was not honored");
            Check(world.Count == 5 && world.Events.ToArray().Any(e => e.Kind == WorldEventKind.ActionUnavailable),
                "Recon created a gameplay actor or accepted an unavailable cast");
            using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            Check(copy.Report().StateHash == world.Report().StateHash && copy.IsVisible(1, concealed),
                "Active recon or its cooldown did not survive restore");
            for (int tick = 5; tick < 8; tick++) { world.Step(); copy.Step(); }
            Check(!world.IsVisible(1, concealed) && !world.IsVisible(1, spectatorUnit) &&
                world.Fog!.At(1, first) == CellVisibility.Explored, "Expired reveal did not restore fog and stealth");
            frames.TryPublish(world);
            using (var blue = frames.AcquireLatest(1)!)
                Check(blue.Contacts is [{ Knowledge: { UnitType: 2, Id: > 0 }, Health: null, States: null }] &&
                    blue.Contacts[0].Knowledge.Position == second && copy.Report().StateHash == world.Report().StateHash,
                    "Continuous radar lost the type seen during recon, disclosed live fields or diverged after restore");
            world.Step([Cast(8, first)]); copy.Step([Cast(8, first)]);
            Check(world.IsVisible(1, concealed) && copy.Report().StateHash == world.Report().StateHash,
                "The earliest radar did not become ready at the same tick after recovery");
        });

        test("Sensors: an HQ built by the crane reveals a distant radar contact until removal", () =>
        {
            var catalog = TestContent.Manifest("topdown/game.yaml").LoadUnits();
            int Type(string id) => catalog.Units.ToList().FindIndex(unit => unit.Id == id);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 }, catalog.Units,
                65536, 32768, navigationGrid: new(64, 32), players: [new(1, "Blue", 10000), new(2, "Red")]);
            var crane = world.AddInitialUnit(Type("crane"), new(2560, 8704), 1);
            var enemy = world.AddInitialUnit(Type("tank"), new(40960, 8704), 2);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using (var before = frames.AcquireLatest(1)!) Check(before.Contacts.Length == 0, "radar worked before construction");
            world.Step([new(1, 1, 1, CommandKind.PlanConstruction, crane, new(8192, 8704), Action: "site-radar")]);
            for (int i = 0; i < 320; i++) world.Step();
            frames.TryPublish(world);
            EntityId hq;
            using (var frame = frames.AcquireLatest(1)!)
            {
                hq = frame.Poses.ToArray().Single(p => p.UnitType == Type("headquarters")).Id;
                Check(frame.Contacts.Length == 1 && frame.Contacts[0].Knowledge.Position == new WorldPosition(40960, 8704) &&
                    !world.IsVisible(1, enemy), "completed HQ did not discover the target at its radar boundary");
            }
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Remove, hq)]);
            frames.TryPublish(world);
            using var after = frames.AcquireLatest(1)!;
            Check(after.Contacts.Length == 0, "removed HQ kept revealing targets");
        });

        test("Sensors: YAML compiles profiles and affects the gameplay fingerprint", () =>
        {
            UnitCatalog Load(int range) => UnitCatalog.Load([new("sensors", $$"""
                scout:
                  Health: {HP: 100}
                  Sensors:
                    Signatures: [visual, radar.vehicle]
                    Detectors:
                      - {Channel: radar, Signature: radar.vehicle, Range: {{range}}, Display: Identified, States: true}
                """)]);
            var first = Load(2048);
            var detector = first.Units[0].Sensors!.Detectors[0];
            Check(detector.Display == SensorDisplay.Identified && detector.Fields == LiveObservationFields.States &&
                first.Summary != Load(2049).Summary, "sensor profile was not compiled or fingerprinted");
        });

        test("Sensors: radar continuity preserves type, while live fields are sampled per frame", () =>
        {
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("radar", 100, body: BodyShape.None, sensors: new(detectors: [new("radar", Radar, 8192)])),
                    new("scanner", 100, body: BodyShape.None, sensors: new(detectors:
                        [new("radar", Radar, 8192, fields: LiveObservationFields.All)])),
                    new("target", 100, states: ["lit"], body: BodyShape.None),
                    new("observer", 100, body: BodyShape.None, visionRadius: 2048)
                ], 16384, 8192, players: Players);
            var radar = world.AddInitialUnit(0, new(1024, 2048), 1);
            var target = world.AddInitialUnit(2, new(8192, 2048), 2);
            world.GrantSignature(target, Radar);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using var old = frames.AcquireLatest(1)!;
            var first = old.Contacts[0];
            Check(old.Poses.Length == 1 && first.Knowledge.UnitType is null && first.Health is null && first.States is null &&
                old.FogStates[2 * old.FogColumns + 8] == CellVisibility.Unknown, "anonymous radar revealed model, terrain or fields");
            using (var other = frames.AcquireLatest(3)!)
                Check(other.Poses.Length == 0 && other.Contacts.Length == 0, "contact was shared with another player");

            world.Step([new(1, 1, 1, CommandKind.Aim, radar, TargetEntity: target)]);
            Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.CommandDenied), "radar contact enabled an address command");
            world.Step([
                new(2, 0, 1, CommandKind.Spawn, Position: new(8192, 2048), UnitType: 3, Owner: 1),
                new(2, 0, 2, CommandKind.Spawn, Position: new(1024, 3072), UnitType: 1, Owner: 1)
            ]);
            var spawned = world.Events.ToArray();
            var observer = spawned.Single(e => e.Kind == WorldEventKind.Spawned && e.UnitType == 3).Entity;
            var scanner = spawned.Single(e => e.Kind == WorldEventKind.Spawned && e.UnitType == 1).Entity;
            frames.TryPublish(world);
            using (var optical = frames.AcquireLatest(1)!)
                Check(optical.Contacts.Length == 0 && optical.Poses.ToArray().Any(p => p.Id == target), "model did not take precedence");

            world.Step([new(3, 0, 1, CommandKind.Remove, observer), new(3, 2, 2, CommandKind.SetVisualStates, target, States: 1)]);
            frames.TryPublish(world);
            using (var scanned = frames.AcquireLatest(1)!)
            {
                var contact = scanned.Contacts[0];
                Check(contact.Knowledge.Id == first.Knowledge.Id && contact.Knowledge is { UnitType: 2, Team: 2, Level: SensorDisplay.Affiliated } &&
                    contact.Knowledge.ObservedTick > contact.Knowledge.IdentifiedTick && contact.Health == 100 && contact.States == 1,
                    "continuous scan failed to retain type or read live data");
            }
            world.Step([new(4, 0, 1, CommandKind.Remove, scanner)]);
            frames.TryPublish(world);
            using (var radarOnly = frames.AcquireLatest(1)!)
                Check(radarOnly.Contacts[0] is { Health: null, States: null, Knowledge.UnitType: 2 }, "live fields survived the scanner");

            long silence = world.GrantSignature(target, Radar, suppress: true);
            world.SynchronizeVisibility();
            Check(world.RevokeSensorGrant(target, silence), "radar signature grant was not revoked");
            frames.TryPublish(world);
            using var reacquired = frames.AcquireLatest(1)!;
            Check(reacquired.Contacts[0].Knowledge.Id != first.Knowledge.Id && reacquired.Contacts[0].Knowledge is { UnitType: null, Team: null } &&
                old.Contacts[0] == first, "track relinked after loss or an old lease changed");
        });

        test("Sensors: terrain and timed concealment compose on a fully visible map", () =>
        {
            var forest = new ConcealmentDefinition("optical", "forest", terrain: 1);
            var cloak = new ConcealmentDefinition("optical", "cloak");
            var grid = new NavigationGrid(8, 4, terrain: Enumerable.Range(0, 32).Select(i => i == 12 ? (byte)1 : (byte)0));
            var locomotor = new Locomotor("test", [TerrainRule.Ground, TerrainRule.Ground]);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, FogMode = FogMode.Visible },
                [
                    new("forest-scan", 100, locomotor: locomotor, body: BodyShape.None, sensors: new(detectors:
                        [new("optical", "visual", 2048, SensorDisplay.Model, ["forest"])])),
                    new("cloak-scan", 100, locomotor: locomotor, body: BodyShape.None, sensors: new(detectors:
                        [new("optical", "visual", 2048, SensorDisplay.Model, ["cloak"])])),
                    new("target", 100, locomotor: locomotor, body: BodyShape.None, sensors: new(concealments: [forest]))
                ], 8192, 4096, navigationGrid: grid, players: Players);
            var scanner = world.AddInitialUnit(0, new(2048, 1024), 1);
            world.AddInitialUnit(1, new(2048, 1024), 1);
            var target = world.AddInitialUnit(2, new(4096, 1024), 2);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using (var frame = frames.AcquireLatest(1)!)
                Check(frame.FogStates.IsEmpty && frame.Poses.ToArray().Single(p => p.Id == target).Health == 0,
                    "range boundary, live field policy or Visible mode is incorrect");
            Check(!world.IsVisible(3, target), "full terrain vision bypassed concealment");
            world.GrantConcealment(target, cloak, durationTicks: 1);
            world.SynchronizeVisibility();
            Check(!world.IsVisible(1, target), "two different sensors bypassed independent constraints");
            world.Step([]);
            Check(world.IsVisible(1, target), "timed cloak did not expire");

            long a = world.GrantSignature(target, "visual", suppress: true);
            long b = world.GrantSignature(target, "visual", suppress: true);
            Check(!world.RevokeSensorGrant(scanner, a) && world.RevokeSensorGrant(target, a), "wrong grant owner");
            world.SynchronizeVisibility();
            Check(!world.IsVisible(1, target), "one suppression removed another");
            Check(world.RevokeSensorGrant(target, b), "second suppression missing");
            world.Step([new(2, 0, 1, CommandKind.Remove, scanner)]);
            Check(!world.IsVisible(1, target), "removed detector still observed the target");
            world.Step([new(3, 2, 1, CommandKind.Move, target, Position: new(5120, 1024))]);
            for (int i = 0; i < 8; i++) world.Step([]);
            Check(world.IsVisible(1, target), "leaving the forest did not restore ordinary sight");
        });

        test("Sensors: named terrain conditions gate independent concealment and animation across movement and snapshots", () =>
        {
            var grid = new NavigationGrid(8, 4, terrain: Enumerable.Range(0, 32).Select(i => (byte)((i % 8) switch { 3 => 1, 5 => 2, _ => 0 })));
            var locomotor = new Locomotor("test", [TerrainRule.Ground, TerrainRule.Ground, TerrainRule.Ground]);
            var inCover = new ConditionRequirement(["cover"]);
            var outOfCover = new ConditionRequirement(excluded: ["cover"]);
            var afloat = new ConditionRequirement(["afloat"], ["cover"]);
            var cover = new TerrainConditionDefinition(new Dictionary<byte, string[]> { [1] = ["cover"] });
            UnitDefinition[] types =
            [
                new("scout", 100, locomotor: locomotor, body: BodyShape.None, terrainConditions: cover,
                    sensors: new(concealments: [new("optical", "camouflage", condition: inCover)])),
                new("amphibian", 100, ["idle", "move", "swim-idle", "swim"], ["swimming"], locomotor, body: BodyShape.None,
                    terrainConditions: new(new Dictionary<byte, string[]> { [2] = ["afloat"] }),
                    conditionalStates: [new("swimming", afloat, "swim-idle", "swim")]),
                new("cover-only", 100, locomotor: locomotor, body: BodyShape.None, terrainConditions: cover)
            ];
            SimulationWorld Create()
            {
                var world = new SimulationWorld(types, 8192, 4096, navigationGrid: grid, players: Players);
                world.AddInitialUnit(0, new(3584, 1536), 2);
                world.AddInitialUnit(1, new(5632, 2560), 2);
                world.AddInitialUnit(2, new(3584, 2560), 2);
                return world;
            }
            static EntityPose Pose(SimulationWorld world, uint id)
            {
                var poses = new EntityPose[world.Count];
                world.CopyPoses(poses);
                return poses.Single(pose => pose.Id.Value == id);
            }
            using var original = Create();
            original.Step([]);
            Check(original.MeetsCondition(new(1), inCover) && !original.MeetsCondition(new(1), outOfCover) &&
                Pose(original, 1).Cloaked && !original.IsVisible(1, new(1)),
                "The sensor gate did not conceal the scout.");
            Check(original.MeetsCondition(new(3), inCover) && original.IsVisible(1, new(3)), "A producer granted concealment on its own.");
            Check(original.MeetsCondition(new(2), afloat) && Pose(original, 2).Presentation.Body.Animation == types[1].AnimationIndex("swim-idle"),
                "An amphibian spawned on water without its idle animation.");
            using var restored = SimulationWorld.RestoreSnapshot(original.CaptureSnapshot(), Create);
            Check(restored.Report() == original.Report() && Pose(restored, 2) == Pose(original, 2), "Named conditions did not survive restore.");
            WorldCommand[] leave =
            [
                new(2, 2, 1, CommandKind.Move, new(1), Position: new(4608, 1536)),
                new(2, 2, 2, CommandKind.Move, new(2), Position: new(6656, 2560))
            ];
            original.Step(leave); restored.Step(leave);
            Check(Pose(original, 2).Presentation.Body.Animation == types[1].AnimationIndex("swim"), "Moving in water did not select the swim animation.");
            for (int i = 0; i < 12; i++) { original.Step([]); restored.Step([]); }
            Check(!original.MeetsCondition(new(1), inCover) && original.MeetsCondition(new(1), outOfCover) && original.IsVisible(1, new(1)) &&
                !original.MeetsCondition(new(2), afloat) && Pose(original, 2).Presentation.Body.Animation == types[1].IdleAnimation &&
                restored.Report() == original.Report(), "Leaving terrain did not revoke the effects on the same timeline.");
        });

        test("Sensors: contact attack checks weapon threshold and fires without an entity lock", () =>
        {
            (SensorDisplay Minimum, SensorDisplay Observed, int MinRange, bool Fires)[] cases =
            [
                (SensorDisplay.Contact, SensorDisplay.Contact, 0, true),
                (SensorDisplay.Classified, SensorDisplay.Contact, 0, false),
                (SensorDisplay.Classified, SensorDisplay.Classified, 0, true),
                (SensorDisplay.Identified, SensorDisplay.Classified, 0, false),
                (SensorDisplay.Identified, SensorDisplay.Identified, 0, true),
                (SensorDisplay.Visible, SensorDisplay.Identified, 0, false),
                (SensorDisplay.Identified, SensorDisplay.Identified, 4096, false)
            ];
            foreach (var (minimum, observed, minRange, fires) in cases)
            {
                var weapon = new WeaponDefinition(4096, 4096, 25, 40, windupTicks: 0, minimumContact: minimum, minRange: minRange);
                using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                    [
                        new("gun", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None, sensors: new(detectors: [new("radar", Radar, 8192, observed)])),
                        new("target", 100, sensors: new(signatures: ["visual", Radar]))
                    ], 16384, 8192, players: Players);
                world.RestrictCommandsToPlayers();
                var gun = world.AddInitialUnit(0, new(1024, 2048), 1);
                var target = world.AddInitialUnit(1, new(4096, 2048), 2);
                var frames = new FrameExchange();
                frames.TryPublish(world);
                using var frame = frames.AcquireLatest(1)!;
                var contact = frame.Contacts[0].Knowledge;
                Check(contact.Level == observed && contact.Class == (observed == SensorDisplay.Contact ? ContactClass.Unknown : ContactClass.Infantry) &&
                    frame.Poses.Length == 1, "wrong contact disclosure");
                var attack = new WorldCommand(1, 1, 1, CommandKind.AttackContact, gun) { ContactId = contact.Id };
                world.Step([attack with { Issuer = 3, Owner = 1 }]);
                Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.CommandDenied), "another player could use this contact");
                world.Step([attack with { Tick = 2 }]);
                var events = world.Events.ToArray();
                Check(events.Any(e => e.Kind == WorldEventKind.WeaponFired) == fires, $"unexpected fire for {minimum}/{observed}");
                if (minRange > 0)
                {
                    frames.TryPublish(world);
                    using var held = frames.AcquireLatest(1)!;
                    Check(held.Poses[0].Current.X == 1024, "The contact order moved closer inside MinRange.");
                }
                if (fires)
                {
                    var shot = events.Single(e => e.Kind == WorldEventKind.WeaponFired);
                    Check(shot.TargetEntity == default && shot.Position == contact.Position &&
                        events.Any(e => e.Kind == WorldEventKind.Damaged && e.Entity == target && e.Amount == 25),
                        "contact fire used an entity lock or did not trace the shot");
                }
            }
        });

        test("Sensors: losing a radar contact stops attack and a launched missile holds the measured destination", () =>
        {
            var weapon = new WeaponDefinition(4096, 4096, 25, 1, windupTicks: 0, projectile: ProjectileKind.Missile,
                projectileSpeed: 512, minimumContact: SensorDisplay.Contact);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("gun", 100, ["idle", "move", "fire"], weapon: weapon, body: BodyShape.None),
                    new("radar", 100, body: BodyShape.None, sensors: new(detectors: [new("radar", Radar, 8192)])),
                    new("target", 100, sensors: new(signatures: ["visual", Radar]))
                ], 16384, 8192, speedPerTick: 1024, players: Players);
            var gun = world.AddInitialUnit(0, new(1024, 2048), 1);
            var radar = world.AddInitialUnit(1, new(1024, 3072), 1);
            var target = world.AddInitialUnit(2, new(4096, 2048), 2);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using var frame = frames.AcquireLatest(1)!;
            var contact = frame.Contacts[0].Knowledge;
            world.Step([new WorldCommand(1, 1, 1, CommandKind.AttackContact, gun) { ContactId = contact.Id }]);
            Check(world.ProjectileCount == 1, "missile was not launched");
            world.Step([new(2, 0, 1, CommandKind.Remove, radar), new(2, 2, 1, CommandKind.Move, target, new(4096, 6144))]);
            var events = world.Events.ToArray().ToList();
            for (int i = 0; i < 8; i++) { world.Step(); events.AddRange(world.Events.ToArray()); }
            Check(events.All(e => e.Kind is not (WorldEventKind.WeaponFired or WorldEventKind.Damaged)) &&
                events.Any(e => e.Kind == WorldEventKind.ProjectileImpact && e.Position == contact.Position && e.TargetEntity == default),
                "lost contact kept firing or the missile chased a hidden entity");
        });
    }
}
