using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using static NavigationChecks;

internal static class AviationChecks
{
    private static UnitDefinition Aircraft(FlightDefinition? flight = null, WeaponDefinition? weapon = null, string id = "aircraft", int ammo = 0) =>
        new(id, 200, ["idle", "move", "fire"], armor: "Mechanical",
            flight: flight ?? new(), weapons: weapon is null ? [] : [new("main", weapon, FireWhileMoving: true, AmmoPool: ammo > 0 ? "main" : null)],
            ammo: ammo > 0 ? new(new AmmoPoolDefinition("main", ammo)) : null,
            onAmmoDepleted: ammo > 0 ? AmmoDepletion.ReturnAndResume : AmmoDepletion.None);
    private static UnitDefinition Base(int slots = 1, bool runway = false) => new("base", 1000, movable: false,
        footprint: new(8, 8, from y in Enumerable.Range(0, 8) from x in Enumerable.Range(0, 8) select new FootprintCell(x, y, new(false, false), true)),
        airbase: new(Enumerable.Range(0, slots).Select(i => new WorldPosition((i % 2 == 0 ? -1 : 1) * 2048, i / 2 * 2048)), reloadTicks: 2,
            runwayStart: runway ? new(0, 2048) : null, runwayEnd: runway ? new(0, -2048) : null, keepsParking: runway));
    private static EntityPose Pose(SimulationWorld w, EntityId id) => Poses(w).Single(p => p.Id == id);
    private static void Step(SimulationWorld w, int ticks) { for (int i = 0; i < ticks; i++) w.Step(); }
    public static void Run(Action<string, Action> test)
    {
        test("Aviation: altitude change reverses while moving and survives a snapshot", () =>
        {
            var action = new AbilityDefinition("altitude", "", Kind: AbilityKind.ChangeAltitude) { LowerAltitude = 1200 };
            NavigationChecks.Reject<ArgumentException>(() => new UnitDefinition("ground", 10, abilities: [action]));
            NavigationChecks.Reject<ArgumentException>(() => new UnitDefinition("low", 10, flight: new(cruiseAltitude: 1200), abilities: [action]));
            SimulationWorld Create()
            {
                var sim = new SimulationWorld([new("ship", 200, flight: new(cruiseAltitude: 4200, verticalSpeed: 20),
                    abilities: [action])], 65536, 65536);
                sim.AddInitialUnit(0, new(16000, 48000, 4200), 1);
                return sim;
            }
            using var world = Create();
            var id = new EntityId(1);
            WorldCommand Toggle(int tick) => new(tick, 0, tick + 1, CommandKind.UseAbility, id, Action: "altitude");
            world.Step([new(1, 0, 1, CommandKind.Move, id, new(16000, 6000)), Toggle(1)]);
            Step(world, 74);
            var half = Pose(world, id);
            NavigationChecks.Check(half.Current.Y < 48000 && half.Current.Elevation == 2700 && half.Flight is { LowerFlight: true, Descent: 1500 },
                "Descent must preserve horizontal movement.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            foreach (var sim in new[] { world, restored })
            {
                sim.Step([Toggle(76)]);
                NavigationChecks.Check(Pose(sim, id).Current.Elevation == 2720, "Mid-flight reversal jumped.");
                Step(sim, 74);
                NavigationChecks.Check(Pose(sim, id).Current.Elevation == 4200 && Pose(sim, id).Flight.Descent == 0, "Return to cruise failed.");
                sim.Step([Toggle(151)]);
                Step(sim, 159);
                NavigationChecks.Check(Pose(sim, id).Current.Elevation == 1200 && Pose(sim, id).Flight.Airborne, "Lower level must hold in hover.");
            }
            NavigationChecks.Check(world.Report().StateHash == restored.Report().StateHash, "Restored flight diverged.");
        });
        test("Aviation: orbital cruise blocks air attacks and only a completed descent enables ground fire", () =>
        {
            var action = new AbilityDefinition("altitude", "", Kind: AbilityKind.ChangeAltitude)
                { LowerAltitude = 1200, OrbitalCruise = true };
            var shipType = new UnitDefinition("corvette", 1000, ["idle", "move", "fire"],
                flight: new(cruiseAltitude: 3200, verticalSpeed: 100), abilities: [action],
                weapons: [new("main", new(8192, 8192, 10, 4, windupTicks: 1))]);
            // Both levels are in reach. Range alone must never protect the ship in this test.
            var aa = new WeaponDefinition(8192, 8192, 10, 4, windupTicks: 1, targets: new(["air"]));
            var defender = new UnitDefinition("defender", 1000, ["idle", "move", "fire"], movable: false,
                weapons: [new("main", aa)]);
            SimulationWorld Create()
            {
                var sim = new SimulationWorld([shipType, defender], 32768, 32768);
                sim.AddInitialUnit(0, new(16000, 16000, 3200), 1);
                sim.AddInitialUnit(1, new(16000, 13000), 2);
                return sim;
            }
            var ship = new EntityId(1);
            var ground = new EntityId(2);
            WorldCommand Change(int tick) => new(tick, 1, tick, CommandKind.UseAbility, ship, Action: "altitude");
            WorldCommand Attack(int tick) => new(tick, 1, tick, CommandKind.AttackTarget, ship, TargetEntity: ground);
            using var world = Create();
            world.Step([Attack(1), new(1, 2, 1, CommandKind.AttackTarget, ground, TargetEntity: ship)]);
            Step(world, 19);
            NavigationChecks.Check(Pose(world, ship).Health == 1000 && Pose(world, ground).Health == 1000 &&
                Pose(world, ship).Order.Phase == OrderPhase.Idle && Pose(world, ground).Order.Phase == OrderPhase.Idle,
                "Orbital attacks were accepted.");
            world.Step([Change(21)]);
            Step(world, 18);
            NavigationChecks.Check(Pose(world, ship).Health < 1000 && Pose(world, ground).Health == 1000, "Unsafe descent or premature return fire.");
            world.Step();
            world.Step([Attack(41)]);
            Step(world, 8);
            int after = Pose(world, ground).Health;
            NavigationChecks.Check(after < 1000, "Ground fire was disabled at the lower level.");
            world.Step([Change(50)]);
            Step(world, 6);
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            foreach (var sim in new[] { world, restored })
            {
                Step(sim, 13);
                int health = Pose(sim, ship).Health;
                Step(sim, 25);
                NavigationChecks.Check(Pose(sim, ship).Flight.Descent == 0 && Pose(sim, ship).Health == health &&
                    Pose(sim, ship).Order.Phase == OrderPhase.Idle && Pose(sim, ground).Health == after,
                    "Combat continued after the return to orbit.");
            }
            NavigationChecks.Check(restored.Report().StateHash == world.Report().StateHash, "Restored orbital battle diverged.");
            var track = new OpenWarfareRTS.Core.Visibility.ContactKnowledge(1, default, 0, 0, 0,
                OpenWarfareRTS.Core.Visibility.ContactClass.Orbital) { Team = 1 };
            NavigationChecks.Check(!aa.CanAttackContact(track) && !aa.MatchesContactType(shipType, track.Orbital),
                "Known orbital contacts must not attract AA.");
        });
        test("Aviation: strike aircraft alternate wing stores, strafe and regain cruise height", () =>
        {
            NavigationChecks.Reject<ArgumentException>(() => new FlightDefinition(attackAltitude: 800));
            NavigationChecks.Reject<ArgumentException>(() => new FlightDefinition(FlightMode.ForwardFlight, attackAltitude: 1536));
            foreach (string layout in new[] { "isometric", "topdown" })
            {
                var catalog = LiveContent.Manifest(layout + "/game.yaml").LoadUnits();
                var type = catalog.Units.Single(u => u.Id == "attack-aircraft");
                var flight = type.Flight!;
                NavigationChecks.Check(catalog.Units.Single(u => u.Id == "bomber").Weapons[0].Outlets is not { Count: > 0 },
                    "Bomber inherited fighter wing stores.");
                using var world = new SimulationWorld([new("plane", 300, ["idle", "move", "fire"],
                    flight: flight, ammo: type.Ammo, onAmmoDepleted: type.OnAmmoDepleted, weapons: type.Weapons), new("target", 3000)], 32768, 32768);
                var plane = world.AddInitialUnit(0, new(16384, 26000, flight.CruiseAltitude), 1);
                var target = world.AddInitialUnit(1, new(16384, 11000), 2);
                var outlets = new List<int>();
                int lowest = flight.CruiseAltitude, rounds = 0;
                bool recovered = false;
                for (int tick = 1; tick <= 110 && !recovered; tick++)
                {
                    if (tick == 1) world.Step([new(1, 0, 1, CommandKind.AttackTarget, plane, TargetEntity: target)]);
                    else world.Step();
                    var pose = Pose(world, plane);
                    lowest = Math.Min(lowest, pose.Current.Elevation);
                    recovered = lowest < flight.CruiseAltitude && pose.Current.Elevation == flight.CruiseAltitude;
                    foreach (var e in world.Events)
                    {
                        if (e.Kind != WorldEventKind.WeaponFired) continue;
                        if (type.Weapons[e.Mount].Id == "main") outlets.Add(e.Outlet);
                        else rounds++;
                    }
                }
                NavigationChecks.Check(recovered && lowest == flight.AttackAltitude && outlets.SequenceEqual([0, 1, 0, 1]) && rounds == 12,
                    $"{layout} strike height {lowest}, recovery {recovered}, outlets {string.Join(",", outlets)}, cannon {rounds}.");
            }
        });
        test("Aviation: a strafing pass hits a column, survives a snapshot and expends independent stores", () =>
        {
            var aircraft = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units.Single(u => u.Id == "attack-aircraft");
            var plane = new EntityId(1);
            SimulationWorld Create()
            {
                var world = new SimulationWorld([new("plane", 300, ["idle", "move", "fire"],
                    flight: aircraft.Flight, ammo: aircraft.Ammo, onAmmoDepleted: aircraft.OnAmmoDepleted, weapons: aircraft.Weapons), new("target", 3000)], 49152, 49152);
                world.AddInitialUnit(0, new(24576, 35000, 5120), 1);
                foreach (int y in new[] { 20000, 18400, 21600 })
                    world.AddInitialUnit(1, new(24576, y), 2);
                return world;
            }

            using var w = Create();
            w.CaptureSnapshot();
            w.Step([new(1, 0, 1, CommandKind.AttackTarget, plane, TargetEntity: new(2))]);
            var hits = new List<WorldPosition>();
            while (w.Tick < 100 && hits.Count < 6)
            {
                w.Step();
                foreach (var e in w.Events)
                    if (e.Kind == WorldEventKind.WeaponFired && aircraft.Weapons[e.Mount].AmmoPool == "cannon")
                        hits.Add(e.Impact!.Value.Position);
            }
            NavigationChecks.Check(hits.Count == 6, "Missing first half of the strafing pass.");
            using var restored = SimulationWorld.RestoreSnapshot(w.CaptureSnapshot(), Create);
            bool gunOnly = false;
            while (w.Tick < 520)
            {
                w.Step();
                restored.Step();
                NavigationChecks.Check(w.Report().StateHash == restored.Report().StateHash, $"Air strike diverged at {w.Tick}.");
                var stores = Pose(w, plane).Ammo;
                foreach (var e in w.Events)
                {
                    if (e.Kind != WorldEventKind.WeaponFired || aircraft.Weapons[e.Mount].AmmoPool != "cannon") continue;
                    hits.Add(e.Impact!.Value.Position);
                    if (hits.Count == 12)
                    {
                        NavigationChecks.Check(stores.Remaining("main") == 4 && stores.Remaining("cannon") == 24, "Wrong ammunition pool used.");
                        NavigationChecks.Check(hits[0].Y - hits[^1].Y > 2800 && hits.Any(p => p.X != 24576) &&
                            Pose(w, new(3)).Health < 3000 && Pose(w, new(4)).Health < 3000,
                            $"The cannon did not sweep both sides of the target: {string.Join(", ", hits)}");
                    }
                    gunOnly |= hits.Count > 24 && stores.Remaining("main") == 0;
                }
                if (stores.Remaining("cannon") == 0) break;
            }
            NavigationChecks.Check(gunOnly && hits.Count == 36, $"Expected a gun-only pass after the rockets ran out, got {hits.Count} rounds.");
        });
        test("Ammo: ReturnAndStay clears the route and leaves the rearmed aircraft parked", () =>
        {
            var aircraft = new UnitDefinition("plane", 100, ["idle", "move", "fire"],
                flight: new(), ammo: new(new AmmoPoolDefinition("main", 1)), onAmmoDepleted: AmmoDepletion.ReturnAndStay,
                weapons: [new("main", new(8192, 8192, 5, 3, 0), AmmoPool: "main")]);
            using var world = new SimulationWorld([Base(), aircraft, new("target", 3000)], 49152, 49152);
            var pad = world.AddInitialUnit(0, new(24576, 30000), 1);
            var plane = world.AddInitialUnit(1, new(24576, 19000, 1536), 1);
            var target = world.AddInitialUnit(2, new(24576, 15000), 2);
            world.Step([new(1, 0, 1, CommandKind.AttackTarget, plane, TargetEntity: target)]);
            Step(world, 300);
            var pose = Pose(world, plane);
            NavigationChecks.Check(pose.Flight.Phase == FlightPhase.Landed && pose.Flight.Airbase == pad &&
                pose.Ammo[0].Remaining == 1 && Pose(world, target).Health == 2995, $"Unexpected return state {pose.Flight}.");
        });
        test("Aviation: an empty secondary magazine does not prevent firing and both refill in service", () =>
        {
            var gun = new WeaponDefinition(8192, 8192, 5, 3, 0);
            var aircraft = new UnitDefinition("plane", 100, ["idle", "move", "fire"],
                flight: new(), ammo: new(new("main", 3), new("aux", 1)), onAmmoDepleted: AmmoDepletion.ReturnAndResume,
                weapons: [new("main", gun, AmmoPool: "main"), new("aux", gun, AmmoPool: "aux")]);
            using var world = new SimulationWorld([Base(), aircraft, new("target", 3000)], 49152, 49152);
            world.AddInitialUnit(0, new(24576, 30000), 1);
            var plane = world.AddInitialUnit(1, new(24576, 19000, 1536), 1);
            var target = world.AddInitialUnit(2, new(24576, 15000), 2);
            int main = 0, aux = 0;
            bool refilled = false;
            for (int tick = 1; tick <= 350 && !refilled; tick++)
            {
                if (tick == 1) world.Step([new(1, 0, 1, CommandKind.AttackTarget, plane, TargetEntity: target)]);
                else world.Step();
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.WeaponFired)
                    {
                        if (e.Mount == 0) main++;
                        else aux++;
                    }
                var f = Pose(world, plane);
                refilled = main == 3 && !f.Flight.Airborne && f.Ammo.Remaining("main") == 3 && f.Ammo.Remaining("aux") == 1;
            }
            NavigationChecks.Check(refilled && aux == 1, $"Independent stores failed: {main}/{aux}, {Pose(world, plane).Flight}.");
        });
        test("Aviation: categories are extensible, canonical and validated before use", () =>
        {
            var a = new TargetCategories(["submarine", "water", "custom.drone"]);
            NavigationChecks.Check(a.Intersects(new(["custom.drone"])), "A game-defined category was lost");
            NavigationChecks.Reject<ArgumentException>(() => new TargetCategories(["air", "air"]));
            var selective = new WeaponDefinition(4096, 4096, 10, 1, targets: new(["air"]), excludedTargets: new(["helicopter"]));
            NavigationChecks.Check(selective.CanTarget(new(["air", "airplane"])) && !selective.CanTarget(new(["air", "helicopter"])), "Category exclusion did not override inclusion");
            NavigationChecks.Reject<ArgumentException>(() => new FlightDefinition(speed: 0));
            var c = UnitCatalog.Load([new("air", "u: {Health: {HP: 100}, Aircraft: {Categories: [air, helicopter]}, Targetable: {Categories: [ground, vehicle]}}")]);
            NavigationChecks.Check(c.Units.Single().Flight!.Categories.Names.SequenceEqual(["air", "helicopter"]), "YAML flight categories");
            NavigationChecks.Reject<ContentException>(() => UnitCatalog.Load([new("air", "u: {Health: {HP: 100}, Aircraft: {Speed: 0}}") ]));
        });
        test("Aviation: hover crosses blocked terrain without blocking the ground or changing identity", () =>
        {
            var blocked = Enumerable.Range(0, 24).Select(y => new GridCell(12, y));
            using var w = new SimulationWorld([Aircraft(), new("ground", 100)], 24576, 24576, navigationGrid: new(24, 24, blocked));
            var air = w.AddInitialUnit(0, new(4096, 8192, 1536), 1);
            var ground = w.AddInitialUnit(1, new(4096, 8192), 1);
            w.Step([new(1, 0, 1, CommandKind.Move, air, new(20480, 8192)), new(1, 0, 2, CommandKind.Move, ground, new(8192, 8192))]);
            Step(w, 150);
            NavigationChecks.Check(Pose(w, air).Current == new WorldPosition(20480, 8192, 1536), "Aircraft followed the ground path or failed to hover");
            NavigationChecks.Check(Pose(w, ground).Current.X == 8192 && w.Count == 2, "Aircraft blocked a ground actor");
        });
        test("Aviation: global Move accepts an air-only group and rejects an unknown member", () =>
        {
            using var world = new SimulationWorld([Aircraft()], 24576, 24576, navigationGrid: new(24, 24));
            var aircraft = world.AddInitialUnit(0, new(4096, 8192, 1536), 1);
            var destination = new WorldPosition(20480, 8192);
            var before = world.Report().StateHash;
            NavigationChecks.Check(!world.IssueGlobalRoute([aircraft, new EntityId(999)], destination) && world.Report().StateHash == before,
                "An unknown group member changed the world");
            NavigationChecks.Check(world.IssueGlobalRoute([aircraft], destination), "Air-only group was rejected");
            Step(world, 150);
            NavigationChecks.Check(Pose(world, aircraft).Current == (destination with { Elevation = 1536 }), "Aircraft did not reach the group destination");
        });
        test("Aviation: landing waits for an occupied body and can be cancelled without teleporting", () =>
        {
            using var w = new SimulationWorld([Aircraft(), new("ground", 100)], 24576, 24576, navigationGrid: new(24, 24));
            var air = w.AddInitialUnit(0, new(8192, 8192, 1536), 1);
            w.AddInitialUnit(1, new(8192, 8192), 1);
            w.Step([new(1, 0, 1, CommandKind.Land, air, new(8192, 8192))]); Step(w, 40);
            NavigationChecks.Check(Pose(w, air).Current.Elevation >= 512, "Landed inside another body");
            int height = Pose(w, air).Current.Elevation;
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.Move, air, new(16384, 8192))]);
            NavigationChecks.Check(Math.Abs(Pose(w, air).Current.Elevation - height) <= 96, "Cancel teleported aircraft vertically");
            Step(w, 100); NavigationChecks.Check(Pose(w, air).Current.X == 16384, "Cancelled landing remained active");
        });
        test("Aviation: a single-use drone attacks in flight and can wait after landing", () =>
        {
            var weapons = WeaponCatalog.Load([new("drone",
                "impact: {Weapon: {Range: 640, AcquireRange: 3072, Damage: 125, SplashRadius: 900, WindupTicks: 0, ConsumesSource: true, SpatialTrajectory: true}}")]);
            var impact = weapons.Weapons["impact"];
            var drone = Aircraft(new(cruiseAltitude: 512, speed: 215, verticalSpeed: 128), impact, "drone");
            var target = new UnitDefinition("target", 300);
            using var attack = new SimulationWorld([drone, target], 24576, 24576);
            var flyer = attack.AddInitialUnit(0, new(4096, 8192, 512), 1);
            var enemy = attack.AddInitialUnit(1, new(8192, 8192), 2);
            var ally = attack.AddInitialUnit(1, new(8192, 8892), 1);
            attack.Step([new(1, 0, 1, CommandKind.AttackTarget, flyer, TargetEntity: enemy)]);
            AdvanceToImpact(attack, flyer, enemy);
            NavigationChecks.Check(Pose(attack, ally).Health == 300, "The drone hit an ally");

            using var wait = new SimulationWorld([drone, target], 24576, 24576);
            var trap = wait.AddInitialUnit(0, new(4096, 8192, 512), 1);
            var approaching = wait.AddInitialUnit(1, new(11264, 8192), 2);
            var destination = new WorldPosition(8192, 8192);
            wait.Step([new(1, 0, 1, CommandKind.Land, trap, destination)]);
            Step(wait, 50);
            NavigationChecks.Check(Pose(wait, trap).Current == destination && Pose(wait, trap).Flight.Phase == FlightPhase.Landed,
                "The drone did not wait at the landing point");
            wait.Step([new(wait.Tick + 1, 0, 1, CommandKind.Move, approaching, destination)]);
            AdvanceToImpact(wait, trap, approaching);

            static void AdvanceToImpact(SimulationWorld world, EntityId droneId, EntityId targetId)
            {
                for (int tick = 0; tick < 160; tick++)
                {
                    if (!Poses(world).Any(p => p.Id == droneId))
                    {
                        var events = world.Events.ToArray();
                        NavigationChecks.Check(events.Count(e => e.Entity == droneId && e.Kind == WorldEventKind.ProjectileImpact) == 1 &&
                            Pose(world, targetId).Health == 175, "The drone did not apply exactly one impact");
                        Step(world, 5);
                        NavigationChecks.Check(Pose(world, targetId).Health == 175, "The consumed drone fired again");
                        return;
                    }
                    world.Step();
                }
                throw new InvalidOperationException("The drone never reached its target.");
            }
        });
        test("Aviation: landed VTOL takes off and lands with the same ID and HP", () =>
        {
            using var w = new SimulationWorld([Aircraft()], 24576, 24576, navigationGrid: new(24, 24));
            var air = w.AddInitialUnit(0, new(4096, 4096), 1);
            w.Step([new(1, 0, 1, CommandKind.Move, air, new(8192, 8192))]); Step(w, 90);
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.Land, air, new(8192, 8192))]); Step(w, 50);
            NavigationChecks.Check(Pose(w, air).Current == new WorldPosition(8192, 8192) && Pose(w, air).Health == 200 && w.Count == 1, "Landing changed actor or failed to touch down");
        });
        test("Aviation: ground-only fire rejects flying targets, AA hits with height", () =>
        {
            var aa = new WeaponDefinition(8192, 8192, 25, 2, 0, projectile: ProjectileKind.Missile, projectileSpeed: 512,
                targets: new(["air", "helicopter"]), spatialTrajectory: true);
            using var w = new SimulationWorld([new("rifle", 100, ["idle", "move", "fire"], weapon: new(8192, 8192, 50, 2, 0)),
                new("aa", 100, ["idle", "move", "fire"], weapon: aa), Aircraft()], 24576, 24576);
            var rifle = w.AddInitialUnit(0, new(4096, 8192), 1);
            var launcher = w.AddInitialUnit(1, new(4096, 12288), 1);
            var air = w.AddInitialUnit(2, new(8192, 8192, 1536), 2);
            w.Step([new(1, 0, 1, CommandKind.AttackTarget, rifle, TargetEntity: air), new(1, 0, 2, CommandKind.AttackTarget, launcher, TargetEntity: air)]);
            NavigationChecks.Check(w.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder && e.Entity == rifle), "Ground gun accepted air target");
            Step(w, 20); NavigationChecks.Check(!Poses(w).Any(p => p.Id == air) || Pose(w, air).Health < 200, "AA never hit elevated target");
        });
        test("Aviation: a descending missile does not hit a ground actor under the aircraft", () =>
        {
            var missile = new WeaponDefinition(8192, 8192, 60, 1000, 0, projectile: ProjectileKind.Missile, projectileSpeed: 512,
                targets: new(["ground", "air"]), spatialTrajectory: true);
            using var w = new SimulationWorld([Aircraft(weapon: missile), Aircraft(id: "target-air"), new("ground", 100)], 24576, 24576);
            var source = w.AddInitialUnit(0, new(4096, 8192, 1536), 1);
            var target = w.AddInitialUnit(1, new(8192, 8192, 1536), 2);
            var ground = w.AddInitialUnit(2, new(6144, 8192), 2);
            w.Step([new(1, 0, 1, CommandKind.AttackTarget, source, TargetEntity: target)]); Step(w, 30);
            NavigationChecks.Check(Pose(w, ground).Health == 100 && Pose(w, target).Health < 200, "Missile collided with a projected ground body");
        });
        test("Aviation: forward flight keeps moving after Stop and completes waypoints", () =>
        {
            using var w = new SimulationWorld([Aircraft(new(FlightMode.ForwardFlight))], 65536, 65536);
            var air = w.AddInitialUnit(0, new(32768, 32768, 1536), 1);
            w.Step([new(1, 0, 1, CommandKind.Move, air, new(32768, 24576))]); Step(w, 80);
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.Stop, air)]);
            var p = Pose(w, air).Current; w.Step();
            NavigationChecks.Check(Pose(w, air).Current != p && Pose(w, air).Flight.Phase == FlightPhase.Loitering, "Stop froze the plane");
        });
        test("Aviation: service reserves separate slots and resumes an attack after rearming", () =>
        {
            var gun = new WeaponDefinition(4096, 8192, 1, 1, 0, targets: new(["ground"]), spatialTrajectory: true);
            using var w = new SimulationWorld([Base(2), Aircraft(new(), gun, ammo: 2), new("target", 10000)], 49152, 49152);
            var b = w.AddInitialUnit(0, new(16384, 16384), 1);
            var a = w.AddInitialUnit(1, new(24576, 16384, 1536), 1);
            var c = w.AddInitialUnit(1, new(24576, 24576, 1536), 1);
            w.Step([new(1, 0, 1, CommandKind.ReturnToBase, a), new(1, 0, 2, CommandKind.ReturnToBase, c)]);
            bool separate = false;
            for (int i = 0; i < 245; i++)
            {
                w.Step(); var first = Pose(w, a).Flight; var second = Pose(w, c).Flight;
                separate |= first.Airbase == b && second.Airbase == b && first.Slot != second.Slot;
            }
            NavigationChecks.Check(separate && Pose(w, a).Flight.Airbase == default && Pose(w, c).Flight.Airbase == default,
                "Aircraft did not reserve distinct service slots or failed to release them.");
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.Spawn, Position: new(28672, 16384), UnitType: 2, Owner: 2)]);
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.AttackTarget, a, TargetEntity: new(4))]);
            int shots = 0; bool serviced = false;
            for (int i = 0; i < 500; i++)
            {
                w.Step(); shots += w.Events.ToArray().Count(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == a);
                serviced |= Pose(w, a).Flight.Phase == FlightPhase.Servicing;
            }
            NavigationChecks.Check(shots > 2 && serviced, $"Reload did not resume attack: shots={shots}, service={serviced}");
        });
        test("Aviation: losing a service base releases its aircraft without deleting it", () =>
        {
            using var w = new SimulationWorld([Base(), Aircraft()], 32768, 32768);
            var b = w.AddInitialUnit(0, new(16384, 16384), 1); var a = w.AddInitialUnit(1, new(24576, 16384, 1536), 1);
            w.Step([new(1, 0, 1, CommandKind.ReturnToBase, a)]); Step(w, 10);
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.Destroy, b)]); Step(w, 15);
            NavigationChecks.Check(Pose(w, a).Flight.Airbase == default && w.Count == 1, "Stale assignment survived base destruction");
        });
        test("Aviation: workers and frame consumers do not change flight or service results", () =>
        {
            string Run(int workers)
            {
                using var w = new SimulationWorld([Aircraft(), new("ground", 100)], 32768, 32768, navigationGrid: new(32, 32), navigationWorkers: workers);
                var a = w.AddInitialUnit(0, new(8192, 8192, 1536), 1); var b = w.AddInitialUnit(1, new(8192, 8192), 1);
                var frames = new FrameExchange(); frames.TryPublish(w); using var old = frames.AcquireLatest()!;
                w.Step([new(1, 0, 1, CommandKind.MoveSelected, Recipients: new([a, b]), Position: new(24576, 24576))]); Step(w, 160);
                NavigationChecks.Check(old.Poses[0].Current == new WorldPosition(8192, 8192, 1536), "Held frame mutated");
                return w.Report().StateHash;
            }
            NavigationChecks.Check(Run(1) == Run(4), "Flight diverged across workers");
        });
        test("Aviation: four parking spaces cap production and serialize runway departures", () =>
        {
            var template = Base(4, true);
            var producer = new UnitDefinition("base", 1000, movable: false, footprint: template.Footprint, airbase: template.Airbase,
                taskQueues: [new("aircraft")], products: [new("make", "fighter", "aircraft")]);
            var plane = new UnitDefinition("fighter", 200, flight: new(FlightMode.ForwardFlight, needsRunway: true), build: new(1));
            using var w = new SimulationWorld([producer, plane], 65536, 65536, navigationGrid: new(64, 64));
            var b = w.AddInitialUnit(0, new(24576, 24576), 1);
            w.Step([new(1, 0, 1, CommandKind.EnqueueTask, b, Action: "make", Amount: 5)]); Step(w, 8);
            NavigationChecks.Check(w.Count == 5 && w.TaskCount == 1, "Fifth plane bypassed parking capacity or ready task was lost");
            NavigationChecks.Check(Poses(w).Where(p => p.Id != b).Select(p => p.Flight.Slot).Distinct().Count() == 4, "Production overlapped parking slots");
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.MoveSelected, Recipients: new([new(2), new(3)]), Position: new(49152, 16384))]);
            for (int i = 0; i < 180; i++)
            {
                w.Step();
                NavigationChecks.Check(Poses(w).Count(p => p.Flight.Phase is FlightPhase.Taxiing or FlightPhase.RunwayTakeoff) <= 1, "Two aircraft used the runway at once");
            }
            NavigationChecks.Check(Pose(w, new(2)).Current.Elevation > 512 && Pose(w, new(3)).Current.Elevation > 512 && w.Count == 5, $"Runway failed: {Pose(w, new(2)).Current} {Pose(w, new(2)).Flight}; {Pose(w, new(3)).Current} {Pose(w, new(3)).Flight}; count={w.Count}");
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.Destroy, new(2))]);
            NavigationChecks.Check(w.Count == 5 && w.TaskCount == 0, "A released parking slot did not unblock production");
        });
        test("Aviation: returning runway aircraft reaches its parking slot", () =>
        {
            using var w = new SimulationWorld([Base(4, true), Aircraft(new(FlightMode.ForwardFlight, needsRunway: true))], 65536, 65536);
            var b = w.AddInitialUnit(0, new(24576, 24576), 1);
            var a = w.AddInitialUnit(1, new(49152, 32768, 1536), 1);
            w.Step([new(1, 0, 1, CommandKind.ReturnToBase, a)]); Step(w, 900);
            NavigationChecks.Check(Pose(w, a).Flight.Phase == FlightPhase.Landed && Pose(w, a).Flight.Airbase == b && Pose(w, a).Current.Elevation == 0,
                $"Runway return remained in {Pose(w, a).Flight.Phase} at {Pose(w, a).Current}");
        });
        test("Aviation: automatic runway rearm returns a plane to its patrol waypoint", () =>
        {
            var gun = new WeaponDefinition(8192, 8192, 10, 20, windupTicks: 0);
            var flight = new FlightDefinition(FlightMode.ForwardFlight, speed: 320, minimumSpeed: 176, turnRate: 16,
                cruiseAltitude: 1536, needsRunway: true);
            using var w = new SimulationWorld([Base(1, true), Aircraft(flight, gun, ammo: 1), new("target", 100)], 65536, 65536);
            var airfield = w.AddInitialUnit(0, new(24576, 40000), 1);
            var plane = w.AddInitialUnit(1, new(24576, 29500, 1536), 1);
            var target = w.AddInitialUnit(2, new(24576, 24000), 2);
            var patrol = new WorldPosition(24576, 17500);
            w.Step([new(1, 0, 1, CommandKind.Move, plane, patrol)]);
            bool exhausted = false, docked = false, returned = false;
            for (int i = 0; i < 700 && !returned; i++)
            {
                var previous = Pose(w, plane);
                var commands = !exhausted && previous.Ammo[0].Remaining == 0
                    ? new[] { new WorldCommand(w.Tick + 1, 0, 1, CommandKind.Remove, target) } : [];
                exhausted |= commands.Length != 0;
                w.Step(commands);
                var pose = Pose(w, plane);
                docked |= exhausted && pose.Flight.Airbase == airfield && !pose.Flight.Airborne;
                returned = docked && pose.Ammo[0].Remaining == 1 && pose.Flight.Airborne && pose.Flight.Airbase == airfield &&
                    MovementMath.DistanceSquared(patrol, pose.Current) < 1400L * 1400;
            }
            NavigationChecks.Check(returned, $"The plane did not resume patrol with its reserved space. Exhausted {exhausted}, docked {docked}, {Pose(w, plane).Flight} at {Pose(w, plane).Current}");
        });
        test("Aviation: high aircraft align with a runway whose approach meets the map edge", () =>
        {
            var field = new UnitDefinition("edge-field", 1000, movable: false, footprint: Base().Footprint,
                airbase: new([new(-2048, 0)], runwayStart: new(0, -3072), runwayEnd: new(0, 2048), keepsParking: true));
            var flight = new FlightDefinition(FlightMode.ForwardFlight, speed: 320, minimumSpeed: 192, turnRate: 20,
                cruiseAltitude: 5120, verticalSpeed: 160, needsRunway: true);
            using var world = new SimulationWorld([field, Aircraft(flight)], 32768, 24576);
            world.AddInitialUnit(0, new(4096, 4096), 1);
            var parking = new WorldPosition(2048, 4096);
            var aircraft = world.AddInitialUnit(1, parking, 1);
            world.Step([new(1, 0, 1, CommandKind.Move, aircraft, new(20000, 17000))]);

            bool tookOff = false;
            for (int i = 0; i < 150 && Pose(world, aircraft).Current.Elevation < flight.CruiseAltitude; i++)
            {
                var before = Pose(world, aircraft);
                world.Step();
                var after = Pose(world, aircraft);
                if (before.Flight.Phase != FlightPhase.RunwayTakeoff) continue;
                tookOff = true;
                NavigationChecks.Check(after.Current.X == before.Current.X && after.Current.Y > before.Current.Y && after.Presentation.BodyFacing.Y > 0,
                    "Takeoff moved off-axis, hovered or showed the wrong facing");
            }
            NavigationChecks.Check(tookOff && Pose(world, aircraft).Current.Elevation == flight.CruiseAltitude, "The plane did not climb to cruise altitude");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.ReturnToBase, aircraft)]);

            bool descended = false;
            for (int i = 0; i < 400 && Pose(world, aircraft).Flight.Phase != FlightPhase.Landed; i++)
            {
                var before = Pose(world, aircraft);
                world.Step();
                var after = Pose(world, aircraft);
                if (before.Flight.Phase != FlightPhase.RunwayLanding) continue;
                descended = true;
                NavigationChecks.Check(after.Current.X == 4096 && after.Current.Y > before.Current.Y && after.Presentation.BodyFacing.Y > 0,
                    "The final approach moved off-axis, hovered or showed the wrong facing");
                NavigationChecks.Check(before.Current.Elevation - after.Current.Elevation <= flight.VerticalSpeed, "Descent exceeded the vertical speed limit");
            }
            NavigationChecks.Check(descended && Pose(world, aircraft).Current == parking && Pose(world, aircraft).Flight.Phase == FlightPhase.Landed,
                $"The plane did not land at the edge runway: {Pose(world, aircraft).Flight} at {Pose(world, aircraft).Current}");
        });
        test("Aviation: 1000 aircraft have bounded avoidance and no steady tick allocations", () =>
        {
            using var w = new SimulationWorld([Aircraft()], 131072, 131072, initialCapacity: 1000);
            for (int i = 0; i < 1000; i++) w.AddInitialUnit(0, new(4096 + i % 40 * 2048, 4096 + i / 40 * 2048, 1536), 1);
            w.Step([new(1, 0, 1, CommandKind.MoveAll, Position: new(114688, 65536))]);
            Step(w, 64);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Step(w, 32);
            long allocation = GC.GetAllocatedBytesForCurrentThread() - before;
            NavigationChecks.Check(allocation == 0 && w.Count == 1000, $"Steady flight allocated {allocation} bytes");
        });
        test("Aviation: a transport lands before unloading and keeps passengers until touchdown", () =>
        {
            var carrier = new UnitDefinition("carrier", 200, flight: new(), transport: new(["infantry"], 4, unloadDistance: 768));
            using var w = new SimulationWorld([carrier, new("passenger", 100, passenger: new("infantry"))], 32768, 32768, navigationGrid: new(32, 32));
            var a = w.AddInitialUnit(0, new(8192, 8192), 1); var passenger = w.AddInitialUnit(1, new(8960, 8192), 1);
            w.Step([new(1, 0, 1, CommandKind.Enter, passenger, TargetEntity: a)]);
            NavigationChecks.Check(Pose(w, passenger).Carrier == a, "Initial boarding failed");
            w.Step([new(2, 0, 1, CommandKind.Move, a, new(16384, 8192))]); Step(w, 80);
            w.Step([new(w.Tick + 1, 0, 1, CommandKind.UnloadAt, a, new(16384, 8192))]);
            NavigationChecks.Check(Pose(w, passenger).Carrier == a, "Passenger appeared in mid-air");
            Step(w, 60);
            NavigationChecks.Check(Pose(w, passenger).Carrier == default && Pose(w, passenger).Current.Elevation == 0 && Pose(w, a).Current.Elevation == 0,
                "Air transport did not land before unloading");
        });
        test("Aviation: rejected ground spawn preserves IDs while airborne spawn may overlap ground", () =>
        {
            using var w = new SimulationWorld([Aircraft(), new("ground", 100)], 16384, 16384, navigationGrid: new(16, 16));
            w.AddInitialUnit(1, new(8192, 8192), 1);
            NavigationChecks.Reject<ArgumentException>(() => w.AddInitialUnit(0, new(8192, 8192), 1));
            var a = w.AddInitialUnit(0, new(8192, 8192, 1536), 1);
            NavigationChecks.Check(a.Value == 2 && w.Count == 2, "Rejected placement consumed an ID or air overlap was refused");
        });
        test("Aviation: unused aircraft definitions do not change ground navigation geometry", () =>
        {
            var ground = new UnitDefinition("ground", 100);
            var plane = new UnitDefinition("plane", 100, body: BodyShape.Circle(320), flight: new());
            var grid = new NavigationGrid(24, 24, Enumerable.Range(0, 20).Select(y => new GridCell(12, y)));
            using var first = new SimulationWorld([ground], 24576, 24576, navigationGrid: grid);
            using var second = new SimulationWorld([ground, plane], 24576, 24576, navigationGrid: grid);
            var a = first.AddInitialUnit(0, new(4096, 8192), 1); var b = second.AddInitialUnit(0, new(4096, 8192), 1);
            var command = new WorldCommand(1, 0, 1, CommandKind.Move, a, new(20480, 8192));
            first.Step([command]); second.Step([command]);
            for (int i = 0; i < 180; i++)
            {
                first.Step(); second.Step();
                NavigationChecks.Check(Pose(first, a).Current == Pose(second, b).Current, "An air body changed the ground clearance graph");
            }
        });
        test("Aviation relief: lookahead defaults to sixteen maximum-speed ticks and accepts a YAML override", () =>
        {
            var catalog = UnitCatalog.Load([new("relief flight", "u: {Health: {HP: 100}, Aircraft: {Speed: 240, TerrainLookaheadRadius: 5000}}")]);
            NavigationChecks.Check(new FlightDefinition(speed: 240).TerrainLookaheadRadius == 3840 &&
                catalog.Units.Single().Flight!.TerrainLookaheadRadius == 5000, "The default or authored radius was lost.");
            NavigationChecks.Reject<ArgumentException>(() => new FlightDefinition(terrainLookaheadRadius: -1));
        });
        test("Aviation relief: Hover and ForwardFlight climb before a cliff, clear a higher ridge and descend beyond the ramp", () =>
        {
            const int width = 32, height = 24, size = 1024;
            var surface = new SurfaceSample[width * height];
            var rises = new SurfaceRise[surface.Length];
            var cliffs = new List<GridCell>();
            for (int y = 0; y < height; y++)
            {
                cliffs.Add(new(11, y));
                surface[y * width + 11] = new(1024);
                surface[y * width + 12] = new(1024);
                surface[y * width + 13] = new(1536);
                for (int x = 14; x < 18; x++)
                {
                    int cell = y * width + x;
                    surface[cell] = new((18 - x) * 384 - 192);
                    rises[cell] = new(-384, 0);
                }
            }
            var grid = new NavigationGrid(width, height, surface: surface, rises: rises, cliffs: cliffs);
            foreach (var mode in new[] { FlightMode.Hover, FlightMode.ForwardFlight })
            {
                var flight = new FlightDefinition(mode, speed: 192, turnRate: 32, verticalSpeed: 128);
                using var world = new SimulationWorld([Aircraft(flight)], width * size, height * size, navigationGrid: grid);
                using var replay = new SimulationWorld([Aircraft(flight)], width * size, height * size, navigationGrid: grid, navigationWorkers: 4);
                var first = new WorldPosition(4 * size, 12 * size, flight.CruiseAltitude);
                var start = world.AddInitialUnit(0, first, 1);
                replay.AddInitialUnit(0, first, 1);
                WorldCommand[] move = [new(1, 0, 1, CommandKind.Move, start, new(26 * size, 12 * size))];
                world.Step(move);
                replay.Step(move);
                bool earlyClimb = false, clearedHigh = false, descended = false;
                for (int tick = 0; tick < 260; tick++)
                {
                    var pose = Pose(world, start);
                    var position = pose.Current;
                    earlyClimb |= position.X < 11 * size && position.Elevation > first.Elevation;
                    clearedHigh |= position.X is >= 13 * size and < 14 * size && position.Elevation >= 1536 + flight.CruiseAltitude;
                    descended |= position.X > 23 * size && position.Elevation == first.Elevation;
                    NavigationChecks.Check(Math.Abs(position.Elevation - pose.Previous.Elevation) <= flight.VerticalSpeed &&
                        position.Elevation >= grid.SurfaceElevationAt(position) + flight.HalfHeight, "Altitude jumped or intersected the relief.");
                    if (descended) break;
                    world.Step();
                    replay.Step();
                }
                NavigationChecks.Check(earlyClimb && clearedHigh && descended && world.Report() == replay.Report(),
                    $"{mode} did not complete the relief profile or replay diverged.");
            }
        });
        test("Aviation relief: a short lookahead yields before rock and hover lands on the plateau", () =>
        {
            const int side = 16, size = 1024, cliff = 4096;
            var grid = new NavigationGrid(side, side, surface: Enumerable.Range(0, side * side)
                .Select(i => new SurfaceSample(i % side >= 8 ? cliff : 0)),
                cliffs: Enumerable.Range(0, side).Select(y => new GridCell(8, y)));
            var flight = new FlightDefinition(speed: 256, cruiseAltitude: 768, verticalSpeed: 64, terrainLookaheadRadius: 0);
            using var world = new SimulationWorld([Aircraft(flight)], side * size, side * size, navigationGrid: grid);
            NavigationChecks.Reject<ArgumentException>(() => world.AddInitialUnit(0, new(8 * size - 64, 6 * size, 1024), 1));
            NavigationChecks.Reject<ArgumentException>(() => world.AddInitialUnit(0, new(8 * size + size / 2, 6 * size, cliff), 1));
            var air = world.AddInitialUnit(0, new(6 * size, 6 * size, flight.CruiseAltitude), 1);
            var goal = new WorldPosition(10 * size, 6 * size, cliff);
            world.Step([new(1, 0, 1, CommandKind.Land, air, goal)]);
            bool yielded = false;
            for (int tick = 0; tick < 230; tick++)
            {
                var pose = Pose(world, air);
                if (pose.Flight.Phase == FlightPhase.Landed) break;
                yielded |= pose.Current.X < 8 * size && pose.Current.X == pose.Previous.X &&
                    pose.Current.Elevation > pose.Previous.Elevation;
                NavigationChecks.Check(pose.Current.Elevation >= grid.SurfaceElevationAt(pose.Current) &&
                    Math.Abs(pose.Current.Elevation - pose.Previous.Elevation) <= flight.VerticalSpeed, "Fallback took an unsafe step.");
                world.Step();
            }
            NavigationChecks.Check(air.Value == 1 && yielded && Pose(world, air).Current == goal &&
                Pose(world, air).Flight.Phase == FlightPhase.Landed, "Short-radius flight failed to yield, cross or land.");
        });
        test("Aviation relief: a runway approach reaches parking on a plateau", () =>
        {
            const int size = 1024, side = 64, elevation = 1024;
            var grid = new NavigationGrid(side, side, surface: Enumerable.Range(0, side * side)
                .Select(i => new SurfaceSample(i % side is >= 8 and < 40 && i / side is >= 8 and < 40 ? elevation : 0)));
            var plane = Aircraft(new(FlightMode.ForwardFlight, needsRunway: true));
            using var world = new SimulationWorld([Base(4, true), plane], side * size, side * size, navigationGrid: grid);
            var airbase = world.AddInitialUnit(0, new(24 * size, 24 * size, elevation), 1);
            var air = world.AddInitialUnit(1, new(48 * size, 32 * size, plane.Flight!.CruiseAltitude), 1);
            world.Step([new(1, 0, 1, CommandKind.ReturnToBase, air)]);
            Step(world, 400);
            var arrive = Pose(world, air);
            NavigationChecks.Check(arrive.Flight.Phase == FlightPhase.Landed && arrive.Flight.Airbase == airbase &&
                arrive.Current.Elevation == elevation, $"The plane did not complete its raised runway approach: {arrive.Current}.");
        });
    }
}
