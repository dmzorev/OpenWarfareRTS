using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using static NavigationChecks;

internal static class DroneEscortChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Drone hangars launch for a combat target and recover the same drone", CombatHangar);
        test("Drone hangars reload on the move and recover while servicing a drone", HangarReload);
        test("Drone escorts follow, focus fire and retain links across recovery", FollowAndSortie);
        test("Drone escorts accept direct orders in range and recall when the controller moves away", DirectOrders);
        test("Drone escorts designate moving attack targets and keep the pistol for close targets", DesignatedAttackMove);
        test("Drone escorts skip bridges on AttackMove and attack explicitly targeted bridges", DesignatedBridge);
        test("Drone tunnel: the operator crosses on AttackMove without targeting the entrances",
            () => EscortTransit("uav-operator", CommandKind.AttackMove));
        test("Drone tunnel: a scout wing travels with the radar buggy",
            () => EscortTransit("radar-buggy", CommandKind.Move));
        test("Drone escorts strike radar points without locking hidden entities", DesignatedRadarContact);
        test("Drone escorts circle reconnaissance waypoints and return when the leash moves", ScoutOrbit);
        test("Drone escorts recall a partly armed grenade drone without releasing a second grenade", RecallForReload);
        test("Drone escorts replace a lost scout after the configured delay across recovery", ReplaceScout);
        test("Drone escorts switch freely between all three variants and recover mid-production", SwitchDrones);
        test("Drone escorts accept direct grenade orders and ignore commands when empty", DirectGrenadeOrders);
        test("Drone escorts follow long-range attack orders from firing transports and garrisons", GarrisonOrders);
        test("Drone escorts attack along routes and return to defended points", ArmedRouteOrders);
        test("Drone escorts advance a replaced follow handler within their leash", ReplaceEscortFollow);
        test("Drone escorts follow actors, patrol waypoints and reject routes outside the leash", EscortNavigationOrders);
    }

    internal static UnitDefinition[] OperatorTypes(IReadOnlyList<UnitDefinition> units) =>
        new[] { "uav-operator", "grenade-drone", "ring-drone", "kamikaze-drone" }
            .Select(id => units.Single(unit => unit.Id == id)).ToArray();

    private static void CombatHangar()
    {
        using var world = new SimulationWorld([
            new("carrier", 100, droneEscort: new("ring", 1, 8000, deployment: DroneDeployment.OnDemand)),
            new("ring", 100, ["idle", "move", "fire"], weapon: new(1800, 2048, 24, 4),
                flight: new(speed: 256, cruiseAltitude: 1536), guardRadius: 4300),
            new("dummy", 85, armor: "Living")
        ], 30000, 22000);
        var carrier = world.AddInitialUnit(0, new(8000, 10000), 1);
        var enemy = world.AddInitialUnit(2, new(11500, 10000), 2);
        world.Step();
        var drone = Poses(world).Single(p => p.DroneController == carrier).Id;
        for (int i = 0; i < 20; i++) world.Step();
        NavigationChecks.Check(Poses(world).Single(p => p.Id == drone).Carrier == carrier, "An idle drone left the hangar");
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.AttackTarget, carrier, TargetEntity: enemy)]);
        bool fired = false;
        for (int i = 0; i < 120 && !fired; i++)
        {
            fired = world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone && e.TargetEntity == enemy);
            if (!fired) world.Step();
        }
        NavigationChecks.Check(fired, "The carrier did not launch its stored drone to attack");
        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, enemy)]);
        for (int i = 0; i < 120; i++) world.Step();
        NavigationChecks.Check(Poses(world).Single(p => p.Id == drone).Carrier == carrier, "The combat drone did not dock after losing its target");
    }

    private static void HangarReload()
    {
        SimulationWorld Create()
        {
            var world = new SimulationWorld([
                new("carrier", 100, droneEscort: new("grenade", 1, 12000, reloadTicks: 45, deployment: DroneDeployment.OnDemand)),
                new("grenade", 100, ["idle", "move", "fire"], weapons: [new("main", new(2000, 2048, 24, 4), AmmoPool: "main")],
                    flight: new(speed: 256, cruiseAltitude: 1536), ammo: new(new AmmoPoolDefinition("main", 2))),
                new("dummy", 85, armor: "Living")
            ], 30000, 22000);
            world.AddInitialUnit(0, new(8000, 10000), 1);
            world.AddInitialUnit(2, new(12500, 10000), 2);
            return world;
        }

        using var world = Create();
        world.Step();
        var carrier = Poses(world).Single(p => p.UnitType == 0).Id;
        var enemy = Poses(world).Single(p => p.UnitType == 2).Id;
        var drone = Poses(world).Single(p => p.DroneController == carrier).Id;
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.AttackTarget, carrier, TargetEntity: enemy)]);
        for (int i = 0; i < 140 && Current().Ammo[0].Remaining != 1; i++) world.Step();
        NavigationChecks.Check(Current().Ammo[0].Remaining == 1, "The first drone sortie did not fire");
        var destination = new WorldPosition(18176, 10000);
        world.Step([new(world.Tick + 1, 1, 2, CommandKind.Move, carrier, destination)]);
        for (int i = 0; i < 120 && Current().Carrier == default; i++) world.Step();
        NavigationChecks.Check(Current().Carrier == carrier && Current().Ammo[0].Remaining == 1 &&
            Poses(world).Single(p => p.Id == carrier).Current != destination, "A partly loaded drone did not dock with a moving carrier");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        for (int i = 0; i < 60; i++) { world.Step(); restored.Step(); }
        NavigationChecks.Check(Current().Carrier == carrier && Current().Ammo[0].Remaining == 2 &&
            world.Report().StateHash == restored.Report().StateHash, "Docked rearming or reload recovery failed");

        EntityPose Current() => Poses(world).Single(p => p.Id == drone);
    }

    private static void ArmedRouteOrders()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        foreach (bool grenade in new[] { false, true })
        foreach (bool defend in new[] { false, true })
        {
            UnitDefinition[] types = grenade ? OperatorTypes(catalog.Units) :
                [new("controller", 100, droneEscort: new("ring", 1, 12000)),
                    new("ring", 100, ["idle", "move", "fire"], weapon: new(1800, 2048, 24, 4),
                        flight: new(speed: 256, cruiseAltitude: 512), guardRadius: 2800)];
            using var world = new SimulationWorld([.. types, new("dummy", 85, armor: "Living")], 36000, 23000);
            var host = world.AddInitialUnit(0, new(8000, 10000), 1);
            var destination = new WorldPosition(17000, 10000);
            var enemy = world.AddInitialUnit(types.Length, new(defend ? 18000 : 13700, 10000), 2);
            world.Step();
            var drone = Poses(world).Single(p => p.DroneController == host).Id;
            world.Step([new(world.Tick + 1, 1, 1, defend ? CommandKind.Defend : CommandKind.AttackMove, drone, destination)]);
            bool fired = false, arrived = false;
            for (int tick = 0; tick < 240; tick++)
            {
                fired |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone && e.TargetEntity == enemy);
                arrived |= fired && Poses(world).Any(p => p.Id == drone && MovementMath.DistanceSquared(p.Current, destination) <= 64 * 64);
                if (arrived) break;
                world.Step();
            }
            NavigationChecks.Check(fired && arrived,
                $"The {(grenade ? "grenade" : "ring")} drone did not fire and reach its destination. Defend {defend}, fired {fired}");
        }
    }

    private sealed class EscortFollow : OrderHandler
    {
        public override bool StartOn(in OrderExecution actor, EntityId target) =>
            BuiltIn(UnitActionKind.Follow).StartOn(actor, target);

        public override void Advance(in OrderExecution actor)
        {
            if (actor.EscortRoute) actor.SetPhase(OrderPhase.Holding);
            else BuiltIn(UnitActionKind.Follow).Advance(actor);
        }
    }

    private static void ReplaceEscortFollow()
    {
        var mechanics = new GameplayMechanics
        {
            Orders = new Dictionary<UnitActionKind, GameplayRegistration<OrderHandler>>
            {
                [UnitActionKind.Follow] = new("test.escort-follow", 1, static () => new EscortFollow())
            }
        };
        using var world = SimulationWorld.CreateWithMechanics(mechanics, [
            new("controller", 100, droneEscort: new("ring", 1, 8000)),
            new("ring", 100, ["idle", "move", "fire"], weapon: new(1750, 1750, 12, 4),
                flight: new(speed: 256, cruiseAltitude: 512)),
            new("ally", 100)
        ], 30000, 22000);
        var controller = world.AddInitialUnit(0, new(8000, 10000), 1);
        var ally = world.AddInitialUnit(2, new(11500, 11000), 1);
        world.Step();
        var drone = Poses(world).Single(p => p.DroneController == controller).Id;
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.Follow, drone, TargetEntity: ally),
            new(world.Tick + 1, 1, 2, CommandKind.Move, drone, new(9300, 8000), Queued: true)]);
        NavigationChecks.Check(Poses(world).Single(p => p.Id == drone).Order is
            { Kind: UnitActionKind.Follow, Phase: OrderPhase.Holding, QueuedCount: 1 },
            "The escort bypassed the replacement or lost its pending move");
    }

    private static void EscortNavigationOrders()
    {
        using var world = new SimulationWorld([
            new("controller", 100, droneEscort: new("ring", 1, 8000)),
            new("ring", 100, ["idle", "move", "fire"], weapon: new(1750, 1750, 12, 4),
                flight: new(speed: 256, cruiseAltitude: 512)),
            new("ally", 100)
        ], 30000, 22000);
        var controller = world.AddInitialUnit(0, new(8000, 10000), 1);
        var ally = world.AddInitialUnit(2, new(11500, 11000), 1);
        world.Step();
        var drone = Poses(world).Single(p => p.DroneController == controller).Id;
        var followGoal = new WorldPosition(13500, 12000);
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.Follow, drone, TargetEntity: ally),
            new(world.Tick + 1, 1, 2, CommandKind.Move, ally, followGoal)]);
        for (int i = 0; i < 80; i++) world.Step();
        NavigationChecks.Check(MovementMath.DistanceSquared(Poses(world).Single(p => p.Id == drone).Current, followGoal) < 1200L * 1200,
            "The drone did not follow its moving ward");
        var outside = new WorldPosition(18800, 10000);
        world.Step([new(world.Tick + 1, 1, 3, CommandKind.AttackMove, drone, outside)]);
        NavigationChecks.Check(Poses(world).Single(p => p.Id == drone).Order.Kind == UnitActionKind.Follow,
            "A point outside the leash replaced the current order");
        var patrol = new WorldPosition(9300, 8000);
        world.Step([new(world.Tick + 1, 1, 4, CommandKind.Patrol, drone, patrol),
            new(world.Tick + 1, 1, 5, CommandKind.Patrol, drone, outside, Queued: true)]);
        int visits = 0;
        for (int i = 0; i < 190; i++)
        {
            var p = Poses(world).Single(p => p.Id == drone);
            if (MovementMath.DistanceSquared(p.Current, patrol) == 0) visits++;
            NavigationChecks.Check(p.Order.Kind == UnitActionKind.Patrol && MovementMath.DistanceSquared(p.Current, new(8000, 10000)) <= 8000L * 8000,
                "Patrol left the leash or the invalid waypoint replaced it");
            world.Step();
        }
        NavigationChecks.Check(visits >= 2, "The drone did not repeat the patrol");

        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: patrol with { X = patrol.X + 600 }, UnitType: 2, Owner: 2),
            new(world.Tick + 1, 1, 6, CommandKind.SetStance, drone, Amount: (int)UnitStance.HoldFire)]);
        var enemy = Poses(world).Single(p => p.Presentation.Owner == 2).Id;
        for (int i = 0; i < 80; i++)
        {
            NavigationChecks.Check(!world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone),
                "The drone fired while patrolling with HoldFire");
            world.Step();
        }
        world.Step([new(world.Tick + 1, 1, 7, CommandKind.SetStance, drone, Amount: (int)UnitStance.Aggressive)]);
        bool attacked = false;
        for (int i = 0; i < 80 && !attacked; i++)
        {
            attacked = world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone && e.TargetEntity == enemy);
            world.Step();
        }
        NavigationChecks.Check(attacked, "The drone did not resume attacking on patrol after changing stance");
    }

    private static void SwitchDrones()
    {
        var types = OperatorTypes(LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units);
        SimulationWorld Create()
        {
            var scenario = new SimulationWorld(types, 27000, 20000, players: [new(1, "Blue", 0)]);
            scenario.AddInitialUnit(0, new(11000, 10000), 1);
            return scenario;
        }
        using var world = Create();
        var host = Poses(world).Single().Id;
        world.Step();
        var previous = Poses(world).Single(p => p.DroneController == host);
        NavigationChecks.Check(previous.UnitType == 1 && Poses(world).Single(p => p.Id == host).Upgrade.Completed == "drone-grenade",
            "The operator must enter with the grenade upgrade and an armed drone");
        foreach (var (variant, expectedType) in new[] { ("drone-machinegun", 2), ("drone-kamikaze", 3), ("drone-grenade", 1) })
        {
            var upgrade = types[0].Upgrades.Single(u => u.Id == variant);
            world.Step([new(world.Tick + 1, 1, 1, CommandKind.StartUpgrade, host, TargetEntity: host, Action: upgrade.Id)]);
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            for (int tick = 1; tick < upgrade.Ticks; tick++)
            {
                var poses = Poses(world);
                var pilot = poses.Single(p => p.Id == host);
                NavigationChecks.Check(pilot.Upgrade.Completed is null && pilot.Upgrade.Project == variant &&
                    !poses.Any(p => p.DroneController == host || p.Id == previous.Id), "The old drone or upgrade survived a switch");
                world.Step(); restored.Step();
            }
            previous = Poses(world).Single(p => p.DroneController == host);
            NavigationChecks.Check(previous.UnitType == expectedType && Poses(world).Single(p => p.Id == host).Upgrade.Completed == variant &&
                world.Report().StateHash == restored.Report().StateHash, "Wrong drone or duration after completing the switch");
        }
    }

    private static void DirectGrenadeOrders()
    {
        var types = OperatorTypes(LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units);
        using var world = new SimulationWorld([.. types, new("dummy", 1000)], 30000, 22000);
        var host = world.AddInitialUnit(0, new(8000, 10000), 1);
        var target = world.AddInitialUnit(4, new(14500, 10000), 2);
        world.Step();
        var drone = Poses(world).Single(p => p.DroneController == host).Id;
        var waypoint = new WorldPosition(10000, 12500);
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.Move, drone, waypoint)]);
        for (int i = 0; i < 40; i++) world.Step();
        var at = Poses(world).Single(p => p.Id == drone);
        NavigationChecks.Check(at.Current.X == waypoint.X && at.Current.Y == waypoint.Y && at.Order.Kind == UnitActionKind.Move,
            "The grenade drone did not obey the independent waypoint");
        world.Step([new(world.Tick + 1, 1, 2, CommandKind.AttackTarget, drone, TargetEntity: target)]);
        int shots = 0;
        for (int i = 0; i < 120 && shots < 2; i++)
        {
            shots += world.Events.ToArray().Count(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone && e.TargetEntity == target);
            if (shots < 2) world.Step();
        }
        NavigationChecks.Check(shots == 2, "The grenade drone did not run two passes against its own target");
        world.Step([new(world.Tick + 1, 1, 3, CommandKind.Move, drone, waypoint)]);
        for (int i = 0; i < 130; i++) world.Step();
        var ready = Poses(world).Single(p => p.Id == drone);
        NavigationChecks.Check(ready.Ammo[0].Remaining == 2 && ready.Order.Kind != UnitActionKind.Move &&
            MovementMath.DistanceSquared(ready.Current, Poses(world).Single(p => p.Id == host).Current) <= 2304L * 2304,
            $"An empty drone accepted a new waypoint or did not reload. Ammo {ready.Ammo[0].Remaining}, order {ready.Order.Kind}, position {ready.Current}");
    }

    private static void GarrisonOrders()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        var types = OperatorTypes(units);
        foreach (var (mobile, firing, radar) in new[] { (false, true, false), (true, true, false), (true, true, true), (true, false, false) })
        {
            var carrierType = units.Single(u => u.Id == (mobile ? "apc-mg" : "bunker"));
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = radar ? 1024 : null },
                [.. types, carrierType, new("enemy", 1000, sensors: new(signatures: ["visual", "radar.ground"])),
                    new("radar", 100, body: BodyShape.None, sensors: new(detectors: [new("radar", "radar.ground", 18432, SensorDisplay.Contact)])),
                    new("engineer", 100, constructionRange: 3072)],
                30000, 22000, players: [new(1, "Blue", 500), new(2, "Red")]);
            var origin = new WorldPosition(8000, 10000);
            var carrier = world.AddInitialUnit(4, origin, 1);
            var host = world.AddInitialUnit(0, new(5500, 10000), 1);
            var enemy = world.AddInitialUnit(5, new(17408, 10240), 2);
            if (radar) world.AddInitialUnit(6, new(6500, 8000), 1);
            if (mobile && firing)
            {
                var engineer = world.AddInitialUnit(7, new(8000, 8000), 1);
                world.Step([new(1, 1, 1, CommandKind.StartUpgrade, engineer, TargetEntity: carrier, Action: "firing-ports")]);
                for (int i = 0; i < 170 && Poses(world).Single(p => p.Id == carrier).Upgrade.Completed != "firing-ports"; i++) world.Step();
                NavigationChecks.Check(Poses(world).Single(p => p.Id == carrier).Upgrade.Completed == "firing-ports", "The APC needs its firing ports");
            }
            world.Step([new(world.Tick + 1, 1, 1, CommandKind.Enter, host, TargetEntity: carrier)]);
            for (int i = 0; i < 80 && Poses(world).Single(p => p.Id == host).Carrier != carrier; i++) world.Step();
            NavigationChecks.Check(Poses(world).Single(p => p.Id == host).Carrier == carrier, "The test operator must be inside the carrier");
            var drone = Poses(world).Single(p => p.DroneController == host).Id;
            WorldCommand order = new(world.Tick + 1, 1, 2, CommandKind.AttackTarget, carrier, TargetEntity: enemy);
            if (radar)
            {
                var frames = new FrameExchange();
                frames.TryPublish(world);
                using var frame = frames.AcquireLatest(1)!;
                var mark = frame.Contacts.ToArray().Single().Knowledge;
                order = new WorldCommand(world.Tick + 1, 1, 2, CommandKind.AttackContact, carrier) { ContactId = mark.Id };
            }
            world.Step([order]);
            bool fired = false;
            for (int tick = 0; tick < 95; tick++)
            {
                fired |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone &&
                    e.TargetEntity == (radar ? default : enemy));
                world.Step();
            }
            NavigationChecks.Check(fired == firing && (!firing || Poses(world).Single(p => p.Id == carrier).Current == origin),
                $"Passenger designation did not respect carrier permissions or range. Mobile {mobile}, firing {firing}, radar {radar}");
        }
    }

    private static void FollowAndSortie()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var map = MapScenario.Load(catalog, LiveContent.Read, MapScenario.DroneMap);
        SimulationWorld Create() => map.CreateWorld(new GameplayMechanics(), restrictPlayerCommands: true);
        using var world = Create();
        var initial = Poses(world);
        EntityId Find(string type) => initial.Single(p => catalog.Units[p.UnitType].Id == type).Id;
        EntityId At(int x, int y) => initial.Single(p => p.Current.X == x * 1024 && p.Current.Y == y * 1024).Id;
        var mobile = Find("uav-operator"); var station = Find("drone-microfactory");
        var mobileTarget = At(17, 7); var stationTarget = At(20, 17);
        world.Step([]);
        var mobileDrone = Poses(world).Single(p => p.DroneController == mobile);
        var stationDrones = Poses(world).Where(p => p.DroneController == station).ToArray();
        NavigationChecks.Check(stationDrones.Length == 3 && stationDrones.Select(p => p.Current).Distinct().Count() == 3 &&
            stationDrones.All(p => p.Flight.Airborne) && mobileDrone.Flight.Airborne, "Expected one airborne escort and three separate defenders");

        var shooters = new HashSet<EntityId>();
        for (int tick = 0; tick < 60; tick++)
        {
            world.Step([]);
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.WeaponFired) shooters.Add(e.Entity);
        }
        NavigationChecks.Check(!shooters.Contains(mobileDrone.Id) && stationDrones.All(p => shooters.Contains(p.Id)), "Autonomous defense must use the ring drones only");
        var defensePost = initial.Single(p => p.Id == station).Current;
        NavigationChecks.Check(Poses(world).Any(p => p.DroneController == station &&
            MovementMath.DistanceSquared(p.Current, defensePost) > 2304L * 2304), "Ring drones did not leave patrol to intercept inside the guard radius");
        int targetHealth = Poses(world).Single(p => p.Id == mobileTarget).Health;

        world.Step([
            new(world.Tick + 1, 1, 1, CommandKind.AttackTarget, mobile, TargetEntity: mobileTarget),
            new(world.Tick + 1, 1, 2, CommandKind.AttackTarget, station, TargetEntity: stationTarget)]);
        SimulationWorld? restored = null;
        shooters.Clear();
        var drops = new List<long>();
        int lowestReload = int.MaxValue;
        int lowTicks = 0;
        try
        {
            for (int tick = 0; tick < 180; tick++)
            {
                world.Step(); restored?.Step();
                foreach (var e in world.Events)
                {
                    if (e.Kind != WorldEventKind.WeaponFired || e.Entity != mobileDrone.Id && !stationDrones.Any(p => p.Id == e.Entity)) continue;
                    NavigationChecks.Check(e.TargetEntity == (e.Entity == mobileDrone.Id ? mobileTarget : stationTarget), "An escort ignored the explicitly assigned target");
                    shooters.Add(e.Entity);
                    if (e.Entity == mobileDrone.Id) drops.Add(e.Tick);
                }
                if (drops.Count == 1) restored ??= SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                var drone = Poses(world).Single(p => p.Id == mobileDrone.Id);
                if (drone.Ammo[0].Remaining == 0)
                {
                    NavigationChecks.Check(drone.Flight.Airborne, "A grenade drone landed during rearm");
                    lowestReload = Math.Min(lowestReload, drone.Current.Elevation);
                    if (drone.Current.Elevation <= 640) lowTicks++;
                }
            }
            NavigationChecks.Check(restored is not null && world.Report().StateHash == restored.Report().StateHash, "Mid-sortie snapshot changed the result");
        }
        finally { restored?.Dispose(); }
        NavigationChecks.Check(shooters.Contains(mobileDrone.Id) && stationDrones.All(p => shooters.Contains(p.Id)), "Not every drone fired on its assigned target");
        NavigationChecks.Check(lowTicks > 20 && drops.Count == 2 && drops[1] - drops[0] > 12 &&
            Poses(world).Single(p => p.Id == mobileDrone.Id).Ammo[0].Remaining == 2, "Expected two separate passes and a full reload without relaunching");
        NavigationChecks.Check(lowestReload is > 512 and <= 640 && Poses(world).Single(p => p.Id == mobileDrone.Id).Current.Elevation > 1500,
            "The drone must descend next to the operator before reloading and climb after rearming");
        NavigationChecks.Check(Poses(world).Single(p => p.Id == mobileTarget).Health < targetHealth, "Neither grenade damaged its target");
        NavigationChecks.Check(Poses(world).Single(p => p.Id == mobile).Current == initial.Single(p => p.Id == mobile).Current, "Delegated attack moved the operator");

        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, stationTarget)]);
        bool resumedDefense = false;
        for (int tick = 0; tick < 40 && !resumedDefense; tick++)
        {
            world.Step([]);
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.WeaponFired && e.TargetEntity == At(20, 14) && stationDrones.Any(p => p.Id == e.Entity))
                    resumedDefense = true;
        }
        NavigationChecks.Check(resumedDefense, "The post did not resume autonomous defense after losing its assigned target");

        var destination = new WorldPosition(7 * 1024, 8 * 1024);
        world.Step([new(world.Tick + 1, 1, 3, CommandKind.Move, mobile, destination)]);
        int moving = 0, stalled = 0;
        for (int tick = 0; tick < 100; tick++)
        {
            world.Step([]);
            var poses = Poses(world);
            var pilot = poses.Single(p => p.Id == mobile);
            var drone = poses.Single(p => p.Id == mobileDrone.Id);
            if (pilot.Current == pilot.Previous) continue;
            moving++;
            if (drone.Current == drone.Previous) stalled++;
        }
        var moved = Poses(world);
        NavigationChecks.Check(moved.Single(p => p.Id == mobile).Current == destination &&
            MovementMath.DistanceSquared(moved.Single(p => p.Id == mobileDrone.Id).Current, destination) <= 2304L * 2304 &&
            moving > 20 && stalled <= moving / 10, $"The drone must patrol while the operator moves. Moved {moving}, stalled {stalled}, reached {moved.Single(p => p.Id == mobile).Current}");

        world.Step([new(world.Tick + 1, 0, 2, CommandKind.Destroy, stationDrones[0].Id)]);
        world.Step([]);
        NavigationChecks.Check(Poses(world).Count(p => p.DroneController == station) == 2, "Losing a drone should leave its slot empty and preserve its peers");
        world.Step([new(world.Tick + 1, 0, 3, CommandKind.Destroy, station)]);
        NavigationChecks.Check(Poses(world).All(p => p.DroneController != station) && Poses(world).Any(p => p.Id == mobileDrone.Id), "Removing a controller did not clean up only its own escorts");
    }

    private static void RecallForReload()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        using var world = new SimulationWorld([.. OperatorTypes(units), new("dummy", 1000)], 30000, 20000);
        var host = world.AddInitialUnit(0, new(6000, 10000), 1);
        var target = world.AddInitialUnit(4, new(12000, 10000), 2);
        world.Step([new(1, 1, 1, CommandKind.AttackTarget, host, TargetEntity: target)]);
        var drone = Poses(world).Single(p => p.DroneController == host).Id;
        int Ammo() => Poses(world).Single(p => p.Id == drone).Ammo[0].Remaining;
        for (int i = 0; i < 80 && Ammo() == 2; i++) world.Step();
        NavigationChecks.Check(Ammo() == 1, "The drone never released its first grenade");
        world.Step([new(world.Tick + 1, 1, 2, CommandKind.ReloadDrone, host)]);
        for (int i = 0; i < 130 && Ammo() != 2; i++)
        {
            NavigationChecks.Check(Ammo() == 1, "The drone used its second grenade after recall");
            world.Step();
        }
        NavigationChecks.Check(Ammo() == 2, "The recalled drone did not rearm automatically");
    }

    private static void ReplaceScout()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        var carrier = units.First(u => u.Id == "radar-buggy");
        var scout = units.First(u => u.Id == "scout-drone");
        SimulationWorld Create()
        {
            var scenario = new SimulationWorld([carrier, scout], 28000, 26000);
            scenario.AddInitialUnit(0, new(12000, 12000), 1);
            return scenario;
        }
        using var world = Create();
        var vehicle = Poses(world).Single().Id;
        world.Step();
        var first = Poses(world).Single(p => p.DroneController == vehicle).Id;
        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, first)]);
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        for (int i = 1; i < carrier.DroneEscort!.RespawnTicks; i++)
        {
            world.Step(); restored.Step();
            NavigationChecks.Check(!Poses(world).Any(p => p.DroneController == vehicle), "The drone replaced immediately or too early");
        }
        world.Step(); restored.Step();
        var fresh = Poses(world).Single(p => p.DroneController == vehicle);
        NavigationChecks.Check(fresh.Id != first && fresh.Flight.Airborne && fresh.Presentation.Owner == 1 &&
            world.Report().StateHash == restored.Report().StateHash, "Scout replacement or recovery differed");
    }

    private static void DirectOrders()
    {
        using var world = new SimulationWorld([
            new("operator", 100, droneEscort: new("ring", 1, 4096)),
            new("ring", 100, ["idle", "move", "fire"], weapon: new(1800, 2048, 10, 4),
                flight: new(speed: 256, cruiseAltitude: 512)),
            new("dummy", 300)
        ], 24576, 16384);
        world.RestrictCommandsToPlayers();
        var host = world.AddInitialUnit(0, new(8192, 8192), 1);
        var inside = world.AddInitialUnit(2, new(10500, 6400), 2);
        var outside = world.AddInitialUnit(2, new(14000, 8192), 2);
        world.Step();
        var drone = Poses(world).Single(p => p.DroneController == host).Id;
        var point = new WorldPosition(11000, 8192);
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.Move, drone, point)]);
        for (int i = 0; i < 50; i++) world.Step();
        var at = Poses(world).Single(p => p.Id == drone);
        NavigationChecks.Check(at.Current.X == point.X && at.Current.Y == point.Y && at.Order.Kind == UnitActionKind.Move,
            "Manual movement must arrive and hold its point");
        world.Step([new(world.Tick + 1, 1, 2, CommandKind.AttackTarget, drone, TargetEntity: outside)]);
        NavigationChecks.Check(Poses(world).Single(p => p.Id == drone).Order.Kind == UnitActionKind.Move,
            "An out-of-range target replaced a valid order");
        world.Step([new(world.Tick + 1, 1, 3, CommandKind.AttackTarget, drone, TargetEntity: inside)]);
        bool attacked = false;
        for (int i = 0; i < 30; i++)
        {
            world.Step();
            attacked |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone && e.TargetEntity == inside);
        }
        NavigationChecks.Check(attacked, "A ring drone did not fire at a direct target");
        world.Step([new(world.Tick + 1, 1, 4, CommandKind.Move, host, new(2048, 8192))]);
        bool recalls = false;
        for (int i = 0; i < 110; i++)
        {
            world.Step();
            recalls |= Poses(world).Single(p => p.Id == drone).Order.Phase == OrderPhase.Approaching;
        }
        var final = Poses(world);
        NavigationChecks.Check(recalls && MovementMath.DistanceSquared(final.Single(p => p.Id == drone).Current,
            final.Single(p => p.Id == host).Current) <= 2304L * 2304, "Drone did not automatically return to its controller");
    }

    private static void DesignatedAttackMove()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        using var world = new SimulationWorld([.. OperatorTypes(units), new("target", 30, armor: "Living")], 36000, 24000);
        var start = new WorldPosition(6000, 10000);
        var goal = new WorldPosition(26000, 10000);
        var controller = world.AddInitialUnit(0, start, 1);
        var distant = world.AddInitialUnit(4, new(17500, 10000), 2);
        var nearby = world.AddInitialUnit(4, new(7100, 10000), 2);
        world.Step([new(1, 1, 1, CommandKind.AttackMove, controller, goal)]);
        var drone = Poses(world).Single(p => p.DroneController == controller).Id;
        bool distantShot = false, closeShot = false;
        for (int i = 0; i < 400 && Poses(world).Single(p => p.Id == controller).Current != goal; i++)
        {
            foreach (var e in world.Events)
            {
                if (e.Kind != WorldEventKind.WeaponFired) continue;
                if (e.Entity == controller)
                {
                    NavigationChecks.Check(e.TargetEntity == nearby, "The operator fired at a distant target or fired its designator as a weapon");
                    closeShot = true;
                }
                if (e.Entity == drone && e.TargetEntity == distant)
                {
                    NavigationChecks.Check(MovementMath.DistanceSquared(Poses(world).Single(p => p.Id == controller).Current, start) < 1024L * 1024,
                        "The operator closed to pistol distance before designating a target");
                    distantShot = true;
                }
            }
            world.Step();
        }
        NavigationChecks.Check(distantShot && closeShot && Poses(world).Single(p => p.Id == controller).Current == goal,
            "AttackMove did not use both ranges and resume its original route");
    }

    private static void DesignatedBridge()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        var bridgeType = units.Single(unit => unit.Id == "road-bridge");
        GridCell[] deck = [new(14, 9), new(14, 10)];
        var grid = new NavigationGrid(32, 24, deck);
        using var world = new SimulationWorld([.. OperatorTypes(units), bridgeType], 32 * 1024, 24 * 1024, navigationGrid: grid);
        var controller = world.AddInitialUnit(0, new(6144, 10752), 1);
        var bridge = world.AddInitialUnit(4, new(12800, 10752), 0);
        world.AddInitialBridge(bridge, deck);
        var goal = new WorldPosition(20480, 10752);
        world.Step([new(1, 1, 1, CommandKind.AttackMove, controller, goal)]);
        for (int tick = 0; tick < 300; tick++)
        {
            var poses = Poses(world);
            NavigationChecks.Check(poses.All(p => p.Order.Target != bridge) && poses.Single(p => p.Id == bridge).Health == bridgeType.MaxHealth,
                "AttackMove acquired the neutral bridge");
            if (poses.Single(p => p.Id == controller).Current == goal) break;
            world.Step();
        }
        NavigationChecks.Check(Poses(world).Single(p => p.Id == controller).Current == goal, "The operator did not finish its AttackMove route");

        world.Step([new(world.Tick + 1, 1, 2, CommandKind.AttackTarget, controller, TargetEntity: bridge)]);
        var drone = Poses(world).Single(p => p.DroneController == controller).Id;
        for (int tick = 0; tick < 160; tick++)
        {
            if (world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone && e.TargetEntity == bridge))
                return;
            world.Step();
        }
        throw new InvalidOperationException("The drone did not fire at the explicitly targeted bridge");
    }

    private static void EscortTransit(string controllerType, CommandKind order)
    {
        const int size = WorldPosition.UnitsPerCell;
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        var controller = units.Single(unit => unit.Id == controllerType);
        UnitDefinition[] escortTypes = controllerType == "uav-operator" ? OperatorTypes(units) :
            [controller, units.Single(unit => unit.Id == controller.DroneEscort!.Unit)];
        int tunnelType = escortTypes.Length;
        UnitDefinition[] types = [.. escortTypes, units.Single(unit => unit.Id == "tunnel-entrance"),
            new("observer", 100, movable: false, visionRadius: 16 * size, destruction: DestructionPolicy.Invulnerable)];
        using var world = Create();
        var host = Poses(world).Single(p => p.UnitType == 0).Id;
        var entrances = Poses(world).Where(p => p.UnitType == tunnelType).OrderBy(p => p.Current.X).Select(p => p.Id).ToArray();
        var goal = Point(23, 8);
        world.Step();
        var original = Poses(world).Single(p => p.DroneController == host);
        NavigationChecks.Check(world.IsVisible(2, original.Id), "The observer should see the drone before transit");
        world.Step([new(world.Tick + 1, 1, 1, order, host, goal)]);
        for (int tick = 0; tick < 160 && !Pose(host).Transit.Active; tick++)
        {
            NavigationChecks.Check(!entrances.Contains(Pose(host).Order.Target),
                "AttackMove acquired a neutral tunnel entrance");
            world.Step();
        }
        var trip = Pose(host).Transit;
        NavigationChecks.Check(trip.Active && trip.Exit == entrances[1], "The controller did not enter the tunnel");

        var hiddenAt = Pose(original.Id).Current;
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        for (; world.Tick < trip.ArrivalTick; world.Step(), restored.Step())
        {
            var drone = Pose(original.Id);
            NavigationChecks.Check(drone.Transit == trip && drone.Current == hiddenAt && !world.IsVisible(2, drone.Id) &&
                !world.VisionSources.ToArray().Any(s => s.Id == drone.Id || s.Id == host),
                "The drone remained on the map during transit");
            NavigationChecks.Check(restored.Report() == world.Report(), "Recovery diverged while the escort was in transit");
        }
        var emerged = Pose(original.Id);
        var exited = Pose(host);
        NavigationChecks.Check(!exited.Transit.Active && !emerged.Transit.Active && emerged.Current == emerged.Previous &&
            emerged.DroneController == host && emerged.Health == original.Health && emerged.Ammo.Count == original.Ammo.Count &&
            (original.Ammo.Count == 0 || emerged.Ammo[0] == original.Ammo[0]) &&
            MovementMath.DistanceSquared(emerged.Current, exited.Current) <= 2048L * 2048 && restored.Report() == world.Report(),
            "The same drone did not emerge next to its controller after recovery");
        for (int tick = 0; tick < 160 && Pose(host).Current != goal; tick++) world.Step();
        NavigationChecks.Check(Pose(host).Current == goal, "The route did not resume after transit");

        EntityPose Pose(EntityId id) => Poses(world).Single(p => p.Id == id);
        static WorldPosition Point(int x, int y) => new(x * size + size / 2, y * size + size / 2);

        SimulationWorld Create()
        {
            var grid = new NavigationGrid(28, 18, Enumerable.Range(0, 18).Select(y => new GridCell(11, y)));
            var fixture = SimulationWorld.CreateWithMechanics(new() { FogCellSize = size }, types, 28 * size, 18 * size,
                navigationGrid: grid, players: [new(1, "Blue"), new(2, "Red")]);
            fixture.AddInitialUnit(tunnelType, new(5 * size, 4 * size));
            fixture.AddInitialUnit(tunnelType, new(18 * size, 4 * size));
            fixture.AddInitialUnit(0, Point(5, 8), 1);
            fixture.AddInitialUnit(types.Length - 1, Point(5, 11), 2);
            return fixture;
        }
    }

    private static void DesignatedRadarContact()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        foreach (var (variant, expectedPasses) in new[] { ("drone-grenade", 2), ("drone-machinegun", 1), ("drone-kamikaze", 1) })
            CheckContact(variant, expectedPasses);

        void CheckContact(string variant, int expectedPasses)
        {
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [.. OperatorTypes(units), new("radar", 100, body: BodyShape.None, sensors: new(detectors: [new("radar", "radar.ground", 18432, SensorDisplay.Contact)])),
                    new("target", 1000, sensors: new(signatures: ["visual", "radar.ground"]))], 30000, 16000,
                players: [new(1, "Blue"), new(2, "Red")]);
            var start = new WorldPosition(4096, 4096);
            var controller = world.AddInitialUnit(0, start, 1);
            var radar = world.AddInitialUnit(4, new(4096, 6144), 1);
            var target = world.AddInitialUnit(5, new(14000, 4096), 2);
            if (variant != "drone-grenade")
            {
                var upgrade = units.Single(u => u.Id == "uav-operator").Upgrades.Single(u => u.Id == variant);
                world.Step([new(1, 1, 1, CommandKind.StartUpgrade, controller, TargetEntity: controller, Action: upgrade.Id)]);
                for (int i = 1; i < upgrade.Ticks; i++) world.Step();
            }
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using var frame = frames.AcquireLatest(1)!;
            var contact = frame.Contacts.ToArray().Single().Knowledge;
            NavigationChecks.Check(!frame.Poses.ToArray().Any(p => p.Id == target), "Radar test requires a hidden target");
            world.Step([new WorldCommand(world.Tick + 1, 1, 2, CommandKind.AttackContact, controller) { ContactId = contact.Id }]);
            var drone = Poses(world).Single(p => p.DroneController == controller).Id;
            int passes = 0;
            for (int i = 0; i < 150 && passes < expectedPasses; i++)
            {
                foreach (var shot in world.Events.ToArray().Where(e => e.Kind == WorldEventKind.WeaponFired))
                {
                    NavigationChecks.Check(shot.Entity == drone && shot.TargetEntity == default && shot.Position.X == contact.Position.X &&
                        shot.Position.Y == contact.Position.Y, "The designator fired or passed a hidden entity lock to its drone");
                    passes++;
                }
                world.Step();
            }
            NavigationChecks.Check(passes == expectedPasses && Poses(world).Single(p => p.Id == controller).Current == start,
                "The operator did not delegate the requested radar strike with " + variant);
            if (variant != "drone-grenade")
            {
                NavigationChecks.Check(Poses(world).Single(p => p.Id == target).Health < 1000, "The coordinate strike did no damage: " + variant);
                return;
            }
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Remove, radar)]);
            for (int i = 0; i < 140; i++)
            {
                NavigationChecks.Check(!world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired), "A lost radar contact kept receiving grenades");
                world.Step();
            }
            NavigationChecks.Check(Poses(world).Single(p => p.Id == target).Health < 1000, "Coordinate attacks missed the stationary radar target");
        }
    }

    private static void ScoutOrbit()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        var buggy = units.First(u => u.Id == "radar-buggy");
        var wing = units.First(u => u.Id == "scout-drone");
        var detectors = wing.Sensors!.Detectors;
        NavigationChecks.Check(buggy.Sensors!.Detectors.Count == 0 && detectors.Any(d => d.Channel == SensorDefinition.Optical) &&
            detectors.Any(d => d.Signature == "radar.ground") && detectors.Any(d => d.Signature == "radar.air"),
            "The optical detector and both radar signatures must follow the scout");
        using var world = new SimulationWorld([buggy, wing], 48000, 36000);
        var origin = new WorldPosition(19000, 19000);
        var vehicle = world.AddInitialUnit(0, origin, 1);
        world.Step();
        var drone = Poses(world).Single(p => p.DroneController == vehicle).Id;
        world.Step();
        var follow = ObserveOrbit(origin, 180);
        var point = origin with { X = 27500 };
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.Move, drone, point)]);
        for (int i = 0; i < 100; i++) world.Step();
        var sent = ObserveOrbit(point, 100);
        NavigationChecks.Check(follow.Quadrants == 4 && sent.Quadrants == 4 && sent.Maximum <= 1600 && follow.Maximum > 2 * sent.Maximum,
            $"Expected wider patrol around the vehicle and a tight orbit at its destination. Follow {follow}, sent {sent}");
        world.Step([new(world.Tick + 1, 1, 2, CommandKind.Move, vehicle, new(7000, 19000))]);
        bool recalled = false;
        for (int i = 0; i < 230; i++)
        {
            world.Step();
            recalled |= Poses(world).Single(p => p.Id == drone).Order.Phase == OrderPhase.Approaching;
        }
        var final = Poses(world);
        NavigationChecks.Check(recalled && MovementMath.DistanceSquared(final.Single(p => p.Id == vehicle).Current, final.Single(p => p.Id == drone).Current) < 4200L * 4200,
            "The scout kept circling a point outside the moving leash");

        var lookout = new WorldPosition(11000, 23000);
        world.Step([new(world.Tick + 1, 1, 3, CommandKind.Patrol, drone, lookout)]);
        int visits = 0;
        bool wasNear = false;
        for (int i = 0; i < 250; i++)
        {
            var pose = Poses(world).Single(p => p.Id == drone);
            bool near = MovementMath.DistanceSquared(pose.Current, lookout) <= 1024L * 1024;
            if (near && !wasNear) visits++;
            wasNear = near;
            NavigationChecks.Check(pose.Order.Kind == UnitActionKind.Patrol && pose.Current != pose.Previous,
                "The scout dropped its patrol or stopped in flight");
            world.Step();
        }
        NavigationChecks.Check(visits >= 2, "The scout did not repeat its patrol");

        (int Quadrants, double Maximum) ObserveOrbit(WorldPosition center, int ticks)
        {
            var quadrants = new HashSet<(bool, bool)>();
            double maximum = 0;
            for (int i = 0; i < ticks; i++)
            {
                var pose = Poses(world).Single(p => p.Id == drone);
                NavigationChecks.Check(pose.Flight.Airborne && pose.Current != pose.Previous, $"A fixed wing paused in its orbit at tick {world.Tick}: {pose.Current}");
                quadrants.Add((pose.Current.X >= center.X, pose.Current.Y >= center.Y));
                maximum = Math.Max(maximum, Math.Sqrt(MovementMath.DistanceSquared(pose.Current, center)));
                world.Step();
            }
            return (quadrants.Count, maximum);
        }
    }
}
