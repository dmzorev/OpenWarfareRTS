using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class DroneEscortChecks
{
    public static void Run(Action<string, Action> test) => test("Drone escorts follow, focus fire and retain links across recovery", () =>
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var map = MapScenario.Load(catalog, LiveContent.Read, MapScenario.DroneMap);
        SimulationWorld Create() => map.CreateWorld(new GameplayMechanics(), restrictPlayerCommands: true);
        using var world = Create();
        var initial = Poses(world);
        EntityId Find(string type) => initial.Single(p => catalog.Units[p.UnitType].Id == type).Id;
        EntityId At(int x, int y) => initial.Single(p => p.Current.X == x * 1024 + 512 && p.Current.Y == y * 1024).Id;
        var mobile = Find("uav-operator"); var station = Find("drone-microfactory");
        var mobileTarget = At(17, 7); var stationTarget = At(17, 17);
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
        NavigationChecks.Check(shooters.Contains(mobileDrone.Id) && stationDrones.All(p => shooters.Contains(p.Id)), "Escorts did not defend autonomously");

        world.Step([
            new(world.Tick + 1, 1, 1, CommandKind.AttackTarget, mobile, TargetEntity: mobileTarget),
            new(world.Tick + 1, 1, 2, CommandKind.AttackTarget, station, TargetEntity: stationTarget)]);
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        shooters.Clear();
        for (int tick = 0; tick < 75; tick++)
        {
            world.Step([]); restored.Step([]);
            foreach (var e in world.Events)
            {
                if (e.Kind != WorldEventKind.WeaponFired || e.Entity != mobileDrone.Id && !stationDrones.Any(p => p.Id == e.Entity)) continue;
                NavigationChecks.Check(e.TargetEntity == (e.Entity == mobileDrone.Id ? mobileTarget : stationTarget), "An escort ignored the explicitly assigned target");
                shooters.Add(e.Entity);
            }
        }
        NavigationChecks.Check(shooters.Contains(mobileDrone.Id) && stationDrones.All(p => shooters.Contains(p.Id)), "Not every drone fired on its assigned target");
        NavigationChecks.Check(world.Report().StateHash == restored.Report().StateHash, "Escort snapshot changed the result");
        NavigationChecks.Check(Poses(world).Single(p => p.Id == mobile).Current == initial.Single(p => p.Id == mobile).Current, "Delegated attack moved the operator");

        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, stationTarget)]);
        bool resumedDefense = false;
        for (int tick = 0; tick < 40 && !resumedDefense; tick++)
        {
            world.Step([]);
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.WeaponFired && e.TargetEntity == At(14, 14) && stationDrones.Any(p => p.Id == e.Entity))
                    resumedDefense = true;
        }
        NavigationChecks.Check(resumedDefense, "The post did not resume autonomous defense after losing its assigned target");

        var destination = new WorldPosition(7 * 1024, 8 * 1024);
        world.Step([new(world.Tick + 1, 1, 3, CommandKind.Move, mobile, destination)]);
        for (int tick = 0; tick < 100; tick++) world.Step([]);
        var moved = Poses(world);
        NavigationChecks.Check(moved.Single(p => p.Id == mobile).Current == destination &&
            MovementMath.DistanceSquared(moved.Single(p => p.Id == mobileDrone.Id).Current, destination) <= 1536L * 1536,
            "The ring drone did not follow its moving operator");

        world.Step([new(world.Tick + 1, 0, 2, CommandKind.Destroy, stationDrones[0].Id)]);
        world.Step([]);
        NavigationChecks.Check(Poses(world).Count(p => p.DroneController == station) == 2, "Losing a drone should leave its slot empty and preserve its peers");
        world.Step([new(world.Tick + 1, 0, 3, CommandKind.Destroy, station)]);
        NavigationChecks.Check(Poses(world).All(p => p.DroneController != station) && Poses(world).Any(p => p.Id == mobileDrone.Id), "Removing a controller did not clean up only its own escorts");
    });
}
