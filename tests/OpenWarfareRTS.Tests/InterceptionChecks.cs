using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Samples;

internal static class InterceptionChecks
{
    private static readonly PlayerDefinition[] Players = [new(1, "Blue"), new(2, "Red"), new(3, "Observer")];

    internal static void Run(Action<string, Action> test)
    {
        test("Interception: cruise and ballistic projectiles can be stopped before their payload lands", () =>
        {
            foreach (string launcher in new[] { "tomahawk", "scud" })
                if (RunIntercept(launcher, radar: true) >= RunIntercept(launcher, radar: false))
                    throw new InvalidOperationException("Radar must let AA start engaging earlier than optical coverage alone.");
        });
        test("Interception: AA tracks an aircraft via radar without revealing its entity lock", RadarAircraft);
        test("Interception: the interceptor engages radar-only aircraft and cruise missiles in flight", FighterRadar);
        test("Interception: the sandbox's mobile and upgraded bunker AA protect the target", SandboxDefense);
        test("Interception: mobile AA turns before firing, launches along the mount and steers toward the missile", MobileLaunchCourse);
    }

    private static long RunIntercept(string launcher, bool radar)
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var aa = catalog.Units.Single(unit => unit.Id == "mobile-aa").Weapon!;
        var missile = catalog.Units.Single(unit => unit.Id == launcher).Weapon!;
        SimulationWorld Create()
        {
            var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, FogMode = FogMode.Hidden },
                [new("aa", 250, ["idle", "move", "fire"], weapon: aa, visionRadius: 3072),
                    new("launcher", 200, ["idle", "move", "fire"], weapon: missile, visionRadius: 24000),
                    new("payload-target", 1000),
                    new("radar", 150, sensors: new(detectors: [new("radar", "radar.air", 24000, SensorDisplay.Classified)]))],
                30000, 20000, players: Players);
            world.AddInitialUnit(0, new(17500, 11000), 1);
            world.AddInitialUnit(1, new(2200, 9000), 2);
            world.AddInitialUnit(2, new(19200, 9000), 1);
            if (radar) world.AddInitialUnit(3, new(11000, 6300), 1);
            world.RestrictCommandsToPlayers();
            world.SynchronizeVisibility();
            return world;
        }

        using var world = Create();
        world.Step([new(1, 2, 1, CommandKind.AttackTarget, new(2), TargetEntity: new(3))]);
        long first = long.MaxValue;
        bool intercepted = false, observed = false, ordered = false;
        var timeline = new List<string>();
        SimulationWorld? restored = null;
        try
        {
            var frames = new FrameExchange();
            for (int i = 0; i < 145; i++)
            {
                WorldCommand[] commands = [];
                if (radar && !ordered && first == long.MaxValue)
                {
                    frames.TryPublish(world);
                    using var blue = frames.AcquireLatest(1)!;
                    using var enemy = frames.AcquireLatest(3)!;
                    var contact = blue.Contacts.ToArray().SingleOrDefault(p => p.Knowledge.Class == ContactClass.Munition);
                    if (contact.Knowledge.Id != 0 && blue.Projectiles.IsEmpty && contact.Knowledge.Position.X >= 5800)
                    {
                        if (!enemy.Contacts.IsEmpty || contact.Health.HasValue || contact.Knowledge.UnitType.HasValue)
                            throw new InvalidOperationException("Radar exposed unsensed ordnance or detailed hidden stats.");
                        observed = true;
                        ordered = true;
                        commands = [new WorldCommand(world.Tick + 1, 1, 1, CommandKind.AttackContact, new(1)) { ContactId = contact.Knowledge.Id }];
                    }
                }
                world.Step(commands); restored?.Step(commands);
                foreach (var shot in world.Events)
                {
                    if (shot.Kind is WorldEventKind.WeaponFired or WorldEventKind.ProjectileImpact or WorldEventKind.ProjectileIntercepted)
                        timeline.Add($"{shot.Tick}/{shot.Kind}/{shot.Entity.Value}/{shot.ProjectileId}");
                    if (shot.Kind == WorldEventKind.WeaponFired && shot.Entity.Value == 1) first = Math.Min(first, shot.Tick);
                    if (shot.Kind == WorldEventKind.ProjectileIntercepted)
                    {
                        intercepted = true;
                        if (shot.Impact is not { Airborne: true } || shot.ForViewer(1) is not { } notification ||
                            shot.ForViewer(3) is not null)
                            throw new InvalidOperationException("The destruction must have an airborne contact and notify only observers or its owner.");
                        bool visible = world.Fog!.At(1, shot.Position) == CellVisibility.Visible;
                        if (visible != notification.Impact.HasValue)
                            throw new InvalidOperationException("The intercepting player must get the visual contact only while it is in sight.");
                    }
                    if (shot.Kind == WorldEventKind.Damaged && shot.Entity.Value == 3 && radar)
                        throw new InvalidOperationException($"{launcher} applied payload damage: {string.Join(", ", timeline)}.");
                }
                if (radar && restored is null && first != long.MaxValue && world.ProjectileCount >= 2)
                    restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                if (restored is not null && restored.Report().StateHash != world.Report().StateHash)
                    throw new InvalidOperationException("An interception changed after snapshot restore.");
            }
            if (radar && (!observed || !intercepted || restored is null))
                throw new InvalidOperationException($"{launcher} did not complete radar interception. Contact {observed}, interception {intercepted}, first shot {first}.");
        }
        finally { restored?.Dispose(); }
        return first;
    }

    private static void RadarAircraft()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var aa = catalog.Units.Single(unit => unit.Id == "mobile-aa").Weapon!;
        using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, FogMode = FogMode.Hidden },
            [new("aa", 250, ["idle", "move", "fire"], weapon: aa, visionRadius: 2048),
                new("plane", 250, flight: new(cruiseAltitude: 2048)),
                new("radar", 150, sensors: new(detectors: [new("radar", "radar.air", 20000, SensorDisplay.Classified)]))],
            26000, 16000, players: Players);
        var gun = world.AddInitialUnit(0, new(5000, 7000), 1);
        var plane = world.AddInitialUnit(1, new(14000, 7000, 2048), 2);
        world.AddInitialUnit(2, new(4300, 5000), 1);
        bool shot = false, damaged = false;
        for (int i = 0; i < 60; i++)
        {
            world.Step();
            foreach (var e in world.Events)
            {
                if (e.Kind == WorldEventKind.WeaponFired && e.Entity == gun && e.ForViewer(1) is { TargetEntity.Value: 0 }) shot = true;
                if (e.Kind == WorldEventKind.Damaged && e.Entity == plane) damaged = true;
            }
        }
        if (!shot || !damaged) throw new InvalidOperationException($"AA did not track and damage the aircraft on radar. Shot {shot}, damaged {damaged}.");
    }

    private static void SandboxDefense()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var map = InterceptionScenario.Load(catalog, LiveContent.Read);
        using var world = map.CreateWorld(new GameplayMechanics { FogCellSize = 1024, FogMode = FogMode.Hidden });
        var commands = InterceptionScenario.Commands.Append(new WorldCommand(200, 0, 1, CommandKind.Remove, new(2))).ToLookup(c => c.Tick);
        var defenders = new HashSet<uint>();
        var timeline = new List<string>();
        for (int tick = 1; tick <= 340; tick++)
        {
            world.Step(commands[tick].ToArray());
            foreach (var e in world.Events)
            {
                if (e.Kind == WorldEventKind.ProjectileIntercepted) defenders.Add(e.Entity.Value);
                if (e.Kind is WorldEventKind.WeaponFired or WorldEventKind.ProjectileIntercepted or WorldEventKind.InvalidOrder)
                    timeline.Add($"{tick}/{e.Kind}/{e.Entity.Value}");
            }
        }
        var poses = NavigationChecks.Poses(world);
        if (poses.Single(p => p.Id.Value == 3).Upgrade.Completed != "air-defense" || !defenders.Contains(2) || !defenders.Contains(3) ||
            poses.Single(p => p.Id.Value == 5).Health != catalog.Units.Single(u => u.Id == "power-plant").MaxHealth)
            throw new InvalidOperationException($"The fixture did not demonstrate both defenses: {string.Join(", ", timeline)}.");
    }

    private static void MobileLaunchCourse()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var aa = catalog.Units.Single(unit => unit.Id == "mobile-aa");
        var mount = aa.Weapons.Single();
        var cruise = catalog.Units.Single(unit => unit.Id == "tomahawk").Weapon!;
        using var world = new SimulationWorld([aa, new("launcher", 200, ["idle", "move", "fire"], weapon: cruise),
            new("payload-target", 1000)], 32000, 26000);
        var defense = world.AddInitialUnit(0, new(13000, 9000), 1);
        var launcher = world.AddInitialUnit(1, new(12900, 16000), 2);
        var target = world.AddInitialUnit(2, new(16000, 10800), 1);
        world.Step([new(1, 0, 1, CommandKind.AttackTarget, launcher, TargetEntity: target)]);
        var weapons = new WeaponPose[world.WeaponCount];
        long releaseTick = 0, projectileId = 0;
        int launchHeading = 0, preparation = 0;
        bool intercepted = false;
        for (int i = 0; i < 100 && !intercepted; i++, world.Step())
        {
            world.CopyWeaponPoses(weapons);
            var pose = weapons.Single(weapon => weapon.Entity == defense);
            int heading = AirMovement.Heading(pose.Facing.X, pose.Facing.Y);
            int turned = Difference(AirMovement.Heading(pose.PreviousFacing.X, pose.PreviousFacing.Y), heading);
            if (turned > mount.TurnRate)
                throw new InvalidOperationException("The AA mount skipped its turn rate.");
            if (releaseTick == 0 && pose.WindupEndTick > world.Tick && turned > 0) preparation++;

            var projectiles = new ProjectilePose[world.ProjectileCount];
            world.CopyProjectilePoses(projectiles);
            foreach (var e in world.Events)
            {
                if (e.Entity != defense) continue;
                if (e.Kind == WorldEventKind.ProjectileIntercepted) intercepted = true;
                if (e.Kind != WorldEventKind.WeaponFired || releaseTick != 0) continue;
                releaseTick = e.Tick;
                launchHeading = heading;
                var shot = projectiles.Single(p => p.Departure.Source == defense && p.Departure.Tick == releaseTick);
                projectileId = shot.Id;
                var outlet = mount.Outlets![e.Outlet];
                var pivot = Offset(e.Departure.Origin, e.Departure.BodyFacing, mount.OutletPivot.X, mount.OutletPivot.Y, mount.OutletPivot.Elevation);
                var muzzle = Offset(pivot, pose.Facing, outlet.Right, outlet.Forward, outlet.Height);
                if (e.Departure.MountFacing != pose.Facing || shot.Current != muzzle || e.SourcePosition != muzzle)
                    throw new InvalidOperationException("The interceptor did not leave the outlet at the mount's release angle.");
            }
            if (releaseTick == 0 || world.Tick - releaseTick is < 1 or > 2) continue;
            var interceptor = projectiles.Single(p => p.Id == projectileId);
            int course = AirMovement.Heading(interceptor.Current.X - interceptor.Previous.X, interceptor.Current.Y - interceptor.Previous.Y);
            if (world.Tick == releaseTick + 1)
            {
                if (Difference(course, launchHeading) > 2)
                    throw new InvalidOperationException("The interceptor corrected its course before clearing the mount.");
            }
            else
            {
                var incoming = projectiles.Single(p => p.Departure.Source == launcher);
                int bearing = AirMovement.Heading(incoming.Current.X - interceptor.Previous.X, incoming.Current.Y - interceptor.Previous.Y);
                if (Difference(course, launchHeading) <= 2 || Difference(course, bearing) >= Difference(launchHeading, bearing))
                    throw new InvalidOperationException("The interceptor did not start turning toward the moving missile.");
            }
        }
        if (preparation != mount.Weapon.WindupTicks || preparation < 2 || !intercepted)
            throw new InvalidOperationException($"Expected a staged turn followed by a successful interception. Preparation: {preparation}, intercepted: {intercepted}.");

        static int Difference(int from, int to) => Math.Abs(((to - from + 512) & 1023) - 512);

        static WorldPosition Offset(WorldPosition pivot, FacingDirection facing, int right, int forward, int height)
        {
            var direction = AirMovement.Direction(AirMovement.Heading(facing.X, facing.Y));
            return new(pivot.X + (direction.X * forward - direction.Y * right) / 65536,
                pivot.Y + (direction.Y * forward + direction.X * right) / 65536, pivot.Elevation + height);
        }
    }

    private static void FighterRadar()
    {
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        var interceptor = catalog.Units.Single(u => u.Id == "interceptor");
        var cruise = catalog.Units.Single(u => u.Id == "tomahawk").Weapon!;
        foreach (bool munition in new[] { false, true })
        {
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, FogMode = FogMode.Hidden },
                [new("interceptor", 280, ["idle", "move", "fire"], movable: true, flight: interceptor.Flight,
                        weapons: interceptor.Weapons, ammo: interceptor.Ammo, onAmmoDepleted: interceptor.OnAmmoDepleted, visionRadius: 1024),
                    new("radar", 150, sensors: new(detectors: [new("radar", "radar.air", 27000, SensorDisplay.Classified)])),
                    new("air-target", 250, flight: new(cruiseAltitude: 4500)),
                    new("launcher", 200, ["idle", "move", "fire"], weapon: cruise, visionRadius: 22000),
                    new("payload-target", 1000)], 46000, 38000, players: Players);
            var plane = world.AddInitialUnit(0, new(20500, 18000, 5120), 1);
            world.AddInitialUnit(1, new(19800, 15000), 1);
            if (munition)
            {
                var launcher = world.AddInitialUnit(3, new(20500, 6200), 2);
                var payload = world.AddInitialUnit(4, new(35000, 6200), 1);
                world.Step([new(1, 1, 1, CommandKind.Move, plane, new(20500, 7000)),
                    new(1, 2, 1, CommandKind.AttackTarget, launcher, TargetEntity: payload)]);
            }
            else world.AddInitialUnit(2, new(20500, 8500, 4500), 2);
            var frames = new FrameExchange();
            bool ordered = false, impact = false;
            long fired = 0;
            for (int tick = 0; tick < 100 && !impact; tick++)
            {
                WorldCommand[] commands = [];
                if (!ordered)
                {
                    frames.TryPublish(world);
                    using var frame = frames.AcquireLatest(1)!;
                    var targetClass = munition ? ContactClass.Munition : ContactClass.Aircraft;
                    var contact = frame.Contacts.ToArray().FirstOrDefault(p => p.Knowledge.Class == targetClass);
                    if (contact.Knowledge.Id != 0)
                    {
                        ordered = true;
                        commands = [new WorldCommand(world.Tick + 1, 1, 2, CommandKind.AttackContact, plane) { ContactId = contact.Knowledge.Id }];
                    }
                }
                world.Step(commands);
                foreach (var e in world.Events)
                {
                    if (e.Entity == plane && e.Kind == WorldEventKind.WeaponFired && e.TargetEntity == default) fired = e.Tick;
                    impact |= munition ? e.Kind == WorldEventKind.ProjectileIntercepted && e.Entity == plane :
                        e.Kind == WorldEventKind.Damaged && e.Entity.Value == 3;
                }
            }
            if (!ordered || fired == 0 || !impact)
                throw new InvalidOperationException($"Interceptor failed against {(munition ? "a missile" : "an aircraft")} on radar: order {ordered}, fire {fired}, impact {impact}.");
        }
    }
}
