using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class DroneEscortChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Drone escorts follow, focus fire and retain links across recovery", FollowAndSortie);
        test("Drone escorts accept direct orders in range and recall when the controller moves away", DirectOrders);
    }

    private static void FollowAndSortie()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var map = MapScenario.Load(catalog, LiveContent.Read, MapScenario.DroneMap);
        SimulationWorld Create() => map.CreateWorld(new GameplayMechanics(), restrictPlayerCommands: true);
        using var world = Create();
        var initial = Poses(world);
        EntityId Find(string type) => initial.Single(p => catalog.Units[p.UnitType].Id == type).Id;
        EntityId At(int x, int y) => initial.Single(p => p.Current.X == x * 1024 + 512 && p.Current.Y == y * 1024).Id;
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
        try
        {
            for (int tick = 0; tick < 180; tick++)
            {
                world.Step([]); restored?.Step([]);
                foreach (var e in world.Events)
                {
                    if (e.Kind != WorldEventKind.WeaponFired || e.Entity != mobileDrone.Id && !stationDrones.Any(p => p.Id == e.Entity)) continue;
                    NavigationChecks.Check(e.TargetEntity == (e.Entity == mobileDrone.Id ? mobileTarget : stationTarget), "An escort ignored the explicitly assigned target");
                    shooters.Add(e.Entity);
                    if (e.Entity == mobileDrone.Id) drops.Add(e.Tick);
                }
                if (drops.Count == 1) restored ??= SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            }
            NavigationChecks.Check(restored is not null && world.Report().StateHash == restored.Report().StateHash, "Mid-sortie snapshot changed the result");
        }
        finally { restored?.Dispose(); }
        NavigationChecks.Check(shooters.Contains(mobileDrone.Id) && stationDrones.All(p => shooters.Contains(p.Id)), "Not every drone fired on its assigned target");
        NavigationChecks.Check(drops.Count == 2 && drops[1] - drops[0] > 12 &&
            Poses(world).Single(p => p.Id == mobileDrone.Id).Flight.Ammo == 2, "Expected two separate passes and a full reload without relaunching");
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
            moving > 20 && stalled <= moving / 10, "The drone stopped repeatedly instead of patrolling around its moving operator");

        world.Step([new(world.Tick + 1, 0, 2, CommandKind.Destroy, stationDrones[0].Id)]);
        world.Step([]);
        NavigationChecks.Check(Poses(world).Count(p => p.DroneController == station) == 2, "Losing a drone should leave its slot empty and preserve its peers");
        world.Step([new(world.Tick + 1, 0, 3, CommandKind.Destroy, station)]);
        NavigationChecks.Check(Poses(world).All(p => p.DroneController != station) && Poses(world).Any(p => p.Id == mobileDrone.Id), "Removing a controller did not clean up only its own escorts");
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
}
