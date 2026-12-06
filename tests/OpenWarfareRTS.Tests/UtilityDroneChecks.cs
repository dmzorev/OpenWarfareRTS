using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class UtilityDroneChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Utility drones: a replacement resumes the blueprint and the host can cancel delegation", ConstructionRecovery);
        test("Utility drones: three engineers accelerate construction, repair, capture and upgrades", EngineeringThroughput);
        test("Utility drones: three supply drones credit cargo through their mobile station", SupplyRuns);
        test("Utility drones: hangars deploy for work, roam over construction and recover patrol mode", Hangars);
    }

    private static Func<SimulationWorld> Scenario(int workers = 1)
    {
        var manifest = LiveContent.Manifest("labs/utility-drones-game.yaml");
        var catalog = manifest.LoadUnits();
        manifest.LoadModels().ValidateUnits(catalog);
        var map = MapScenario.Load(catalog, LiveContent.Read, "labs/maps/utility-drones.yaml");
        return () => map.CreateWorld(new GameplayMechanics(), workers: workers, restrictPlayerCommands: true);
    }

    private static EntityPose At(SimulationWorld world, int x, int y) =>
        Poses(world).Single(p => p.Current.X == x * 1024 && p.Current.Y == y * 1024 && !p.Flight.Airborne);

    private static EntityPose Find(SimulationWorld world, EntityId id) => Poses(world).Single(p => p.Id == id);

    private static void ConstructionRecovery()
    {
        var create = Scenario();
        using var world = create();
        var host = At(world, 5, 5).Id;
        var site = new WorldPosition(15360, 8192);
        world.Step([new(1, 1, 1, CommandKind.PlanConstruction, host, site, Action: "workshop")]);
        var project = new ConstructionProjectPose[world.ConstructionProjectCount];
        world.CopyConstructionProjects(project);
        var foundation = project.Single().Id;
        AdvanceUntil(world, () => Poses(world).Any(p => p.Id == foundation && p.Construction.Work > 12), 160, "The original drone never began construction");
        var drone = Poses(world).Single(p => p.DroneController == host).Id;
        int work = Find(world, foundation).Construction.Work;
        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, drone)]);
        for (int i = 0; i < 50; i++) world.Step();
        NavigationChecks.Check(Find(world, foundation).Construction.Work == work && Find(world, host).Order.Kind == UnitActionKind.Build,
            "The carrier worked without a drone or lost the build order");

        var snapshot = world.CaptureSnapshot();
        using var restored = SimulationWorld.RestoreSnapshot(snapshot, create);
        using var diverted = SimulationWorld.RestoreSnapshot(snapshot, create);
        diverted.Step([new(diverted.Tick + 1, 1, 2, CommandKind.Move, host, new(6144, 6144))]);
        for (int i = 0; i < 130; i++) diverted.Step();
        NavigationChecks.Check(Find(diverted, foundation).Construction.Work == work &&
            Poses(diverted).Any(p => p.DroneController == host && p.Id != drone), "The replacement started an obsolete job");
        for (int i = 0; i < 680 && Find(world, foundation).Construction.Active; i++)
        {
            world.Step();
            restored.Step();
        }
        NavigationChecks.Check(!Find(world, foundation).Construction.Active && world.Report().StateHash == restored.Report().StateHash &&
            Poses(world).Any(p => p.DroneController == host && p.Id != drone), "The replacement failed to finish the remembered job after recovery");
    }

    private static void EngineeringThroughput()
    {
        var create = Scenario(2);
        foreach (var kind in new[] { CommandKind.PlanConstruction, CommandKind.UseAbility, CommandKind.CaptureTarget, CommandKind.StartUpgrade })
        {
            long one = Measure(kind, 5);
            long three = Measure(kind, 12);
            NavigationChecks.Check(three < one, $"{kind} took {one} ticks with one drone and {three} with three");
        }

        long Measure(CommandKind kind, int y)
        {
            using var world = create();
            var host = At(world, 5, y);
            var bunker = At(world, 20, 5);
            var target = kind == CommandKind.CaptureTarget ? At(world, 20, 12) : bunker;
            string action = kind switch { CommandKind.PlanConstruction => "workshop", CommandKind.UseAbility => "repair", _ => "expanded" };
            world.Step([new(1, 1, 1, kind, host.Id, new(15360, y * 1024),
                TargetEntity: kind == CommandKind.PlanConstruction ? default : target.Id, Action: action)]);
            var participants = new HashSet<EntityId>();
            EntityId result = target.Id;
            if (kind == CommandKind.PlanConstruction)
            {
                var projects = new ConstructionProjectPose[world.ConstructionProjectCount];
                world.CopyConstructionProjects(projects);
                result = projects.Single().Id;
            }
            long start = 0;
            for (int i = 0; i < 1500; i++)
            {
                var poses = Poses(world);
                var resultPose = poses.FirstOrDefault(p => p.Id == result);
                int progress = kind switch
                {
                    CommandKind.PlanConstruction => resultPose.Construction.Work,
                    CommandKind.UseAbility => resultPose.Health - bunker.Health,
                    CommandKind.CaptureTarget => resultPose.Capture.Progress,
                    _ => resultPose.Upgrade.Work
                };
                if (progress > 0 && start == 0) start = world.Tick;
                foreach (var pose in poses)
                    if (pose.DroneController == host.Id && pose.Order.Phase == OrderPhase.Engaging) participants.Add(pose.Id);
                if (kind == CommandKind.UseAbility)
                    foreach (var e in world.Events)
                        if (e.Kind == WorldEventKind.WeaponFired)
                        {
                            NavigationChecks.Check(poses.Any(p => p.Id == e.Entity && p.DroneController == host.Id), "The carrier fired the repair beam itself");
                            participants.Add(e.Entity);
                        }
                bool done = kind switch
                {
                    CommandKind.PlanConstruction => resultPose.Id != default && !resultPose.Construction.Active,
                    CommandKind.UseAbility => resultPose.Health > bunker.Health + 215,
                    CommandKind.CaptureTarget => resultPose.Presentation.Owner == 1,
                    _ => resultPose.Upgrade.Completed == action
                };
                if (done)
                {
                    NavigationChecks.Check(start > 0 && participants.Count == (y == 5 ? 1 : 3),
                        $"{kind} used {participants.Count} workers at carrier row {y}");
                    return world.Tick - start;
                }
                world.Step();
            }
            throw new InvalidOperationException($"{kind} never finished at carrier row {y}.");
        }
    }

    private static void SupplyRuns()
    {
        var create = Scenario();
        using var world = create();
        var station = At(world, 5, 19).Id;
        var mine = Poses(world).Single(p => p.Supply.Amount == 300000);
        world.Step([new(1, 1, 1, CommandKind.UseAbility, station, TargetEntity: mine.Id, Action: "harvest")]);
        var loading = new HashSet<EntityId>();
        var players = new PlayerPose[world.PlayerCount];
        AdvanceUntil(world, () =>
        {
            foreach (var pose in Poses(world))
                if (pose.DroneController == station && pose.Supply.Amount > 0) loading.Add(pose.Id);
            world.CopyPlayers(players);
            return loading.Count == 3 && players.Single(p => p.Id == 1).Credits >= 3 * 24;
        }, 650, "The station did not receive deliveries from all three drones");

        var poses = Poses(world);
        var carrier = poses.Single(p => p.Id == station);
        NavigationChecks.Check(carrier.Current.X > 12 * 1024 && carrier.Supply.Amount == 0 &&
            mine.Supply.Amount - Find(world, mine.Id).Supply.Amount ==
                players.Single(p => p.Id == 1).Credits + poses.Where(p => p.DroneController == station).Sum(p => p.Supply.Amount),
            "The station mined directly or a delivery lost or duplicated resources");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), create);
        for (int i = 0; i < 135; i++) { world.Step(); restored.Step(); }
        NavigationChecks.Check(world.Report().StateHash == restored.Report().StateHash, "Supply routes changed after recovery");
    }

    private static void Hangars()
    {
        var create = Scenario();
        using var world = create();
        var solo = At(world, 5, 5).Id;
        var squad = At(world, 5, 12).Id;
        var station = At(world, 5, 19).Id;
        world.Step();
        var worker = Escorts(world, solo).Single().Id;
        var patrol = Escorts(world, squad).Select(p => p.Id).ToArray();
        NavigationChecks.Check(IsDocked(Find(world, worker), solo) && patrol.Length == 3 &&
            Escorts(world, squad).All(p => IsDocked(p, squad)) && Escorts(world, station).All(p => IsDocked(p, station)),
            "Idle drone carriers should begin with their drones onboard");

        world.Step([new(world.Tick + 1, 1, 1, CommandKind.LaunchDrones, squad)]);
        AdvanceUntil(world, () => Escorts(world, squad).All(p => p.Carrier == default && p.Flight.Airborne) &&
            Escorts(world, squad).Select(p => p.Current).Distinct().Count() == 3, 80, "The three drones did not separate into patrol");
        var patrolStart = Escorts(world, squad).Select(p => p.Current).ToArray();

        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), create);
        for (int i = 0; i < 80; i++) { world.Step(); restored.Step(); }
        NavigationChecks.Check(world.Report().StateHash == restored.Report().StateHash &&
            IsDocked(Find(world, worker), solo) && Escorts(world, squad).All(p => p.Carrier == default) &&
            !Escorts(world, squad).Select(p => p.Current).SequenceEqual(patrolStart),
            "Recovery lost an onboard drone or ended a manual patrol");

        world.Step([new(world.Tick + 1, 1, 2, CommandKind.RecallDrones, squad),
            new(world.Tick + 1, 1, 3, CommandKind.Move, squad, new(9900, 13000)),
            new(world.Tick + 1, 1, 4, CommandKind.PlanConstruction, solo, new(15360, 8192), Action: "workshop")]);
        var projects = new ConstructionProjectPose[world.ConstructionProjectCount];
        world.CopyConstructionProjects(projects);
        var foundation = projects.Single().Id;
        var workPositions = new HashSet<(int X, int Y)>();
        AdvanceUntil(world, () =>
        {
            var drone = Find(world, worker);
            if (drone.Carrier == default && drone.Order.Phase == OrderPhase.Engaging)
                workPositions.Add((drone.Current.X, drone.Current.Y));
            return Poses(world).Any(p => p.Id == foundation && !p.Construction.Active);
        }, 800, "The docked drone did not launch and build the workshop");
        NavigationChecks.Check(workPositions.Count >= 12, "The working drone did not move above the footprint");
        AdvanceUntil(world, () => IsDocked(Find(world, worker), solo) && patrol.All(id => IsDocked(Find(world, id), squad)),
            180, "Drones did not return to their carriers with their original identities");
        NavigationChecks.Check(patrol.All(id => Find(world, id).Current == Find(world, squad).Current),
            "Docked drones did not follow their moving carrier");

        static EntityPose[] Escorts(SimulationWorld world, EntityId carrier) =>
            Poses(world).Where(p => p.DroneController == carrier).ToArray();
        static bool IsDocked(EntityPose drone, EntityId carrier) =>
            drone.Carrier == carrier && !drone.Flight.Airborne && drone.Flight.Phase == FlightPhase.Landed;
    }

    private static void AdvanceUntil(SimulationWorld world, Func<bool> done, int limit, string message)
    {
        for (int i = 0; i < limit; i++)
        {
            if (done()) return;
            world.Step();
        }
        throw new InvalidOperationException(message);
    }
}
