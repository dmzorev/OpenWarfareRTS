using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class AirOperationsChecks
{
    internal static void Run(Action<string, Action> test)
    {
        test("Air operations: a slow turret waits for aim while a guided missile leaves along the barrel", TurretLaunch);
        test("Air operations: a VTOL services off-patrol and releases the pad on return", ServiceReturn);
        test("Air operations: ground passengers reach pad and runway transports, then drop in flight", BoardingAndDrop);
        test("Air operations: kamikaze escorts wait in flight or land and detach for an ambush", KamikazeAmbush);
    }

    private static void TurretLaunch()
    {
        foreach (bool guided in new[] { false, true })
        {
            var weapon = new WeaponDefinition(8192, 8192, 30, 60, windupTicks: 0,
                projectile: guided ? ProjectileKind.Missile : ProjectileKind.Cannon, projectileSpeed: 400, spatialTrajectory: true);
            using var world = new SimulationWorld([new("turret", 100, ["idle", "move", "fire"], movable: false,
                weapons: [new("main", weapon, TurnRate: 16)]), new("target", 100)], 22000, 20000);
            var gun = world.AddInitialUnit(0, new(7000, 9000), 1);
            var target = world.AddInitialUnit(1, new(13000, 9000), 2);
            world.Step([new(1, 1, 1, CommandKind.AttackTarget, gun, TargetEntity: target)]);
            WorldEvent shot = default;
            for (int tick = 0; tick < 30 && shot.Tick == 0; tick++)
            {
                shot = world.Events.ToArray().FirstOrDefault(e => e.Kind == WorldEventKind.WeaponFired);
                if (shot.Tick == 0) world.Step();
            }
            if (shot.Tick == 0 || !guided && (shot.Tick < 12 || shot.Departure.MountFacing.Y != 0))
                throw new InvalidOperationException("The unguided shot fired before traversing the turret.");
            if (!guided) continue;
            world.Step();
            var pose = new ProjectilePose[world.ProjectileCount];
            world.CopyProjectilePoses(pose);
            if (shot.Tick != 1 || pose.Length != 1 || pose[0].Current.Y >= pose[0].Previous.Y || Math.Abs(pose[0].Current.X - pose[0].Previous.X) > 160)
                throw new InvalidOperationException("The guided missile went straight to its eastward target instead of leaving along the northward barrel.");
        }
    }

    private static void ServiceReturn()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        int pad = IndexOf(units.ToArray(), "helipad");
        int vtol = IndexOf(units.ToArray(), "missile-tiltrotor");
        SimulationWorld Create()
        {
            var world = new SimulationWorld(units, 32000, 28000);
            world.AddInitialUnit(pad, new(9000, 9000), 1);
            world.AddInitialUnit(vtol, new(18600, 11000, 3584), 1);
            world.AddInitialUnit(IndexOf(units.ToArray(), "power-plant"), new(7000, 18000), 1);
            return world;
        }
        using var world = Create();
        var start = Poses(world)[1].Current;
        world.Step([new(1, 1, 1, CommandKind.ReturnToBase, new(2))]);
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        bool serviced = false;
        for (int i = 0; i < 250; i++)
        {
            world.Step(); restored.Step();
            serviced |= Poses(world)[1].Flight is { Airbase.Value: > 0, Airborne: false };
        }
        var result = Poses(world)[1];
        if (!serviced || !result.Flight.Airborne || result.Flight.Airbase != default ||
            MovementMath.DistanceSquared(start, result.Current) > 256L * 256 || world.Report().StateHash != restored.Report().StateHash)
            throw new InvalidOperationException($"VTOL service did not return to its saved point and free the pad. {result.Current}, {result.Flight.Phase}, {result.Flight.Airbase}.");
    }

    private static void BoardingAndDrop()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var units = catalog.Units.ToArray();
        var types = new[] { "helipad", "tiltrotor", "airfield", "transport-aircraft", "rifleman", "tank" }
            .Select(id => IndexOf(units, id)).ToArray();
        byte grass = catalog.Locomotion!.TerrainIndex("grass");
        using var world = new SimulationWorld(units, 65536, 49152,
            navigationGrid: new NavigationGrid(64, 48, terrain: Enumerable.Repeat(grass, 64 * 48)));
        var pad = BuildingScenario.FootprintCenter(new(12288, 12288), units[types[0]].Footprint!);
        var field = BuildingScenario.FootprintCenter(new(25600, 24576), units[types[2]].Footprint!);
        var offset = units[types[2]].Airbase!.Slots[0];
        world.AddInitialUnit(types[0], pad, 1);
        var tilt = world.AddInitialUnit(types[1], pad, 1);
        world.AddInitialUnit(types[2], field, 1);
        var plane = world.AddInitialUnit(types[3], new(field.X + offset.X, field.Y + offset.Y), 1);
        var padPassenger = world.AddInitialUnit(types[4], new(8750, 12288), 1);
        var infantry = world.AddInitialUnit(types[4], new(19500, 23000), 1);
        var tank = world.AddInitialUnit(types[5], new(19000, 21000), 1);
        world.Step([new(1, 1, 1, CommandKind.Enter, padPassenger, TargetEntity: tilt),
            new(1, 1, 2, CommandKind.Enter, infantry, TargetEntity: plane), new(1, 1, 3, CommandKind.Enter, tank, TargetEntity: plane)]);
        var events = new List<string>();
        for (int i = 0; i < 160; i++)
        {
            foreach (var e in world.Events) events.Add($"{e.Tick}/{e.Kind}/{e.Entity.Value}");
            world.Step();
        }
        EntityPose Pose(EntityId id) => Poses(world).Single(p => p.Id == id);
        if (Pose(padPassenger).Carrier != tilt || Pose(infantry).Carrier != plane || Pose(tank).Carrier != plane)
            throw new InvalidOperationException($"Could not board on the pad and runway. {string.Join(", ", Poses(world).Select(p => $"{p.Id.Value} at {p.Current} ({p.Order.Phase}/{p.Order.Destination}) carrier {p.Carrier.Value}, base {p.Flight.Airbase.Value}"))}. {string.Join(", ", events)}");
        var goal = new WorldPosition(41984, 23552);
        world.Step([new(world.Tick + 1, 1, 4, CommandKind.UnloadAt, plane, goal)]);
        bool descending = false;
        for (int i = 0; i < 600 && Pose(tank).Carrier != default; i++)
        {
            world.Step();
            if (Pose(tank).CargoDrop is { Ticks: > 0, Origin: not null })
                descending |= Pose(plane).Flight.Airborne && Pose(plane).Current != Pose(plane).Previous;
        }
        if (!descending || Pose(infantry).Carrier != default || Pose(tank).Carrier != default ||
            MovementMath.DistanceSquared(Pose(tank).Current, goal) > 3072L * 3072)
            throw new InvalidOperationException($"The transport did not deliver both payloads while flying. {Pose(plane).Current}, {Pose(plane).Flight.Phase}, {Pose(tank).Carrier}.");
    }

    private static void KamikazeAmbush()
    {
        var units = LiveContent.Manifest("isometric/game.yaml").LoadUnits().Units;
        var types = DroneEscortChecks.OperatorTypes(units);
        var upgrade = types[0].Upgrades.Single(u => u.Id == "drone-kamikaze");
        var droneType = units.Single(u => u.Id == "kamikaze-drone");
        foreach (bool land in new[] { false, true })
        {
            using var world = new SimulationWorld([.. types, new("dummy", 300)], 26000, 21000);
            var host = world.AddInitialUnit(0, new(7200, 10000), 1);
            world.Step([new(1, 1, 1, CommandKind.StartUpgrade, host, TargetEntity: host, Action: upgrade.Id)]);
            for (int i = 1; i < upgrade.Ticks; i++) world.Step();
            var drone = Poses(world).Single(p => p.DroneController == host).Id;
            var spot = new WorldPosition(12288, 10000);
            world.Step([new(world.Tick + 1, 1, 1, land ? CommandKind.Land : CommandKind.Move, drone, spot)]);
            for (int i = 0; i < 65; i++) world.Step();
            var waiting = Poses(world).Single(p => p.Id == drone);
            if (waiting.Flight.Airborne == land || (waiting.DroneController == default) != land ||
                MovementMath.DistanceSquared(spot, waiting.Current) > 384L * 384 || !land && waiting.Current.Elevation < 2048)
                throw new InvalidOperationException("The drone did not wait at the ordered spot with the expected attachment and altitude.");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: spot with { X = spot.X + 2800 }, UnitType: 4, Owner: 2)]);
            bool flew = false, struck = false, dived = false, accelerated = false, replaced = false;
            for (int i = 0; i < 70; i++)
            {
                world.Step();
                foreach (var pose in Poses(world).Where(p => p.Id == drone))
                {
                    flew |= pose.Flight.Airborne;
                    dived |= pose.Current.Elevation < pose.Previous.Elevation;
                    accelerated |= MovementMath.DistanceSquared(pose.Current, pose.Previous) >=
                        3L * droneType.Flight!.Speed * droneType.Flight.Speed;
                }
                struck |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone);
                replaced |= HasReplacement();
            }
            if (!flew || !struck || !dived || !accelerated || Poses(world).Any(p => p.Id == drone))
                throw new InvalidOperationException($"Kamikaze ambush (landed: {land}) failed: flew {flew}, fired {struck}, dived {dived}, accelerated {accelerated}.");
            for (int i = 0; i < upgrade.Ticks && !replaced; i++)
            {
                world.Step();
                replaced = HasReplacement();
            }
            NavigationChecks.Check(replaced,
                "The operator did not receive a replacement after losing or detaching its drone");

            bool HasReplacement() => Poses(world).Any(p => p.Id != drone && p.DroneController == host && p.Flight.Airborne);
        }
    }

    private static int IndexOf(UnitDefinition[] units, string id) => Array.FindIndex(units, unit => unit.Id == id);
}
