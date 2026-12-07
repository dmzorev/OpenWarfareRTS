using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class NavalChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Naval: lake patrols hold a stable course at the edge of guard range", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            using var world = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath)).CreateWorld();
            var lead = Poses(world).First(p => p.Presentation.Owner == 2 &&
                catalog.Units[p.UnitType].Id == "faceted-corvette");
            world.Step([new(1, 2, 1, CommandKind.Patrol, lead.Id, new(49 * 1024 + 512, 46 * 1024 + 512))]);
            var latestSteps = new Dictionary<EntityId, (long Tick, WorldPosition Start)>();
            int reversals = 0, turns = 0;
            for (int tick = 0; tick < 160; tick++)
            {
                world.Step();
                foreach (var pose in Poses(world))
                {
                    var unit = catalog.Units[pose.UnitType];
                    int rate = unit.Definition.Spatial!.TurnRate;
                    if (rate == 0) continue;
                    var a = pose.Presentation.PreviousBodyFacing;
                    var b = pose.Presentation.BodyFacing;
                    int turn = Math.Abs(((AirMovement.Heading(b.X, b.Y) - AirMovement.Heading(a.X, a.Y) + 512) & 1023) - 512);
                    NavigationChecks.Check(turn <= rate, "A hull exceeded its configured turn rate.");
                    if (turn != 0) turns++;
                    if (pose.Previous == pose.Current)
                    {
                        NavigationChecks.Check(turn == 0, "A stationary ship turned without making progress.");
                        continue;
                    }
                    if (unit.Id == "faceted-corvette" && latestSteps.TryGetValue(pose.Id, out var step) &&
                        step.Tick + 1 == world.Tick && step.Start == pose.Current) reversals++;
                    latestSteps[pose.Id] = (world.Tick, pose.Previous);
                }
            }
            NavigationChecks.Check(turns > 0 && reversals < 4,
                $"Expected active patrols without the pursuit/return cycle, got {reversals} immediate reversals.");
        });

        test("Naval: lake fleet, water-only movement, amphibious landing and shipyard launch", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            manifest.LoadModels().ValidateUnits(catalog);
            var fleet = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath));
            using var world = fleet.CreateWorld();
            var initial = Poses(world).Where(p => p.Presentation.Owner == 1)
                .ToDictionary(p => catalog.Units[p.UnitType].Id, StringComparer.Ordinal);
            NavigationChecks.Check(initial.Count == 16, "The lake fixture is missing a ship or the shipyard.");
            NavigationChecks.Check(Poses(world).Count(p => p.Presentation.Owner == 2) == 6, "The lake fixture is missing hostile patrols.");
            var ship = initial["escort-corvette"];
            var ferry = initial["bow-ramp-ferry"];
            var shuttle = initial["stern-ramp-shuttle"];
            var yard = initial["naval-shipyard"];
            var yardType = catalog.Units[yard.UnitType];
            NavigationChecks.Check(yardType.Footprint is { Width: 4, Height: 4 } &&
                yardType.Products.Select(p => p.Unit).ToHashSet().SetEquals([
                    "stern-ramp-shuttle", "naval-kamikaze", "escort-corvette", "escort-frigate",
                    "faceted-frigate", "bastion-destroyer", "low-profile-submarine"
                ]), "The scaled yard has the wrong footprint or build list.");
            var grid = fleet.Map.Grid;
            byte water = catalog.Locomotion!.TerrainIndex("water");

            WorldPosition Cell(int x, int y) => grid.Center(grid.Index(new(x, y)));
            var dry = Cell(34, 30);
            var shuttleGoal = Cell(34, 32);
            var lake = Cell(52, 36);
            NavigationChecks.Check(yardType.Footprint!.AllowsConstruction(grid, yard.Current, yardType.Locomotor) &&
                !yardType.Footprint.AllowsConstruction(grid, new(24 * 1024, 17 * 1024), yardType.Locomotor),
                "A shipyard must be buildable on water and rejected on land.");
            var shipType = catalog.Units[ship.UnitType];
            NavigationChecks.Check(shipType.Locomotor.RuleAt(grid, lake).CanStop &&
                !shipType.Locomotor.RuleAt(grid, dry).Traverse,
                "The naval profile must stop on water and reject land.");

            world.Step([
                new(1, 1, 1, CommandKind.Move, ship.Id, Position: lake),
                new(1, 1, 2, CommandKind.Move, ferry.Id, Position: dry),
                new(1, 1, 3, CommandKind.EnqueueTask, yard.Id, Action: "escort"),
                new(1, 1, 4, CommandKind.Move, shuttle.Id, Position: shuttleGoal),
            ]);
            NavigationChecks.Check((Poses(world).Single(p => p.Id == yard.Id).Presentation.States & yardType.StateMask("working")) != 0,
                "The shipyard did not enter its working pose while producing a ship.");
            for (int i = 0; i < 145; i++) world.Step();
            NavigationChecks.Check(Poses(world).Single(p => p.Id == ship.Id).Current == lake, "The corvette did not reach its water goal.");
            NavigationChecks.Check(Poses(world).Single(p => p.Id == ferry.Id).Current == dry, "The ferry did not move from the lake onto the bank.");

            world.Step([new(world.Tick + 1, 1, 5, CommandKind.Move, ship.Id, Position: dry)]);
            for (int i = 0; i < 220; i++)
            {
                world.Step();
                NavigationChecks.Check(grid.TerrainAt(Poses(world).Single(p => p.Id == ship.Id).Current) == water,
                    "The corvette entered land when given a land target.");
            }
            var launched = Poses(world).Where(p => p.UnitType == ship.UnitType && p.Id != ship.Id).ToArray();
            NavigationChecks.Check(Poses(world).Single(p => p.Id == shuttle.Id).Current == shuttleGoal,
                "The stern-ramp shuttle did not move from the lake onto the bank.");
            NavigationChecks.Check(launched.Length == 1 && grid.TerrainAt(launched[0].Current) == water,
                "The shipyard did not launch its queued corvette onto water.");
        });

        test("Naval: Bastion equipment groups persist and can coexist", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var bastion = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            SimulationWorld Create()
            {
                var world = new SimulationWorld([bastion], 20480, 20480,
                    navigationGrid: new(20, 20, terrain: Enumerable.Repeat(water, 400)),
                    players: [new(1, "Blue", 10000)]);
                world.AddInitialUnit(0, Cell(10, 10), 1);
                return world;
            }

            using var world = Create();
            EntityId ship = new(1);
            int main = bastion.Weapons.ToList().FindIndex(mount => mount.Id == "main");
            int laser = bastion.Weapons.ToList().FindIndex(mount => mount.Id == "laser");
            NavigationChecks.Check(bastion.MountEnabled(main, At(world, ship).Upgrade) &&
                !bastion.MountEnabled(laser, At(world, ship).Upgrade), "Artillery must be the stock turret.");
            int sequence = 0;
            void Install(string name)
            {
                world.Step([new(world.Tick + 1, 1, ++sequence, CommandKind.StartUpgrade, ship, TargetEntity: ship, Action: name)]);
                for (int i = 0; i < 160; i++) world.Step();
            }
            Install("bastion-laser");
            Install("bastion-cic");
            Install("bastion-sonar");
            Install("bastion-missiles");
            var pose = At(world, ship);
            NavigationChecks.Check(bastion.HasEquipment("bastion-laser", pose.Upgrade) &&
                bastion.HasEquipment("bastion-cic", pose.Upgrade) && bastion.HasEquipment("bastion-sonar", pose.Upgrade) &&
                !bastion.HasEquipment("bastion-missiles", pose.Upgrade) &&
                !bastion.MountEnabled(main, pose.Upgrade) && bastion.MountEnabled(laser, pose.Upgrade),
                "Equipment choices did not coexist or an alternative displaced an occupied group.");
            using var recovered = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            recovered.Step(); world.Step();
            NavigationChecks.Check(recovered.Report() == world.Report() && At(recovered,ship).Upgrade == pose.Upgrade,
                "The installed equipment did not survive restoring a snapshot.");
        });

        test("Naval: CIC increases the firing rate of the fitted turret", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var bastion = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            var target = new UnitDefinition("cooldown-target", 10000, locomotor: bastion.Locomotor, movable: false);
            byte water = catalog.Locomotion!.TerrainIndex("water");
            long ShotInterval(bool cic)
            {
                using var world = new SimulationWorld([bastion, target], 20480, 20480,
                    navigationGrid: new(20, 20, terrain: Enumerable.Repeat(water, 400)),
                    players: [new(1, "Blue", 10000), new(2, "Red")]);
                var ship = world.AddInitialUnit(0, Cell(10,10), 1);
                world.Step([new(1, 1, 1, CommandKind.StartUpgrade, ship, TargetEntity: ship, Action: "bastion-laser")]);
                for (int i = 0; i < 145; i++) world.Step();
                if (cic)
                {
                    world.Step([new(world.Tick + 1, 1, 2, CommandKind.StartUpgrade, ship,
                        TargetEntity: ship, Action: "bastion-cic")]);
                    for (int i = 0; i < 130; i++) world.Step();
                }
                world.Step([new(world.Tick+1, 0, 1, CommandKind.Spawn, Position: Cell(10, 6), UnitType: 1, Owner: 2)]);
                world.Step([new(world.Tick+1, 1, 3, CommandKind.AttackTarget, ship, TargetEntity: new(2))]);
                long first = -1;
                for (int i = 0; i < 140; i++)
                {
                    world.Step();
                    foreach (var e in world.Events)
                    {
                        if (e.Kind != WorldEventKind.WeaponFired || e.Entity != ship) continue;
                        if (first >= 0) return e.Tick - first;
                        first = e.Tick;
                    }
                }
                throw new InvalidOperationException("The fitted laser did not fire twice.");
            }
            long stock = ShotInterval(false), upgraded = ShotInterval(true);
            NavigationChecks.Check(stock == 24 && upgraded == 16,
                $"Expected 24/16 ticks between shots with and without CIC, got {stock}/{upgraded}.");
        });

        test("Naval: a moving Bastion flight deck services tiltrotors after fitting", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var bastion = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            var rotor = catalog.Units.Single(unit => unit.Id == "missile-tiltrotor");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var target = new UnitDefinition("service-target", 10000, locomotor: bastion.Locomotor, movable: false);
            using var world = new SimulationWorld([bastion, rotor, target], 24576, 24576,
                navigationGrid: new(24, 24, terrain: Enumerable.Repeat(water, 576)),
                players: [new(1, "Blue", 10000), new(2, "Red")]);
            var ship = world.AddInitialUnit(0, Cell(9,9), 1);
            var aircraft = world.AddInitialUnit(1, Cell(9, 14) with { Elevation = 3584 }, 1);
            var enemy = world.AddInitialUnit(2, Cell(9, 11), 2);
            world.Step([new(1, 1, 1, CommandKind.ReturnToBase, aircraft, TargetEntity: ship)]);
            NavigationChecks.Check(At(world, aircraft).Flight.Airbase == default, "The bare hull accepted an aircraft.");
            world.Step([
                new(2, 1, 2, CommandKind.StartUpgrade, ship, TargetEntity: ship, Action: "bastion-helipad"),
                new(2, 1, 3, CommandKind.AttackTarget, aircraft, TargetEntity: enemy)
            ]);
            for (int i = 0; i < 118; i++) world.Step();
            int remaining = At(world,aircraft).Flight.Ammo;
            NavigationChecks.Check(remaining < rotor.Flight!.Ammo, "The tiltrotor did not expend ammunition before returning.");
            world.Step([
                new(world.Tick + 1, 1, 4, CommandKind.Move, ship, Cell(12,9)),
                new(world.Tick + 1, 1, 5, CommandKind.ReturnToBase, aircraft, TargetEntity: ship)
            ]);
            bool contacted = false, reloaded = false;
            for (int i = 0; i < 180; i++)
            {
                world.Step();
                var pose = At(world,aircraft);
                contacted |= pose.Flight.Airbase == ship && pose.Current.Elevation == 280;
                reloaded |= contacted && pose.Flight.Ammo > remaining;
            }
            NavigationChecks.Check(contacted && reloaded, $"The upgraded carrier did not service the tiltrotor: {At(world, aircraft).Flight}, {At(world, aircraft).Current}.");
        });

        test("Naval: ships cross all suspension spans below independent road decks", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var fleet = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath), withOpposition: false);
            int Type(string name) => catalog.Units.ToList().FindIndex(unit => unit.Id == name);
            var spans = fleet.Bridges.Select((bridge, index) =>
            {
                var (id, deck) = bridge;
                var center = new WorldPosition(deck.X * 1024 + deck.Columns * 512, deck.Y * 1024 + deck.Rows * 512);
                var across = deck.AlongY ? new WorldPosition(6144, 0) : new(0, 6144);
                return (id, center, across, type: Type(index == 0 ? "faceted-destroyer" : "escort-corvette"));
            }).ToArray();
            NavigationChecks.Check(spans.Length == 4 && fleet.Bridges.All(bridge => fleet.Map.HasWaterUnderpass(bridge.Deck)),
                "The four lake bridges need open floors.");

            SimulationWorld Create(out EntityId[] ships, out EntityId tank)
            {
                var result = fleet.CreateWorld();
                ships = spans.Select(span => result.AddInitialUnit(span.type,
                    span.center with { X = span.center.X - span.across.X, Y = span.center.Y - span.across.Y }, 1)).ToArray();
                tank = result.AddInitialUnit(Type("tank"), spans[0].center with { Elevation = 4096 }, 1);
                return result;
            }
            static EntityPose At(SimulationWorld world, EntityId id) => Poses(world).Single(pose => pose.Id == id);
            using var world = Create(out var ships, out var tank);
            world.Step(ships.Select((ship, i) => new WorldCommand(1, 1, i + 1, CommandKind.Move, ship, spans[i].center)).ToArray());
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(out _, out _));
            for (int tick = 0; tick < 100; tick++)
            {
                world.Step(); restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report(), "Restoring the simultaneous lower routes changed the simulation.");
            }
            for (int i = 0; i < spans.Length; i++)
                NavigationChecks.Check(At(world, ships[i]).Current == spans[i].center && At(world, ships[i]).UnderBridge &&
                    world.BridgeSupportOf(ships[i]) == default, "A ship could not stop beneath its span on the water surface.");
            NavigationChecks.Check(At(world, tank).Current == (spans[0].center with { Elevation = 4096 }) &&
                world.BridgeSupportOf(tank) == spans[0].id, "The destroyer interfered with the deck occupant.");

            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, Entity: spans[0].id)]);
            NavigationChecks.Check(!Poses(world).Any(pose => pose.Id == tank) && !At(world, ships[0]).UnderBridge &&
                At(world, ships[0]).Current == spans[0].center && At(world, ships[0]).Health > 0 &&
                ships.Skip(1).All(ship => At(world, ship).UnderBridge), "A bridge collapse affected the wrong route.");
            var goals = spans.Select((span, i) =>
            {
                // The second ship stops just past the edge with part of its hull still below the deck.
                int distance = i == 1 ? 2560 : 6144;
                return span.center with
                {
                    X = span.center.X + Math.Sign(span.across.X) * distance,
                    Y = span.center.Y + Math.Sign(span.across.Y) * distance
                };
            }).ToArray();
            world.Step(ships.Select((ship, i) => new WorldCommand(world.Tick + 1, 1, i + 5, CommandKind.Move, ship, goals[i])).ToArray());
            for (int tick = 0; tick < 100; tick++) world.Step();
            for (int i = 0; i < spans.Length; i++)
            {
                var pose = At(world, ships[i]);
                NavigationChecks.Check(pose.Current == goals[i] && !pose.UnderBridge,
                    $"Ship at span {spans[i].id.Value} reached {pose.Current} instead of {goals[i]} after leaving. {pose.Order}.");
            }
        });

        test("Naval: a diving submarine evades optics and radar, fires torpedoes and is tracked by sonar", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var submarine = catalog.Units.Single(unit => unit.Id == "low-profile-submarine");
            var corvette = catalog.Units.Single(unit => unit.Id == "faceted-corvette");
            var destroyer = catalog.Units.Single(unit => unit.Id == "faceted-destroyer");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var radar = new UnitDefinition("radar-test", 100, locomotor: submarine.Locomotor, body: BodyShape.None, visionRadius: 8192,
                sensors: new(detectors: [new("radar", "radar.ground", 8192),
                    new("optical", "visual", 8192, SensorDisplay.Model, ["stealth"])]));
            SimulationWorld Create()
            {
                var world = SimulationWorld.CreateWithMechanics(new() { FogMode = FogMode.Visible },
                    [submarine, corvette, destroyer, radar], 20480, 20480,
                    navigationGrid: new(20, 20, terrain: Enumerable.Repeat(water, 400)),
                    players: [new(1, "Blue"), new(2, "Red"), new(3, "Green")]);
                world.AddInitialUnit(0, Cell(6, 6), 1);
                world.AddInitialUnit(1, Cell(11, 6), 2);
                world.AddInitialUnit(2, Cell(6, 13), 3);
                world.AddInitialUnit(3, Cell(9, 4), 2);
                world.RestrictCommandsToPlayers();
                return world;
            }

            EntityId sub = new(1), ship = new(2), sonar = new(3);
            using var world = Create();
            world.SynchronizeVisibility();
            NavigationChecks.Check(world.IsVisible(2, sub), "The surfaced submarine should be visible to the corvette.");
            world.Step([
                new(1, 1, 1, CommandKind.Move, sub, Cell(9, 6)),
                new(1, 1, 2, CommandKind.UseAbility, sub, Action: "submerge"),
                new(1, 1, 3, CommandKind.SetStance, sub, Amount: (int)UnitStance.HoldFire),
                new(1, 2, 1, CommandKind.SetStance, ship, Amount: (int)UnitStance.HoldFire),
                new(1, 3, 1, CommandKind.SetStance, sonar, Amount: (int)UnitStance.HoldFire)
            ]);
            NavigationChecks.Check(At(world, sub).Submergence is { PreviousDepth: 0, Depth: > 0 and < 1 } &&
                world.IsVisible(2, sub) && At(world, sub).Order.Kind == UnitActionKind.Move,
                "The dive should start at the surface and keep the movement order.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            int duration = submarine.Abilities.Single(a => a.Kind == AbilityKind.Submerge).DurationTicks;
            for (int i = 1; i < duration; i++)
            {
                world.Step(); restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report(), "An in-progress dive diverged after restoring a snapshot.");
            }
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using (var blue = frames.AcquireLatest(1)!)
            using (var red = frames.AcquireLatest(2)!)
            using (var green = frames.AcquireLatest(3)!)
            {
                NavigationChecks.Check(!world.IsVisible(2, sub) && !red.Poses.ToArray().Any(p => p.Id == sub) &&
                    red.Contacts.ToArray().All(c => c.Knowledge.Position != At(world, sub).Current), "Optical or radar detection leaked the submerged submarine.");
                NavigationChecks.Check(world.IsVisible(3, sub) && green.Poses.ToArray().Any(p => p.Id == sub && p.Cloaked &&
                    (p.Presentation.States & submarine.StateMask("submerged")) != 0), "The destroyer did not report the submarine.");
                NavigationChecks.Check(blue.Poses.ToArray().Any(p => p.Id == sub && p.Cloaked && p.Order.Kind == UnitActionKind.Move),
                    "Diving hid the friendly submarine or replaced its move order.");
            }
            NavigationChecks.Check(restored.IsVisible(3, sub) && !restored.IsVisible(2, sub), "Restoring changed sonar or concealment.");
            WorldCommand[] engage =
            [
                new(world.Tick + 1, 1, 4, CommandKind.AttackTarget, sub, TargetEntity: ship),
                new(world.Tick + 1, 3, 2, CommandKind.SetStance, sonar, Amount: (int)UnitStance.Defensive)
            ];
            world.Step(engage); restored.Step(engage);
            bool torpedoHit = false, aswFired = false, launchDepthChecked = false;
            for (int i = 0; i < 35; i++)
            {
                world.Step(); restored.Step();
                if (!launchDepthChecked)
                {
                    var shots = new ProjectilePose[world.ProjectileCount];
                    world.CopyProjectilePoses(shots);
                    if (shots.FirstOrDefault(p => p.Departure.Source == sub) is { Id: > 0 } launched)
                    {
                        NavigationChecks.Check(launched.LaunchSubmergence == byte.MaxValue,
                            "The torpedo should remember the submarine's full dive at launch.");
                        using var withTorpedo = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                        withTorpedo.CopyProjectilePoses(shots);
                        NavigationChecks.Check(shots.Any(p => p.Id == launched.Id && p.LaunchSubmergence == byte.MaxValue),
                            "Restoring a torpedo dropped its submerged launch depth.");
                        launchDepthChecked = true;
                    }
                }
                torpedoHit |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.ProjectileImpact && e.Entity == sub && e.TargetEntity == ship && e.ProjectileId != 0);
                aswFired |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == sonar && e.TargetEntity == sub &&
                    destroyer.Weapons[e.Mount].Weapon.Id == "naval-asw-torpedo");
                NavigationChecks.Check(world.Report() == restored.Report(), "Diving and torpedo flight diverged after restoring a snapshot.");
            }
            NavigationChecks.Check(launchDepthChecked && torpedoHit && aswFired && At(world, ship).Health < corvette.MaxHealth &&
                At(world, sub).Health == submarine.MaxHealth - 86,
                $"Expected only torpedo hits against the submarine. Patrol hit: {torpedoHit}, ASW fired: {aswFired}, submarine HP: {At(world, sub).Health}, corvette HP: {At(world, ship).Health}.");
            world.Step([new(world.Tick + 1, 1, 8, CommandKind.UseAbility, sub, Action: "active-sonar")]);
            NavigationChecks.Check(At(world, sub).Submergence.Depth == 1 && world.IsVisible(2, sub) && !At(world, sub).Cloaked,
                "Active sonar must expose a submerged boat without changing its depth.");
            using (var ping = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create))
                NavigationChecks.Check(ping.IsVisible(2, sub) && ping.Report() == world.Report(), "An active sonar toggle was lost on restore.");
            world.Step([new(world.Tick + 1, 2, 2, CommandKind.AttackTarget, ship, TargetEntity: sub)]);
            NavigationChecks.Check(At(world, ship).Order.Kind != UnitActionKind.Attack, "A regular cannon could target the revealed submerged boat.");
            world.Step([new(world.Tick + 1, 1, 9, CommandKind.UseAbility, sub, Action: "active-sonar")]);
            NavigationChecks.Check(!world.IsVisible(2, sub), "Switching sonar off failed to restore concealment.");
            world.Step([new(world.Tick + 1, 1, 5, CommandKind.UseAbility, sub, Action: "submerge")]);
            var rising = At(world, sub).Submergence;
            NavigationChecks.Check(rising is { PreviousDepth: 1, Depth: > 0 and < 1 } && !world.IsVisible(2, sub),
                "Surfacing should start at full depth and retain concealment while still below the threshold.");
            world.Step([new(world.Tick + 1, 1, 6, CommandKind.UseAbility, sub, Action: "submerge")]);
            NavigationChecks.Check(At(world, sub).Submergence is { Depth: 1, Diving: true } reversed &&
                reversed.PreviousDepth == rising.Depth, "Reversing a transition skipped depth.");
            world.Step([new(world.Tick + 1, 1, 7, CommandKind.UseAbility, sub, Action: "submerge")]);
            for (int i = 1; i < duration; i++) world.Step();
            NavigationChecks.Check(At(world, sub).Submergence.Depth == 0 && world.IsVisible(2, sub) && !At(world, sub).Cloaked,
                "Completing the ascent did not restore optical detection.");
        });

        test("Naval: ballistic missiles launch straight up and Bastion shells reach a high shore", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var sub = catalog.Units.Single(u => u.Id == "low-profile-submarine");
            var bastion = catalog.Units.Single(u => u.Id == "bastion-destroyer");
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var grid = new NavigationGrid(24, 16, terrain: Enumerable.Range(0, 384).Select(i => i % 24 >= 12 ? grass : water),
                surface: Enumerable.Range(0, 384).Select(i => new SurfaceSample(i % 24 >= 12 ? 3072 : 0)));
            var target = new UnitDefinition("hill-target", 1000, movable: false, locomotor: catalog.Locomotion.Profiles["tracked"],
                body: BodyShape.Circle(320));
            SimulationWorld Create()
            {
                var world = new SimulationWorld([sub, bastion, target], 24576, 16384, navigationGrid: grid);
                world.AddInitialUnit(0, Cell(5, 5), 1);
                world.AddInitialUnit(1, Cell(5, 9), 1);
                world.AddInitialUnit(2, Cell(15, 7) with { Elevation = 3072 }, 2);
                return world;
            }

            using var world = Create();
            world.Step([
                new(1, 1, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(3)),
                new(1, 1, 2, CommandKind.AttackTarget, new(2), TargetEntity: new(3))
            ]);
            ProjectilePose Missile()
            {
                var shots = new ProjectilePose[world.ProjectileCount];
                world.CopyProjectilePoses(shots);
                return shots.FirstOrDefault(x => x.UnitType == 0);
            }
            while (Missile() == default && world.Tick < 90) world.Step();
            var launched = Missile();
            NavigationChecks.Check(launched != default && launched.Current.X == Cell(5, 5).X && launched.Current.Y == Cell(5, 5).Y,
                "The submarine missile did not launch from above the hull.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            var prior = launched.Current;
            for (int i = 0; i < sub.Weapons[1].Weapon.VerticalLaunchTicks; i++)
            {
                world.Step(); restored.Step();
                var current = Missile().Current;
                NavigationChecks.Check(current.X == prior.X && current.Y == prior.Y && current.Elevation > prior.Elevation,
                    "The missile changed horizontal position during the launch leg.");
                NavigationChecks.Check(world.Report() == restored.Report(), "The restored launch changed the ballistic path.");
                prior = current;
            }
            world.Step();
            NavigationChecks.Check(Missile().Current.X > prior.X, "The missile never turned toward its destination.");
            long artilleryHits = 0;
            while (world.Tick < 120)
            {
                world.Step();
                artilleryHits += world.Events.ToArray().Count(e => e.Kind == WorldEventKind.ProjectileImpact &&
                    e.Entity == new EntityId(2) && e.Position.Elevation >= 3072 && e.Position.X > 12 * 1024);
            }
            NavigationChecks.Check(artilleryHits >= 2 && At(world, new(3)).Health < target.MaxHealth,
                $"Expected two Bastion shells to reach the high shore, got {artilleryHits}.");
        });

        test("Naval: minelayer deploys exact water points and private mines lose targets without sharing sonar", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var types = new[] { "faceted-frigate", "naval-mine", "sensor-buoy", "low-profile-submarine" }
                .Select(id => catalog.Units.Single(u => u.Id == id)).ToArray();
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var grid = new NavigationGrid(24, 24, terrain: Enumerable.Range(0, 576).Select(i => i % 24 == 0 ? grass : water));
            EntityId layer = new(1), firstVictim = new(2), secondVictim = new(3);
            SimulationWorld Create()
            {
                var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                    types, 24576, 24576, navigationGrid: grid, players: [new(1, "Blue", 150), new(2, "Red")]);
                world.AddInitialUnit(0, Cell(4, 10), 1);
                world.AddInitialUnit(3, Cell(15, 10), 2);
                world.AddInitialUnit(3, Cell(18, 12), 2);
                world.RestrictCommandsToPlayers();
                return world;
            }
            using var world = Create();
            var minePoint = Cell(9, 10);
            long sequence = 10;
            void Step(params WorldCommand[] commands) => world.Step(commands);
            WorldCommand Command(uint owner, CommandKind kind, EntityId entity, WorldPosition point = default,
                string? action = null, int amount = 1) => new(world.Tick + 1, owner, ++sequence, kind, entity, point, Action: action, Amount: amount);
            EntityPose Find(int type) => Poses(world).FirstOrDefault(p => p.UnitType == type);
            long Credits()
            {
                var players = new PlayerPose[world.PlayerCount];
                world.CopyPlayers(players);
                return players.Single(p => p.Id == 1).Credits;
            }

            Step(Command(1, CommandKind.UseAbility, layer, Cell(0, 10), "deploy-mine"),
                Command(2, CommandKind.UseAbility, firstVictim, action: "submerge"),
                Command(2, CommandKind.UseAbility, secondVictim, action: "submerge"),
                Command(2, CommandKind.SetStance, firstVictim, amount: (int)UnitStance.HoldFire),
                Command(2, CommandKind.SetStance, secondVictim, amount: (int)UnitStance.HoldFire),
                Command(1, CommandKind.SetStance, layer, amount: (int)UnitStance.HoldFire));
            NavigationChecks.Check(Find(1) == default && Credits() == 150, "A dry deployment was accepted or charged.");
            Step(Command(1, CommandKind.UseAbility, layer, minePoint, "deploy-mine"));
            NavigationChecks.Check(Credits() == 150 && Find(1) == default, "The charge was taken before arrival.");
            using (var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create))
            {
                for (int i = 0; i < 95 && Find(1) == default; i++)
                {
                    Step(); restored.Step();
                    NavigationChecks.Check(world.Report() == restored.Report(), "The restored deployment changed arrival or payment.");
                }
            }
            var mine = Find(1);
            NavigationChecks.Check(mine.Id != default && mine.Current == minePoint && Credits() == 100 &&
                world.IsVisible(1, mine.Id) && !world.IsVisible(2, mine.Id) &&
                !world.VisionSources.ToArray().Any(v => v.Id == mine.Id),
                "A successful deployment must create an owner-visible sonar-only mine with no player vision.");
            Step(Command(1, CommandKind.Move, mine.Id, Cell(7, 9)),
                Command(1, CommandKind.Move, layer, Cell(4, 21)));
            for (int i = 0; i < 250 && At(world, layer).Current != Cell(4, 21); i++) Step();
            Step(Command(2, CommandKind.Move, firstVictim, Cell(10, 10)));
            for (int i = 0; i < 100 && At(world, mine.Id).Current == minePoint; i++) Step();
            NavigationChecks.Check(At(world, mine.Id).Current.X > minePoint.X && !world.IsVisible(1, firstVictim),
                "The mine failed to chase a submerged foe privately or accepted a player move.");
            Step(Command(0, CommandKind.Destroy, firstVictim));
            var stopped = At(world, mine.Id).Current;
            for (int i = 0; i < 10; i++) Step();
            NavigationChecks.Check(At(world, mine.Id).Current == stopped, "The mine did not stay after losing its target.");
            Step(Command(2, CommandKind.Move, secondVictim, Cell(10, 10)));
            for (int i = 0; i < 200 && Find(1) != default; i++) Step();
            NavigationChecks.Check(Find(1) == default && At(world, secondVictim).Health == types[3].MaxHealth - 150,
                $"The mine failed to detonate against the submerged boat. HP: {At(world, secondVictim).Health}.");
            NavigationChecks.Check(!world.IsVisible(1, secondVictim), "The mine leaked a submerged target after detonation.");

            var buoyPoint = Cell(8, 10);
            Step(Command(1, CommandKind.UseAbility, layer, buoyPoint, "deploy-buoy"));
            for (int i = 0; i < 250 && Find(2) == default; i++) Step();
            var buoy = Find(2);
            NavigationChecks.Check(buoy.Id != default && buoy.Current == buoyPoint && Credits() == 50 &&
                world.IsVisible(1, secondVictim) && world.VisionSources.ToArray().Any(v => v.Id == buoy.Id) &&
                !types[2].Movable && types[2].Weapons.Count == 0,
                "The deployed buoy should be stationary, unarmed and supply both sight and sonar.");
        });

        test("Naval: mines attack amphibious vehicles only in water and ignore friendly hulls", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var mine = catalog.Units.Single(u => u.Id == "naval-mine");
            var amphibian = catalog.Units.Single(u => u.Id == "apc-mg");
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var grid = new NavigationGrid(20, 20, terrain: Enumerable.Range(0, 400).Select(i => i % 20 < 8 ? grass : water));
            using var world = new SimulationWorld([mine, amphibian], 20480, 20480, navigationGrid: grid);
            var device = world.AddInitialUnit(0, Cell(9, 10), 1);
            var friendly = world.AddInitialUnit(1, Cell(10, 10), 1);
            var enemy = world.AddInitialUnit(1, Cell(7, 10), 2);
            world.Step([
                new(1, 1, 1, CommandKind.SetStance, friendly, Amount: (int)UnitStance.HoldFire),
                new(1, 2, 1, CommandKind.SetStance, enemy, Amount: (int)UnitStance.HoldFire)
            ]);
            for (int i = 0; i < 20; i++) world.Step();
            NavigationChecks.Check(At(world, device).Current == Cell(9, 10) &&
                At(world, friendly).Health == amphibian.MaxHealth && At(world, enemy).Health == amphibian.MaxHealth,
                "The mine reacted to a beached enemy or a friendly amphibian.");
            world.Step([new(world.Tick + 1, 2, 2, CommandKind.Move, enemy, Cell(9, 10))]);
            for (int i = 0; i < 95 && Poses(world).Any(p => p.Id == device); i++) world.Step();
            NavigationChecks.Check(!Poses(world).Any(p => p.Id == device) &&
                At(world, enemy).Health == amphibian.MaxHealth - 150 && At(world, friendly).Health == amphibian.MaxHealth,
                "The mine did not detonate against the swimming amphibian or its blast damaged an ally.");
        });

        test("Naval: torpedoes cannot cross land or hit an amphibian after it beaches", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var submarine = catalog.Units.Single(unit => unit.Id == "low-profile-submarine");
            var ferry = catalog.Units.Single(unit => unit.Id == "bow-ramp-ferry");
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var terrain = Enumerable.Range(0, 400).Select(cell => cell % 20 is >= 12 and <= 13 ? grass : water);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogMode = FogMode.Visible },
                [submarine, ferry], 20480, 20480, navigationGrid: new(20, 20, terrain: terrain),
                players: [new(1, "Blue"), new(2, "Red")]);
            var sub = world.AddInitialUnit(0, Cell(8, 8), 1);
            var dry = world.AddInitialUnit(1, Cell(12, 6), 2);
            var acrossLand = world.AddInitialUnit(1, Cell(14, 8), 2);
            world.Step([new(1, 1, 1, CommandKind.UseAbility, sub, Action: "submerge")]);
            for (int i = 0; i < 12; i++)
            {
                world.Step();
                NavigationChecks.Check(world.ProjectileCount == 0, "A dry or land-separated target drew torpedo fire.");
            }
            world.Step([new(world.Tick + 1, 1, 2, CommandKind.ForceFire, sub, TargetEntity: dry)]);
            NavigationChecks.Check(world.ProjectileCount == 0 && At(world, dry).Health == ferry.MaxHealth, "Force fire bypassed the torpedo terrain restriction.");

            var launchPoint = new WorldPosition(12 * 1024 - 64, Cell(11, 8).Y);
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: launchPoint, UnitType: 1, Owner: 2)]);
            var runner = Poses(world).Single(p => p.Presentation.Owner == 2 && p.Id != dry && p.Id != acrossLand).Id;
            for (int i = 0; i < 15 && world.ProjectileCount == 0; i++) world.Step();
            NavigationChecks.Check(world.ProjectileCount == 1, "An amphibian in water did not draw torpedo fire.");
            world.Step([new(world.Tick + 1, 2, 1, CommandKind.Move, runner, Cell(13, 8))]);
            for (int i = 0; i < 15; i++) world.Step();
            NavigationChecks.Check(At(world, runner).Current.X >= 12 * 1024 && At(world, runner).Health == ferry.MaxHealth &&
                At(world, acrossLand).Health == ferry.MaxHealth, "A torpedo damaged a beached amphibian or reached the far side of the bank.");
        });
    }

    private static WorldPosition Cell(int x, int y) => new(x * 1024 + 512, y * 1024 + 512);
    private static EntityPose At(SimulationWorld world, EntityId id) => Poses(world).Single(p => p.Id == id);
}
