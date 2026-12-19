using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class WeaponChecks
{
    private static UnitDefinition Armed(string id, WeaponDefinition weapon, bool moving = false, string? armor = null, bool movable = true) =>
        new(id, 1000, ["idle", "move", "fire", "repair", "missiles"], weapons: [new("main", weapon, weapon.Effect == WeaponEffect.Repair ? "repair" : "fire", moving)], armor: armor, movable: movable);
    private static EntityPose Pose(SimulationWorld world, uint id) => Poses(world).Single(p => p.Id.Value == id);
    private static WorldCommand Attack(SimulationWorld world, uint source = 1, uint target = 2) => new(world.Tick + 1, 0, 1, CommandKind.AttackTarget, new(source), TargetEntity: new(target));
    private static WeaponPose[] Mounts(SimulationWorld world) { var poses = new WeaponPose[world.WeaponCount]; world.CopyWeaponPoses(poses); return poses; }
    public static void Run(Action<string, Action> test)
    {
        test("Weapons: subunit cylinder validates, fingerprints and clips continuous sweeps", () =>
        {
            NavigationChecks.Reject<ArgumentOutOfRangeException>(() => BodyShape.Circle(0));
            NavigationChecks.Reject<ArgumentOutOfRangeException>(() => BodyShape.Cylinder(0, 1));
            NavigationChecks.Reject<ArgumentOutOfRangeException>(() => BodyShape.Cylinder(1, 0));
            NavigationChecks.Check(BodyShape.Circle(1).HalfWidth == 1, "Single-unit circle rejected.");
            static UnitCatalog Load(int h) => UnitCatalog.Load([new("unit", "tiny: {Health: {HP: 100}, Body: {RadiusSubunits: 640, HalfHeightSubunits: " + h + "}}")]);
            var catalog = Load(128);
            var shape = catalog.Units.Single().Body;
            NavigationChecks.Check(shape == BodyShape.Cylinder(640, 128) && shape.HalfWidth == 3 &&
                catalog.Summary.Fingerprint != Load(129).Summary.Fingerprint, "Precision lost on load or in fingerprint.");
            int Sweep(WorldPosition a, WorldPosition b) => BodyGeometry.HitCylinderFraction(a,b,shape);
            NavigationChecks.Check(Sweep(new(-5,0),new(5,0)) == 16384 && Sweep(new(0,0,-1),new(0,0,1)) == 16384 &&
                Sweep(default,default) == 0 && Sweep(new(-5,3),new(5,3)) > 65536 &&
                Sweep(new(-5,0,1),new(5,0,1)) > 65536 && Sweep(new(-5,0,-2),new(5,0,1)) < 65536 &&
                Sweep(new(-5,0,-6),new(5,0,1)) > 65536, "Incorrect radial or vertical bounds.");
            NavigationChecks.Check(BodyGeometry.HitCylinderFraction(new(-700001,1),new(700000,1),BodyShape.Cylinder(256,1)) <= 65536 &&
                BodyGeometry.HitCylinderFraction(new(-700001,1),new(700000,1),BodyShape.Cylinder(255,1)) > 65536,
                "A fast tangency between time samples was lost.");
        });
        test("Weapons: subunit cylinder hitscan and cannon respect radius and height", () =>
        {
            foreach (var projectile in new[] { ProjectileKind.Hitscan, ProjectileKind.Cannon })
            {
                int Fire(int lateral, int altitude)
                {
                    var weapon = new WeaponDefinition(8192,8192,25,100,0,projectile:projectile,
                        projectileSpeed:2048,spatialTrajectory:true);
                    using var w = new SimulationWorld([Armed("gun",weapon),
                        new("tiny",100,body:BodyShape.Cylinder(640,128))],16384,8192);
                    var gun = w.AddInitialUnit(0,new(1024,2048),1);
                    w.AddInitialUnit(1,new(4096,2048+lateral,altitude),2);
                    w.Step([new(1,0,1,CommandKind.ForceFire,gun,Position:new(7168,2048))]);
                    for (int i=0;i<5;i++) w.Step();
                    return Pose(w,2).Health;
                }
                NavigationChecks.Check(Fire(2,0)==75 && Fire(3,0)==100 && Fire(0,1)==100, $"False {projectile} contact.");
            }
        });
        test("Weapons: subunit cylinder crosses a shell between ticks", () =>
        {
            var weapon = new WeaponDefinition(8192, 8192, 25, 100, 0,
                projectile: ProjectileKind.Cannon, projectileSpeed: 2048, spatialTrajectory: true);
            using var world = SimulationWorld.CreateWithMechanics(new GameplayMechanics { SpatialMovement = true },
                [Armed("gun", weapon), new("tiny", 100, body: BodyShape.Cylinder(640, 128))],
                16384, 8192, speedPerTick: 128);
            var gun = world.AddInitialUnit(0, new(1024, 2048), 1);
            var ship = world.AddInitialUnit(1, new(2304, 2048, -64), 2);
            world.Step([new(1, 0, 1, CommandKind.ForceFire, gun, Position: new(7168, 2048))]);
            world.Step([new(2, 1, 1, CommandKind.Move, ship, Position: new(2304, 2048, 64))]);
            var moved = Pose(world, 2);
            NavigationChecks.Check(moved.Current.Elevation == 64 && moved.Health == 75,
                $"Missed crossing at mid-tick: {moved.Current} hp={moved.Health}.");
        });
        test("Weapons: uphill arc clears the slope at the muzzle", () =>
        {
            const int size = 1024, width = 12, depth = 8, rise = 312, crest = 6;
            var columns = Enumerable.Range(0, width * depth).Select(i => i % width).ToArray();
            var grid = new NavigationGrid(width, depth,
                surface: columns.Select(x => new SurfaceSample(x < crest ? x * rise + rise / 2 : crest * rise)),
                rises: columns.Select(x => new SurfaceRise(x < crest ? rise : 0, 0)));
            var start = new WorldPosition(3 * size + 256, 4 * size);
            start = start with { Elevation = grid.SurfaceElevationAt(start) };
            var aim = new WorldPosition(9 * size, start.Y, crest * rise);
            var weapon = new WeaponDefinition(8192, 8192, 10, 100, windupTicks: 0, projectile: ProjectileKind.Cannon,
                projectileSpeed: 320, trajectory: ProjectileTrajectory.Arc, trajectoryHeight: 4096);
            using var world = new SimulationWorld([new("howitzer", 100, ["idle", "fire"], weapon: weapon, body: BodyShape.Circle(850), movable: false)],
                width * size, depth * size, navigationGrid: grid);
            var gun = world.AddInitialUnit(0, start, 1);
            world.Step([new(1, 0, 1, CommandKind.ForceFire, gun, Position: aim)]);
            var fired = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.WeaponFired);
            NavigationChecks.Check(start.Elevation + 128 < grid.SurfaceElevationAt(fired.SourcePosition) &&
                fired.SourcePosition.Elevation >= grid.SurfaceElevationAt(fired.SourcePosition) + 128,
                "The fixture must put the uphill hull edge into the terrain before adding muzzle clearance.");
            WorldEvent? impact = null;
            while (impact is null && world.ProjectileCount > 0 && world.Tick < 90)
            {
                world.Step();
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.ProjectileImpact) impact = e;
            }
            NavigationChecks.Check(impact?.Position == fired.Position, "The uphill shot must clear its slope and reach the commanded point.");
        });
        test("Weapons: hitscan scatter samples each ray and can miss the ordered target", () =>
        {
            var weapon = new WeaponDefinition(8192, 8192, 5, 1000, windupTicks: 0, burst: 8, burstIntervalTicks: 1,
                scatterRadius: 1024);
            using var world = new SimulationWorld([Armed("rifle", weapon, movable: false), new("small-target", 100, body: BodyShape.Circle(32))],
                16384, 16384);
            var aim = new WorldPosition(8192, 8192);
            world.AddInitialUnit(0, new(2048, aim.Y), 1);
            var target = world.AddInitialUnit(1, aim, 2);
            var shots = new List<WorldEvent>();
            world.Step([Attack(world)]);
            for (int i = 0; i < weapon.Burst; i++)
            {
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.WeaponFired) shots.Add(e);
                world.Step();
            }
            int hitCount = shots.Count(e => e.Impact?.Entity == target);
            NavigationChecks.Check(shots.Count == weapon.Burst && shots.Select(e => e.Position).Distinct().Count() == weapon.Burst &&
                shots.All(e => MovementMath.DistanceSquared(e.Position, aim) <= 1024L * 1024) && hitCount < shots.Count &&
                Pose(world, target.Value).Health == 100 - hitCount * weapon.Damage,
                "Scatter must change each ray and apply damage only on contact.");
        });
        test("Weapons: impact contact survives a lethal shot and follows viewer visibility", () =>
        {
            var rifle = new WeaponDefinition(8192, 8192, 20, 100, windupTicks: 0);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [
                    new("gun", 100, ["idle", "move", "fire"], weapon: rifle, visionRadius: 8192, guardRadius: 0),
                    new("armor", 5, armor: "Mechanical"),
                    new("observer", 100, visionRadius: 1440)
                ], 8192, 8192, players: [new(1, "Gun"), new(2, "Armor"), new(3, "Observer")]);
            var gun = world.AddInitialUnit(0, new(1536, 2560), 1);
            var armor = world.AddInitialUnit(1, new(4096, 2560), 2);
            world.AddInitialUnit(2, new(1536, 1536), 3);
            var aim = new WorldPosition(6656, 2560);
            world.Step([new(1, 1, 1, CommandKind.ForceFire, gun, Position: aim)]);
            var fired = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == gun);
            NavigationChecks.Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.Destroyed && e.Entity == armor) &&
                fired.Position == aim && fired.TargetEntity == default &&
                fired.Impact is { Entity: var hit, UnitType: 1, Airborne: false } contact &&
                hit == armor && contact.Position.X < aim.X, "The shot lost its actual contact or overwrote the aim point.");
            NavigationChecks.Check(fired.ForViewer(1)?.Impact == fired.Impact && fired.ForViewer(3) is { Impact: null },
                "A viewer seeing only the shooter received the hidden contact, or the attacker lost the lethal hit.");
            var destroyed = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.Destroyed);
            NavigationChecks.Check(destroyed.Destruction?.Hit is { Damage: 20, Direct: true, Projectile: ProjectileKind.Hitscan } result &&
                result.Contact == fired.Impact!.Value.Position && destroyed.ForViewer(3) is null,
                "The visible death should identify the lethal hit and its unclamped damage without exposing it through the fog.");
        });

        test("Weapons: destruction uses the strongest contribution in the lethal tick", () =>
        {
            var light = new WeaponDefinition(8192, 8192, 12, 100, windupTicks: 0);
            var heavy = new WeaponDefinition(8192, 8192, 22, 100, windupTicks: 0);
            using var world = new SimulationWorld([Armed("light", light), Armed("heavy", heavy), new("target", 26)], 16384, 16384);
            world.AddInitialUnit(0, new(2450, 3820), 1);
            world.AddInitialUnit(1, new(3000, 6400), 1);
            var victim = world.AddInitialUnit(2, new(6144, 5120), 2);
            world.Step([Attack(world, 1, 3) with { Sequence = 1 }, Attack(world, 2, 3) with { Sequence = 2 }]);
            var loss = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.Destroyed && e.Entity == victim);
            NavigationChecks.Check(loss.Destruction?.Hit is { Damage: 22, Direct: true, Direction: { X: 1, Y: -1 } } &&
                world.Events.ToArray().Any(e => e.Kind == WorldEventKind.Damaged && e.Entity == victim && e.Owner == 2 && e.Position == loss.Position && e.Amount == 26),
                "The strongest hit should survive aggregation independently of damage capped by remaining health.");
        });

        test("Weapons: projectile impact captures the terrain at its actual contact", () =>
        {
            var terrain = new byte[64];
            var aim = new WorldPosition(5632, 2560);
            terrain[2 * 8 + 5] = 1;
            var grid = new NavigationGrid(8, 8, terrain: terrain);
            var cannon = new WeaponDefinition(8192, 8192, 20, 100, windupTicks: 0, projectile: ProjectileKind.Cannon,
                projectileSpeed: 512, trajectory: ProjectileTrajectory.Arc, trajectoryHeight: 1024);
            var unit = new UnitDefinition("gun", 100, ["idle", "move", "fire"],
                locomotor: new("test", [TerrainRule.Ground, TerrainRule.Blocked]), weapon: cannon, movable: false);
            using var world = new SimulationWorld([unit], 8192, 8192, navigationGrid: grid);
            var gun = world.AddInitialUnit(0, new(1536, 2560), 1);
            world.Step([new(1, 0, 1, CommandKind.ForceFire, gun, Position: aim)]);
            WorldEvent? impact = null;
            while (impact is null && world.Tick < 60)
            {
                world.Step();
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.ProjectileImpact) impact = e;
            }
            NavigationChecks.Check(impact is { Impact: { Terrain: 1, UnitType: null, Airborne: false } contact } &&
                contact.Position.X == aim.X && contact.Position.Y == aim.Y && contact.Position == impact.Value.Position,
                $"The projectile did not publish the ground type at its contact: {impact}.");
        });

        test("Weapons: per-shot outlets rotate within a burst and across reloads", () =>
        {
            var weapon = new WeaponDefinition(8192, 8192, 1, 8, 0, burst: 3, burstIntervalTicks: 2);
            WeaponOutlet[] outlets = [new(-128, 384, 96, "left"), new(128, 384, 96, "right")];
            var shooter = new UnitDefinition("shooter", 100, ["idle", "move", "left", "right"],
                weapons: [new("main", weapon, "left", Outlets: outlets, OutletPivot: new(64, 512, 256))], movable: false);
            using var world = new SimulationWorld([shooter, new("target", 100)], 16384, 8192);
            var origin = new WorldPosition(2048, 4096);
            world.AddInitialUnit(0, origin, 1);
            world.AddInitialUnit(1, new(6144, 4096), 2);
            var shots = new List<WorldEvent>();
            world.Step([Attack(world)]);
            while (shots.Count < 6 && world.Tick < 50)
            {
                foreach (var shot in world.Events)
                    if (shot.Kind == WorldEventKind.WeaponFired) shots.Add(shot);
                world.Step();
            }
            NavigationChecks.Check(shots.Count == 6 && shots[3].Tick - shots[2].Tick == weapon.CooldownTicks,
                "The shooter did not complete two bursts.");
            for (int i = 0; i < shots.Count; i++)
            {
                var outlet = outlets[i % outlets.Length];
                // The hull stays north. The barrels turn east around the fixed bow pivot.
                var expected = new WorldPosition(origin.X + 64 + outlet.Forward, origin.Y - 512 + outlet.Right, 256 + outlet.Height);
                NavigationChecks.Check(shots[i].SourcePosition == expected &&
                    shots[i].Animation == shooter.AnimationIndex(outlet.Animation!), "Per-shot outlet order or rotation changed.");
            }
        });

        test("Weapons: MinRange blocks targets inside the minimum and allows the exact boundary", () =>
        {
            const int origin = 2048, minimum = 2048;
            var weapon = new WeaponDefinition(4096, 4096, 25, 100, 2, minRange: minimum);
            int boundary = origin + minimum + 2 * BodyShape.Default.HalfWidth;
            foreach (bool explicitAttack in new[] { false, true })
            {
                using var world = new SimulationWorld([Armed("gun", weapon, movable: !explicitAttack), new("target", 100)], 16384, 8192);
                world.AddInitialUnit(0, new(origin, 4096), 1);
                var target = world.AddInitialUnit(1, new(boundary - 1, 4096), 2);
                world.Step(explicitAttack ? [Attack(world)] : []);
                for (int tick = 0; tick < 4; tick++) world.Step();
                NavigationChecks.Check(Pose(world, 2).Health == 100 && Pose(world, 1).Current.X == origin &&
                    Mounts(world)[0].WindupEndTick == 0, "A target in the dead zone started a windup or made the gun approach.");
                world.Step([new(6, 0, 2, CommandKind.Move, target, new(boundary, 4096))]);
                for (int tick = 0; tick < 8; tick++) world.Step();
                NavigationChecks.Check(Pose(world, 2).Health == 75, "The weapon should fire at exactly MinRange.");
            }
        });
        test("Weapons: an attack order withdraws from MinRange and Hold Position cancels the withdrawal", () =>
        {
            const int minimum = 3072;
            var weapon = new WeaponDefinition(6144, 6144, 25, 1000, 0, projectile: ProjectileKind.Cannon,
                trajectory: ProjectileTrajectory.Arc, minRange: minimum);
            var start = new WorldPosition(5632, 4608);
            var enemy = start with { X = start.X + 1024 };
            SimulationWorld Create(NavigationGrid? grid = null)
            {
                var world = new SimulationWorld([Armed("artillery", weapon), new("target", 100)],
                    16384, 10240, navigationGrid: grid);
                world.AddInitialUnit(0, start, 1);
                world.AddInitialUnit(1, enemy, 2);
                return world;
            }

            foreach (var grid in new NavigationGrid?[] { null, new(16, 10, [new(4, 3), new(4, 4), new(4, 5)]) })
            {
                using var world = Create(grid);
                world.Step([Attack(world)]);
                using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(grid));
                for (int tick = 0; tick < 200 && Pose(world, 2).Health == 100; tick++)
                {
                    world.Step();
                    restored.Step();
                    NavigationChecks.Check(world.Report() == restored.Report(), "Restoring the retreat changed the next tick.");
                }
                var position = Pose(world, 1).Current;
                long dx = position.X - enemy.X, dy = position.Y - enemy.Y;
                long edge = minimum + 2L * BodyShape.Default.HalfWidth;
                NavigationChecks.Check(Pose(world, 2).Health == 75 && dx * dx + dy * dy >= edge * edge,
                    "The artillery should move to a reachable firing position and fire.");
            }

            var blocked = from y in Enumerable.Range(0, 10) from x in Enumerable.Range(0, 16)
                where y != 4 || x is not (5 or 6)
                select new GridCell(x, y);
            using var trapped = Create(new(16, 10, blocked));
            trapped.Step([Attack(trapped)]);
            for (int tick = 0; tick < 16; tick++) trapped.Step();
            NavigationChecks.Check(Pose(trapped, 1).Current == start && Pose(trapped, 2).Health == 100,
                "There was no reachable firing position in the enclosure.");

            using var held = Create();
            held.Step([new(1, 0, 1, CommandKind.HoldPosition, new(1))]);
            for (int tick = 0; tick < 12; tick++) held.Step();
            NavigationChecks.Check(Pose(held, 1).Current == start && Pose(held, 2).Health == 100, "Hold Position caused a withdrawal.");
            held.Step([Attack(held)]);
            var stopped = Pose(held, 1).Current;
            NavigationChecks.Check(stopped != start, "Attack should start the withdrawal.");
            held.Step([new(held.Tick + 1, 0, 2, CommandKind.HoldPosition, new(1))]);
            for (int tick = 0; tick < 25; tick++) held.Step();
            NavigationChecks.Check(Pose(held, 1).Current == stopped && Pose(held, 2).Health == 100,
                "Hold Position should cancel a withdrawal in progress.");
        });
        test("Weapons: MinRange applies to manual ground-target abilities", () =>
        {
            const int minimum = 2048;
            var weapon = new WeaponDefinition(4096, 4096, 25, 100, 0, projectile: ProjectileKind.Cannon,
                splashRadius: 512, trajectory: ProjectileTrajectory.Arc, minRange: minimum);
            foreach (bool atBoundary in new[] { false, true })
            {
                var gun = new UnitDefinition("gun", 100, ["idle", "move", "fire"], weapon: weapon,
                    body: BodyShape.None, abilities: [new("bombard", "main", GroundTarget: true)]);
                using var world = new SimulationWorld([gun], 16384, 8192);
                var start = new WorldPosition(4096, 4096);
                var entity = world.AddInitialUnit(0, start, 1);
                var aim = start with { X = start.X + minimum - (atBoundary ? 0 : 1) };
                world.Step([new(1, 0, 1, CommandKind.UseAbility, entity, aim, Action: "bombard")]);
                for (int tick = 0; tick < 4; tick++) world.Step();
                NavigationChecks.Check(world.ProjectileCount == (atBoundary ? 1 : 0) && Pose(world, 1).Current == start,
                    "The ground-target ability should honor the minimum firing distance.");
            }
        });
        test("Weapons: YAML armor defaults to full damage and explicit zero prevents attack", () =>
        {
            var armor = ArmorCatalog.Load([new("armor.yaml", "Types: [Ceramic, Light, Mechanical, Reinforced]\nDefault: Light")]);
            UnitCatalog Load(string versus) => UnitCatalog.Load([new("units.yaml", """
                shooter:
                  Health: {HP: 100}
                  Presentation: {Model: shooter, Animations: [idle, move, fire]}
                  Armaments: {Mounts: {main: {Weapon: rifle}}}
                ceramic: {Health: {HP: 100, Armor: Ceramic}}
                light: {Health: {HP: 100}}
                mechanical: {Health: {HP: 100, Armor: Mechanical}}
                reinforced: {Health: {HP: 100, Armor: Reinforced}}
                """)], weapons: WeaponCatalog.Load([new("weapons.yaml", $$"""
                ^base:
                  Weapon: {MinRange: 512, Damage: 80, ReloadTicks: 100, WindupTicks: 0, Versus: {Mechanical: 10} }
                rifle:
                  Inherits: ^base
                  Weapon: {Versus: { {{versus}} } }
                """)], armor), armor: armor);
            var catalog = Load("Ceramic: 35, Reinforced: 0");
            NavigationChecks.Check(catalog.Summary == Load("Light: 100, Reinforced: 0, Ceramic: 35").Summary &&
                catalog.Summary != Load("Ceramic: 35, Reinforced: 100").Summary, "Armor modifiers are missing or order-dependent in the fingerprint.");
            NavigationChecks.Reject<ArgumentException>(() => new WeaponDefinition(2048, 4096, 10, 10, minRange: 2049));
            NavigationChecks.Reject<ArgumentException>(() => new WeaponDefinition(2048, 4096, 10, 10, minRange: -1));
            foreach (var (id, health) in new[] { ("ceramic", 72), ("light", 20), ("mechanical", 92), ("reinforced", 100) })
            {
                var shooter = catalog.Units.Single(u => u.Id == "shooter");
                var target = catalog.Units.Single(u => u.Id == id);
                using var world = new SimulationWorld([shooter, target], 8192, 8192);
                world.AddInitialUnit(0, new(2048, 4096), 1);
                world.AddInitialUnit(1, new(4096, 4096), 2);
                world.Step([Attack(world)]);
                NavigationChecks.Check(Pose(world, 2).Health == health && (health == 100
                    ? world.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder)
                    : world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired)), "Wrong damage or target eligibility: " + id);
            }
        });
        foreach (var trajectory in new[] { ProjectileTrajectory.Planar, ProjectileTrajectory.Direct, ProjectileTrajectory.Ballistic })
        test($"Weapons: {trajectory} scatter and salvo fan keep their sampled destinations through snapshot and target removal", () =>
        {
            const int radius = 680;
            var weapon = new WeaponDefinition(16000, 16000, 25, 1000, 0, projectile: ProjectileKind.Missile,
                projectileSpeed: 440, burst: 4, burstIntervalTicks: 2, trajectory: trajectory,
                homing: false, scatterRadius: radius, launchFan: 500);
            var target = new WorldPosition(12288, 8192);
            SimulationWorld Create()
            {
                var world = new SimulationWorld([Armed("salvo", weapon, movable: false), new("target", 100)], 16384, 16384);
                world.AddInitialUnit(0, new(2048, 8192), 1);
                world.AddInitialUnit(1, target, 2);
                return world;
            }
            using var world = Create();
            var points = new List<WorldPosition>();
            var lanes = new List<int>();
            var impacts = new List<WorldPosition>();
            var shots = new ProjectilePose[4];
            world.Step([Attack(world)]);
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            for (int tick = 1; tick <= 90; tick++)
            {
                foreach (var e in world.Events)
                {
                    if (e.Kind == WorldEventKind.WeaponFired) points.Add(e.Position);
                    if (e.Kind == WorldEventKind.ProjectileImpact) impacts.Add(e.Position);
                }
                if (tick is 2 or 4 or 6 or 8)
                {
                    world.CopyProjectilePoses(shots);
                    var shot = shots[world.ProjectileCount - 1];
                    lanes.Add(shot.Current.Y - shot.Previous.Y);
                }
                WorldCommand[] commands = tick == 8 ? [new(9, 0, 2, CommandKind.Remove, new(2))] : [];
                world.Step(commands); restored.Step(commands);
                NavigationChecks.Check(world.Report() == restored.Report(), "The salvo diverged after recovery.");
            }
            NavigationChecks.Check(lanes.Count == 4 && lanes.Zip(lanes.Skip(1)).All(pair => pair.First < pair.Second) &&
                lanes[0] < 0 && lanes[^1] > 0, "The first flight steps did not form a fan.");
            NavigationChecks.Check(points.Distinct().Count() == 4 && points.All(p =>
                (p.X - target.X) * (p.X - target.X) + (p.Y - target.Y) * (p.Y - target.Y) <= radius * radius),
                "The salvo did not select four distinct points inside the spread disk.");
            NavigationChecks.Check(impacts.Count == 4 && impacts.ToHashSet().SetEquals(points),
                "A missile stopped following its original sampled point after the target was removed.");
        });
        test("Weapons: direct guided missiles can combine vertical launch scatter and salvo fan", () =>
        {
            var weapon = WeaponCatalog.Load([new("direct launch",
                "salvo: {Weapon: {Projectile: Missile, Trajectory: Direct, Range: 8192, VerticalLaunchTicks: 3, ScatterRadius: 400, LaunchFan: 650, Burst: 2, WindupTicks: 0}}")]).Weapons["salvo"];
            SimulationWorld Create()
            {
                var world = new SimulationWorld([Armed("launcher", weapon, movable: false), new("target", 100)], 16384, 16384);
                world.AddInitialUnit(0, new(2048, 8192), 1);
                world.AddInitialUnit(1, new(8192, 8192), 2);
                return world;
            }
            using var world = Create();
            world.Step([Attack(world)]);
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            var samples = new ProjectilePose[2];
            world.CopyProjectilePoses(samples);
            var origin = samples[0].Current;
            int first = 0, second = 0;
            for (int tick = 2; tick <= 7; tick++)
            {
                world.Step(); restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report(), "The direct launcher diverged after recovery.");
                world.CopyProjectilePoses(samples);
                if (tick <= 4)
                    NavigationChecks.Check(samples[0].Current.X == origin.X && samples[0].Current.Y == origin.Y &&
                        samples[0].Current.Elevation > samples[0].Previous.Elevation, "A vertical stage moved sideways or failed to climb.");
                if (tick == 5) first = samples[0].Current.Y - samples[0].Previous.Y;
                if (tick == 7) second = samples[1].Current.Y - samples[1].Previous.Y;
            }
            NavigationChecks.Check(first < 0 && second > 0, "The direct guided missiles must fan out after leaving the launcher.");
        });
        test("Weapons: Trajectory chooses direct or planar flight and supports legacy YAML", () =>
        {
            WeaponDefinition Load(string fields) => WeaponCatalog.Load([new("test weapon", $"test: {{Weapon: {{{fields}}}}}")]).Weapons["test"];
            NavigationChecks.Check(Load("Trajectory: Direct").Trajectory == ProjectileTrajectory.Direct &&
                State(Load("Trajectory: Direct")).SequenceEqual(State(Load("SpatialTrajectory: true"))) &&
                State(Load("Trajectory: Planar")).SequenceEqual(State(Load("SpatialTrajectory: false"))) &&
                Load("").Trajectory == ProjectileTrajectory.Planar, "Trajectory did not normalize to the existing weapon modes.");
            NavigationChecks.Reject<ContentException>(() => Load("Trajectory: Direct, SpatialTrajectory: false"));
            NavigationChecks.Reject<ContentException>(() => Load("Trajectory: Arc"));
            var ballistic = Load("Projectile: Missile, Trajectory: Ballistic, TrajectoryHeight: 3072, Homing: false");
            NavigationChecks.Check(ballistic.TrajectoryHeight == 3072 && !ballistic.Homing && ballistic.SpatialTrajectory,
                "Curved trajectory settings did not survive YAML.");
            NavigationChecks.Reject<ContentException>(() => Load("Projectile: Cannon, Trajectory: Cruise, Homing: true"));

            static byte[] State(WeaponDefinition weapon)
            {
                using var bytes = new MemoryStream();
                using var writer = new BinaryWriter(bytes);
                weapon.WriteState(writer);
                return bytes.ToArray();
            }
        });
        test("Weapons: long-range artillery acquires and hits at the configured range", () =>
        {
            const int range = 80 * WorldPosition.UnitsPerCell;
            WeaponDefinition Load(int distance, string limits = "") => WeaponCatalog.Load([new("long range", $$"""
                howitzer:
                  Weapon: {Projectile: Cannon, Trajectory: Arc, Range: {{distance}}, Speed: 2048, Damage: 25, ReloadTicks: 300, WindupTicks: 0{{limits}} }
                """)]).Weapons["howitzer"];
            var weapon = Load(range);
            NavigationChecks.Check(weapon.AcquireRange == range && weapon.TravelLimit == 2 * range &&
                Load(4096).TravelLimit == 16384 && Load(4096).AcquireRange == 8192,
                "Long-range defaults should expand while existing default values stay compatible.");
            NavigationChecks.Reject<ContentException>(() => Load(WeaponDefinition.MaximumRange + 1));
            NavigationChecks.Reject<ContentException>(() => Load(range, $", AcquireRange: {range - 1}"));
            NavigationChecks.Reject<ContentException>(() => Load(range, $", TravelLimit: {range - 1}"));
            NavigationChecks.Check(Load(WeaponDefinition.MaximumRange).TravelLimit == WeaponDefinition.MaximumTravelLimit,
                "The world-scale range limit must have a valid default travel budget.");

            using var world = new SimulationWorld([Armed("howitzer", weapon, movable: false), new("target", 100)], 128 * 1024, 8192);
            const int originX = 2048;
            world.AddInitialUnit(0, new(originX, 4096), 1);
            int targetX = originX + range + 2 * BodyShape.Default.HalfWidth;
            world.AddInitialUnit(1, new(targetX + 1, 4096), 2);
            for (int tick = 0; tick < 8; tick++) world.Step();
            NavigationChecks.Check(world.ProjectileCount == 0, "A target beyond the configured range should not be acquired.");
            world.Step([new(world.Tick + 1, 0, 2, CommandKind.Move, new(2), new(targetX, 4096))]);
            bool hit = false;
            for (int tick = 0; tick < 90; tick++)
            {
                world.Step();
                hit |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.ProjectileImpact && e.TargetEntity == new EntityId(2));
            }
            NavigationChecks.Check(hit && Pose(world, 2).Health == 75, "Artillery should acquire a target at its configured range and have enough travel for the arc.");
        });
        test("Weapons: flight profiles have different apexes, hit targets and survive snapshot restore", () =>
        {
            long arcApex = Sample(ProjectileTrajectory.Arc).ApexTick;
            var ballistic = Sample(ProjectileTrajectory.Ballistic);
            var cruise = Sample(ProjectileTrajectory.Cruise);
            NavigationChecks.Check(ballistic.ApexTick < arcApex && cruise.ShelfTicks >= 5,
                $"Unexpected profiles: arc apex {arcApex}, ballistic apex {ballistic}, cruise shelf {cruise}.");

            static (long ApexTick, int ShelfTicks) Sample(ProjectileTrajectory trajectory)
            {
                const int height = 2048;
                var weapon = new WeaponDefinition(8192, 8192, 25, 1000, 0, projectile: ProjectileKind.Missile,
                    projectileSpeed: 256, trajectory: trajectory, trajectoryHeight: height, homing: false);
                SimulationWorld Create()
                {
                    var world = new SimulationWorld([Armed("shooter", weapon, movable: false), new("target", 100)], 16384, 16384);
                    world.AddInitialUnit(0, new(2048, 4096), 1);
                    world.AddInitialUnit(1, new(8192, 4096), 2);
                    return world;
                }
                using var world = Create();
                world.Step([Attack(world)]);
                var poses = new ProjectilePose[1];
                SimulationWorld? restored = null;
                int peak = 0, shelf = 0;
                long apex = 0;
                try
                {
                    while (world.ProjectileCount > 0 && world.Tick < 80)
                    {
                        world.CopyProjectilePoses(poses);
                        int z = poses[0].Current.Elevation;
                        if (z > peak) { peak = z; apex = world.Tick; }
                        if (z == height + 128) shelf++;
                        if (world.Tick == 6) restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                        world.Step();
                        if (restored is not null)
                        {
                            restored.Step();
                            NavigationChecks.Check(restored.Report() == world.Report(), "Curved flight diverged after snapshot restore.");
                        }
                    }
                }
                finally { restored?.Dispose(); }
                NavigationChecks.Check(peak >= 2000 && Pose(world, 2).Health == 75 && world.ProjectileCount == 0,
                    $"{trajectory} did not climb and hit its target.");
                return (apex, shelf);
            }
        });
        test("Weapons: a curved shot can clear terrain or impact the wall during the same flight profile", () =>
        {
            CheckHeight(4096, hitsTarget: true);
            CheckHeight(512, hitsTarget: false);
            CheckHeight(1700, hitsTarget: true, slope: true, y: 4224);
            CheckHeight(1700, hitsTarget: false, slope: true, y: 4992);

            static void CheckHeight(int height, bool hitsTarget, bool slope = false, int y = 4096)
            {
                var grid = new NavigationGrid(16, 8,
                    surface: Enumerable.Range(0, 128).Select(i => new SurfaceSample(i % 16 == 5 ? slope ? 2048 : 3072 : 0)),
                    rises: slope ? Enumerable.Range(0, 128).Select(i => i % 16 == 5 ? new SurfaceRise(0, 3072) : default) : null);
                var weapon = new WeaponDefinition(8192, 8192, 25, 1000, 0, projectile: ProjectileKind.Cannon,
                    projectileSpeed: 256, trajectory: ProjectileTrajectory.Arc, trajectoryHeight: height);
                using var world = new SimulationWorld([Armed("howitzer", weapon, movable: false), new("target", 100)], 16384, 8192,
                    navigationGrid: grid);
                world.AddInitialUnit(0, new(2048, y), 1);
                world.AddInitialUnit(1, new(8192, y), 2);
                world.Step([Attack(world)]);
                WorldEvent? impact = null;
                while (world.ProjectileCount > 0 && world.Tick < 90)
                {
                    world.Step();
                    foreach (var e in world.Events) if (e.Kind == WorldEventKind.ProjectileImpact) impact = e;
                }
                NavigationChecks.Check(impact.HasValue && (hitsTarget
                    ? impact.Value.TargetEntity == new EntityId(2) && Pose(world, 2).Health == 75
                    : impact.Value.TargetEntity == default && Math.Abs(impact.Value.Position.X - 5120) <= 1 && Pose(world, 2).Health == 100),
                    $"Unexpected curved projectile impact at height {height}, slope={slope}, y={y}: {impact}.");
            }
        });
        test("Weapons: guided ballistic and cruise missiles follow a moving target, unguided rounds keep their point", () =>
        {
            foreach (var trajectory in new[] { ProjectileTrajectory.Ballistic, ProjectileTrajectory.Cruise })
            {
                NavigationChecks.Check(Fire(trajectory, true) == 75 && Fire(trajectory, false) == 100,
                    $"{trajectory} did not distinguish guided from fixed aim.");
            }

            static int Fire(ProjectileTrajectory trajectory, bool homing)
            {
                var weapon = new WeaponDefinition(8192, 8192, 25, 1000, 0, projectile: ProjectileKind.Missile,
                    projectileSpeed: 256, travelLimit: 24000, trajectory: trajectory, homing: homing);
                using var world = new SimulationWorld([Armed("launcher", weapon, movable: false), new("target", 100)], 16384, 16384);
                world.AddInitialUnit(0, new(2048, 4096), 1);
                world.AddInitialUnit(1, new(8192, 4096), 2);
                world.Step([Attack(world)]);
                world.Step([new(2, 0, 2, CommandKind.Move, new(2), new(8192, 7168))]);
                while (world.ProjectileCount > 0 && world.Tick < 110) world.Step();
                return Pose(world, 2).Health;
            }
        });
        test("Weapons: slow spatial projectiles advance within their budget and hit diagonal targets", () =>
        {
            foreach (var offset in new WorldPosition[] { new(1, 1, 1), new(256, 256, 256), new(-256, -256, 256) })
            {
                var weapon = new WeaponDefinition(4096, 4096, 10, 1000000, 0, projectile: ProjectileKind.Cannon,
                    projectileSpeed: 1, spatialTrajectory: true);
                using var world = new SimulationWorld([
                    new("shooter", 100, ["idle", "move", "fire"], body: BodyShape.None, weapon: weapon),
                    new("target", 100, body: BodyShape.None)], 16384, 16384);
                var start = new WorldPosition(2048, 2048);
                var shooter = world.AddInitialUnit(0, start, 1);
                var target = world.AddInitialUnit(1, new(start.X + offset.X, start.Y + offset.Y, offset.Elevation), 2);
                world.Step([new(1, 0, 1, CommandKind.AttackTarget, shooter, TargetEntity: target)]);
                var shots = new ProjectilePose[1];
                var previous = start;
                bool hit = false;
                for (int i = 0; i < 800 && !hit; i++)
                {
                    world.Step();
                    WorldPosition current;
                    if (world.ProjectileCount != 0)
                    {
                        world.CopyProjectilePoses(shots);
                        current = shots[0].Current;
                        NavigationChecks.Check(current != previous, "A spatial projectile spent fuel without moving");
                    }
                    else
                    {
                        var impact = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.ProjectileImpact);
                        current = impact.Position;
                        hit = impact.TargetEntity == target;
                    }
                    long x = (long)current.X - previous.X, y = (long)current.Y - previous.Y, z = (long)current.Elevation - previous.Elevation;
                    NavigationChecks.Check(x * x + y * y + z * z <= 1, "Rounding moved a spatial projectile beyond its one-unit budget");
                    previous = current;
                }
                NavigationChecks.Check(hit && Pose(world, target.Value).Health == 90, "A slow spatial projectile failed to reach its diagonal target");
            }
        });

        test("Weapons: named YAML mounts validate references and canonical gameplay fingerprints", () =>
        {
            var catalog = LocomotionChecks.Units();
            NavigationChecks.Check(catalog.Units.Single(u => u.Id == "tank").Weapons.Count == 2 && catalog.Units.Single(u => u.Id == "engineer").Weapon!.Effect == WeaponEffect.Repair, "Missing sample mounts");
            var weapons = LocomotionChecks.Weapons();
            var fixture = LocomotionChecks.Fixture("weapons.yaml");
            var altered = WeaponCatalog.Load([fixture with { Text = fixture.Text.Replace("Burst: 3", "Burst: 4", StringComparison.Ordinal) }]);
            NavigationChecks.Check(catalog.Summary != LocomotionChecks.Units(weapons: altered).Summary, "Burst excluded from fingerprint");
            NavigationChecks.Reject<ContentException>(() => UnitCatalog.Load([new("u", "u: {Health: {HP: 1}, Armaments: {Mounts: {a: {Weapon: absent}}}}")], weapons: weapons));
            NavigationChecks.Reject<ContentException>(() => WeaponCatalog.Load([new("w", "w: {Weapon: {Burst: 0}}") ]));
            NavigationChecks.Reject<ContentException>(() => WeaponCatalog.Load([new("w", "w: {Weapon: {Effect: Repair, Projectile: Missile}}") ]));
            NavigationChecks.Reject<ArgumentException>(() => Armed("bad", new(2048, 2048, 10, 2), armor: ""));
        });
        test("Weapons: factory repairs automatically beyond engineer range", () =>
        {
            var catalog = UnitCatalog.Load([LocomotionChecks.Fixture("repair.yaml")], weapons: LocomotionChecks.Weapons());
            var factory = catalog.Units.Single(u => u.Id == "factory");
            var engineer = catalog.Units.Single(u => u.Id == "engineer");
            NavigationChecks.Check(factory.Weapon!.Range > engineer.Weapon!.Range &&
                engineer.Abilities.Single(a => a.Id == "repair").AutoCast, "Repair fixture must have distinct ranges");

            var enemy = Armed("enemy", new(8192, 8192, 60, 1000, 0));
            var target = new UnitDefinition("vehicle", 100, armor: "Mechanical");
            using var world = new SimulationWorld([factory, enemy, target], 24000, 16000);
            world.AddInitialUnit(0, new(7680, 8192), 1);
            world.AddInitialUnit(2, new(1536, 8192), 1);
            world.AddInitialUnit(1, new(1536, 12288), 2);
            world.Step([Attack(world, 3, 2)]);
            NavigationChecks.Check(Pose(world, 2).Health == 40, "The enemy should damage the vehicle before it gets repaired");
            for (int tick = 0; tick < 16; tick++) world.Step();
            NavigationChecks.Check(Pose(world, 2).Health > 40 && Mounts(world).Single(p => p.Entity.Value == 1).AutoCast,
                "Factory should repair an ally 3.5 cells beyond its footprint without an order");
        });
        test("Weapons: burst intervals and reload survive interruption without replenishing shots", () =>
        {
            var weapon = new WeaponDefinition(4096, 4096, 1, 10, 0, burst: 3, burstIntervalTicks: 2);
            using var world = new SimulationWorld([Armed("u", weapon), new("target", 1000)], 16384, 16384);
            world.AddInitialUnit(0, new(2048, 2048), 1); world.AddInitialUnit(1, new(4096, 2048), 2);
            var fired = new List<long>();
            for (int t = 1; t <= 16; t++)
            {
                world.Step(t == 1 ? [Attack(world)] : []);
                foreach (var e in world.Events) if (e.Kind == WorldEventKind.WeaponFired) fired.Add(e.Tick);
            }
            NavigationChecks.Check(fired.SequenceEqual(new long[] {1, 3, 5, 15}), "Burst/reload cadence differs: " + string.Join(',', fired));
            var before = Mounts(world)[0];
            world.Step([new(17, 0, 1, CommandKind.Move, new(1), new(8192, 2048))]);
            NavigationChecks.Check(Mounts(world)[0].BurstRemaining == before.BurstRemaining && Mounts(world)[0].ReadyTick == before.ReadyTick, "Move replenished burst or reset reload");
        });
        test("Weapons: cannon is delayed and a moving target can dodge the fixed impact point", () =>
        {
            var cannon = new WeaponDefinition(8192, 8192, 40, 100, 0, projectile: ProjectileKind.Cannon, projectileSpeed: 256);
            SimulationWorld Create() { var w = new SimulationWorld([Armed("gun", cannon), new("target", 100)], 16384, 16384); w.AddInitialUnit(0, new(2048, 4096), 1); w.AddInitialUnit(1, new(7168, 4096), 2); return w; }
            using var still = Create(); still.Step([Attack(still)]); NavigationChecks.Check(Pose(still, 2).Health == 100 && still.ProjectileCount == 1, "Cannon became hitscan");
            for (int t = 0; t < 25; t++) still.Step(); NavigationChecks.Check(Pose(still, 2).Health == 60, "Stationary target escaped cannon");
            using var dodge = Create(); dodge.Step([Attack(dodge)]); dodge.Step([new(2, 0, 1, CommandKind.Move, new(2), new(7168, 12000))]);
            for (int t = 0; t < 25; t++) dodge.Step(); NavigationChecks.Check(Pose(dodge, 2).Health == 100 && dodge.ProjectileCount == 0, "Cannon followed target or guaranteed damage");
        });
        test("Weapons: fast cannon collision chooses the first intercepted body instead of the ordered target", () =>
        {
            using var world = new SimulationWorld([Armed("gun", new(8192, 8192, 20, 100, 0, projectile: ProjectileKind.Cannon, projectileSpeed: 4096)), new("body", 100)], 16384, 8192);
            world.AddInitialUnit(0, new(1024, 2048), 1); world.AddInitialUnit(1, new(7168, 2048), 2); world.AddInitialUnit(1, new(3072, 2048), 2);
            world.Step([Attack(world)]); world.Step();
            NavigationChecks.Check(Pose(world, 3).Health == 80 && Pose(world, 2).Health == 100, "Fast shot tunneled or damaged its target by ID");
        });
        test("Weapons: swept collision detects a crossing target and static edits stop a shot", () =>
        {
            var gun = Armed("gun", new(8192, 8192, 20, 1000, 0, projectile: ProjectileKind.Cannon, projectileSpeed: 4096));
            using var world = new SimulationWorld([gun, new("body", 100)], 16384, 8192, speedPerTick: 4096);
            world.AddInitialUnit(0, new(1024, 4096), 1); world.AddInitialUnit(1, new(9000, 4096), 2); world.AddInitialUnit(1, new(3072, 2048), 2);
            world.Step([Attack(world)]); world.Step([new(2, 0, 1, CommandKind.Move, new(3), new(3072, 6144))]);
            NavigationChecks.Check(Pose(world, 3).Health == 80 && Pose(world, 2).Health == 100, "Relative swept collision missed a crossing body");
            using var blocked = new SimulationWorld([gun, new("body", 100)], 16384, 8192, navigationGrid: new(16, 8));
            blocked.AddInitialUnit(0, new(1024, 2048), 1); blocked.AddInitialUnit(1, new(7168, 2048), 2); blocked.Step([Attack(blocked)]);
            blocked.Step([new(2, 0, 1, CommandKind.BlockCell, Position: new(3072, 2048))]);
            NavigationChecks.Check(blocked.ProjectileCount == 0 && Pose(blocked, 2).Health == 100, "Projectile crossed new static terrain");
        });
        test("Weapons: missile follows a maneuvering target and has a bounded travel budget", () =>
        {
            var missile = new WeaponDefinition(8192, 8192, 30, 1000, 0, projectile: ProjectileKind.Missile, projectileSpeed: 256, travelLimit: 8192);
            using var world = new SimulationWorld([Armed("launcher", missile), new("body", 100)], 32768, 16384);
            world.AddInitialUnit(0, new(1024, 4096), 1); world.AddInitialUnit(1, new(4096, 4096), 2);
            world.Step([Attack(world)]); world.Step([new(2, 0, 1, CommandKind.Move, new(2), new(4096, 8192))]);
            for (int t = 0; t < 35; t++) world.Step(); NavigationChecks.Check(Pose(world, 2).Health == 70, "Homing missile missed a slower moving target");
            using var escape = new SimulationWorld([Armed("launcher", missile), new("body", 100)], 32768, 16384, speedPerTick: 512);
            escape.AddInitialUnit(0, new(1024, 4096), 1); escape.AddInitialUnit(1, new(7168, 4096), 2); escape.Step([Attack(escape)]);
            escape.Step([new(2, 0, 1, CommandKind.Move, new(2), new(30000, 4096))]); bool expired = false;
            for (int t = 0; t < 40; t++) { escape.Step(); expired |= escape.Events.ToArray().Any(e => e.Kind == WorldEventKind.ProjectileExpired); }
            NavigationChecks.Check(expired && escape.ProjectileCount == 0 && Pose(escape, 2).Health == 100, "Missile chased beyond fuel limit");
        });
        test("Weapons: launched shots survive their source and homing handles destroyed targets", () =>
        {
            using var world = new SimulationWorld([Armed("gun", new(8192, 8192, 30, 1000, 0, projectile: ProjectileKind.Cannon)), new("body", 100)], 16384, 8192);
            world.AddInitialUnit(0, new(1024, 2048), 1); world.AddInitialUnit(1, new(4096, 2048), 2); world.Step([Attack(world)]);
            world.Step([new(2, 0, 1, CommandKind.Destroy, new(1))]); for (int t = 0; t < 16; t++) world.Step();
            NavigationChecks.Check(Pose(world, 2).Health == 70, "Destroyed shooter erased a launched projectile");
            using var missile = new SimulationWorld([Armed("gun", new(8192, 8192, 30, 1000, 0, projectile: ProjectileKind.Missile)), new("body", 100)], 16384, 8192);
            missile.AddInitialUnit(0, new(1024, 2048), 1); missile.AddInitialUnit(1, new(4096, 2048), 2); missile.Step([Attack(missile)]);
            missile.Step([new(2, 0, 1, CommandKind.Destroy, new(2))]); NavigationChecks.Check(missile.ProjectileCount == 0, "Homing retained a missing target");
        });
        test("Weapons: armor matrix and circular grenade splash affect eligible targets only", () =>
        {
            var grenade = new WeaponDefinition(8192, 8192, 20, 1000, 0, projectile: ProjectileKind.Grenade, projectileSpeed: 1024,
                splashRadius: 1200, modifiers: new Dictionary<string, int> { ["Living"] = 150, ["Mechanical"] = 20, ["Building"] = 200, ["Reinforced"] = 0 });
            using var world = new SimulationWorld([Armed("g", grenade), new("living", 100, armor: "Living"), new("machine", 100, armor: "Mechanical"),
                new("building", 100, armor: "Building"), new("shield", 100, armor: "Reinforced")], 16384, 8192);
            world.AddInitialUnit(0, new(1024, 2048), 1); world.AddInitialUnit(1, new(6144, 2048), 2);
            world.AddInitialUnit(2, new(6144, 2600), 2); world.AddInitialUnit(3, new(7000, 2048), 2);
            world.AddInitialUnit(1, new(6144, 1500), 1); world.AddInitialUnit(1, new(7500, 2048), 2);
            world.AddInitialUnit(4, new(6144, 965), 2);
            world.Step([Attack(world)]); for (int t = 0; t < 6; t++) world.Step();
            NavigationChecks.Check(Pose(world, 2).Health == 70 && Pose(world, 3).Health == 96 && Pose(world, 4).Health == 60 &&
                Pose(world, 5).Health == 100 && Pose(world, 6).Health == 100 && Pose(world, 7).Health == 100, "AoE armor, radius or ally filtering differs");
        });
        test("Weapons: repair rejects enemies/living, heals allies, clamps HP and completes", () =>
        {
            var repair = new WeaponDefinition(2048, 2048, 25, 2, 0, effect: WeaponEffect.Repair, modifiers: new Dictionary<string, int> { ["Living"] = 0 });
            var gun = new WeaponDefinition(4096, 4096, 60, 1000, 0);
            using var world = new SimulationWorld([Armed("engineer", repair), new("machine", 100, armor: "Mechanical"), Armed("enemy", gun), new("living", 100, armor: "Living")], 16384, 8192);
            world.AddInitialUnit(0, new(2048, 2048), 1); world.AddInitialUnit(1, new(4096, 2048), 1); world.AddInitialUnit(2, new(7168, 2048), 2); world.AddInitialUnit(3, new(2048, 4096), 1);
            world.Step([Attack(world, 3, 2)]); NavigationChecks.Check(Pose(world, 2).Health == 40, "Damage fixture failed");
            world.Step([new(2, 0, 1, CommandKind.RepairTarget, new(1), TargetEntity: new(3))]); NavigationChecks.Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder), "Repair accepted an enemy");
            world.Step([new(3, 0, 1, CommandKind.RepairTarget, new(1), TargetEntity: new(4))]); NavigationChecks.Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder), "Repair accepted living armor");
            world.Step([new(4, 0, 1, CommandKind.RepairTarget, new(1), TargetEntity: new(2))]);
            NavigationChecks.Check(Pose(world, 2).Health == 65 && world.Events.ToArray().Any(e => e.Kind == WorldEventKind.Repaired), "Ally repair failed");
            for (int t = 0; t < 6; t++) world.Step(); NavigationChecks.Check(Pose(world, 2).Health == 100 && Pose(world, 1).Order.Phase == OrderPhase.Idle, "Repair exceeded HP or did not finish");
        });
        test("Weapons: simultaneous lethal damage cannot be undone by repair", () =>
        {
            using var world = new SimulationWorld([Armed("repair", new(4096, 4096, 1000, 1, 0, effect: WeaponEffect.Repair)), new("ally", 200, armor: "Mechanical"), Armed("enemy", new(4096, 4096, 100, 1, 0))], 16384, 8192);
            world.AddInitialUnit(0, new(2048, 2048), 1); world.AddInitialUnit(1, new(4096, 2048), 1); world.AddInitialUnit(2, new(6144, 2048), 2);
            world.Step([Attack(world, 3, 2)]); world.Step([new(2, 0, 1, CommandKind.RepairTarget, new(1), TargetEntity: new(2))]);
            NavigationChecks.Check(world.Count == 2 && !world.Events.ToArray().Any(e => e.Kind == WorldEventKind.Repaired), "Healing resurrected a lethal hit");
        });
        test("Weapons: independent mounts fire while maneuvering and stationary mounts cancel windup", () =>
        {
            var type = new UnitDefinition("dual", 1000, ["idle", "move", "fire", "missiles"], weapons: [
                new("cannon", new(8192, 8192, 1, 5, 0), "fire", true), new("rocket", new(8192, 8192, 1, 11, 0), "missiles", true)]);
            using var world = new SimulationWorld([type, new("target", 1000)], 16384, 16384);
            world.AddInitialUnit(0, new(2048, 2048), 1); world.AddInitialUnit(1, new(4096, 2048), 2);
            int[] shots = new int[2];
            for (int t = 1; t <= 13; t++)
            {
                world.Step(t == 1 ? [new(1, 0, 1, CommandKind.Move, new(1), new(2048, 12000))] : []);
                foreach (var e in world.Events) if (e.Kind == WorldEventKind.WeaponFired) shots[e.Mount]++;
            }
            NavigationChecks.Check(shots.SequenceEqual(new[] {3, 2}) && world.MovingCount == 1 && Mounts(world)[0].ReadyTick != Mounts(world)[1].ReadyTick, "Mount clocks shared state or Move blocked firing");
            using var pedestrian = new SimulationWorld([Armed("soldier", new(8192, 8192, 10, 20, 3)), new("t", 1000)], 16384, 16384);
            pedestrian.AddInitialUnit(0, new(2048, 2048), 1); pedestrian.AddInitialUnit(1, new(4096, 2048), 2); pedestrian.Step([Attack(pedestrian)]);
            pedestrian.Step([new(2, 0, 1, CommandKind.Move, new(1), new(2048, 12000))]); for (int t = 0; t < 5; t++) pedestrian.Step();
            NavigationChecks.Check(Pose(pedestrian, 2).Health == 1000, "Moving stationary mount fired");
        });
        test("Weapons: splash friendly fire is explicit and does not allow hostile repair", () =>
        {
            var grenade = new WeaponDefinition(4096, 4096, 10, 100, 0, projectile: ProjectileKind.Grenade, projectileSpeed: 4096, splashRadius: 1024, friendlyFire: true);
            using var world = new SimulationWorld([Armed("g", grenade), new("t", 100)], 16384, 8192);
            world.AddInitialUnit(0, new(1024, 2048), 1); world.AddInitialUnit(1, new(4096, 2048), 2); world.AddInitialUnit(1, new(4096, 2600), 1);
            world.Step([Attack(world)]); world.Step();
            NavigationChecks.Check(Pose(world, 2).Health == 90 && Pose(world, 3).Health == 90, "Explicit friendly fire failed");
        });
        test("Weapons: immobile units reject move/group/yield and attack without chasing", () =>
        {
            var onlyBuildings = UnitCatalog.Load([new("u", "u: {Health: {HP: 1}, Movement: {Locomotor: infantry, Enabled: false}}")], LocomotionChecks.Catalog());
            NavigationChecks.Reject<ArgumentException>(() => DiagnosticScenario.Create(onlyBuildings, 1));
            NavigationChecks.Reject<ArgumentException>(() => NavigationScenario.Create(onlyBuildings, 1));
            using var world = new SimulationWorld([Armed("bunker", new(2048, 4096, 1, 10, 0), movable: false), new("unit", 100)], 16384, 8192, navigationGrid: new(16, 8));
            world.AddInitialUnit(0, new(4096, 4096), 1); world.AddInitialUnit(1, new(6144, 4096), 2);
            var position = Pose(world, 1).Current; world.Step([new(1, 0, 1, CommandKind.Move, new(1), new(8192, 4096))]);
            NavigationChecks.Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder) && Pose(world, 1).Current == position, "Bunker moved");
            world.Step([Attack(world)]); NavigationChecks.Check(Pose(world, 2).Health == 99, "Bunker could not attack");
            world.Step([new(3, 0, 1, CommandKind.MoveGroup, Position: new(12000, 4096))]);
            for (int t = 0; t < 20; t++) world.Step(); NavigationChecks.Check(Pose(world, 1).Current == position, "Group/yield moved bunker");
        });
        test("Weapons: pinned weapon/projectile frames survive packed removal and skip publication", () =>
        {
            using var world = new SimulationWorld([Armed("u", new(8192, 8192, 10, 1000, 0, projectile: ProjectileKind.Missile)), new("t", 100)], 16384, 8192);
            world.AddInitialUnit(0, new(1024, 2048), 1); world.AddInitialUnit(1, new(6144, 2048), 2); world.Step([Attack(world)]);
            var exchange = new FrameExchange(); exchange.TryPublish(world); using var old = exchange.AcquireLatest()!;
            var original = old.Projectiles[0]; var mount = old.Weapons[0];
            world.Step([new(2, 0, 1, CommandKind.Destroy, new(1))]); exchange.TryPublish(world); using var current = exchange.AcquireLatest()!;
            NavigationChecks.Check(old.Projectiles[0] == original && old.Weapons[0] == mount && current.Weapons.Length == 0 && current.Projectiles.Length == 1, "Pinned combat frame mutated or packed removal lost projectile");
            current.Dispose(); NavigationChecks.Reject<ObjectDisposedException>(() => { _ = current.Projectiles.Length; });
        });
        test("Weapons: canonical battle matches workers and reversed navigation scheduling", () =>
        {
            string Run(int workers)
            {
                using var world = new SimulationWorld([Armed("gun", new(4096, 6144, 7, 7, 1, projectile: ProjectileKind.Missile, burst: 2)), new("body", 100)], 16384, 8192, navigationGrid: new(16, 8), navigationWorkers: workers, reverseNavigationJobs: workers > 1);
                world.AddInitialUnit(0, new(2048, 2048), 1); world.AddInitialUnit(1, new(6144, 2048), 2);
                for (int t = 1; t <= 80; t++) world.Step(t == 1 ? [Attack(world)] : []);
                return world.Report().StateHash;
            }
            NavigationChecks.Check(Run(1) == Run(4), "Battle hash depends on worker execution");
        });
        test("Weapons: 10000 active shooters use spatial targets and measured combat ticks", () =>
        {
            using var world = new SimulationWorld([Armed("u", new(2048, 2048, 1, 3, 0))], 1253376, 327680, initialCapacity: 10000);
            for (int i = 0; i < 5000; i++)
            { int x = (i % 100) * 12288 + 2048, y = (i / 100) * 6144 + 2048; world.AddInitialUnit(0, new(x, y), 1); world.AddInitialUnit(0, new(x + 1024, y), 2); }
            for (int t = 0; t < 8; t++) world.Step();
            long bytes = GC.GetAllocatedBytesForCurrentThread(); var timer = System.Diagnostics.Stopwatch.StartNew(); int fired = 0;
            for (int t = 0; t < 16; t++) { world.Step(); foreach (var e in world.Events) if (e.Kind == WorldEventKind.WeaponFired) fired++; }
            timer.Stop(); bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            NavigationChecks.Check(fired > 40000 && world.Count == 10000, "Large battle failed to acquire spatial targets");
            Console.WriteLine("OPENRTS_COMBAT_SAMPLE:" + System.Text.Json.JsonSerializer.Serialize(new { Entities = world.Count, Ticks = 16, Shots = fired, StepMilliseconds = timer.Elapsed.TotalMilliseconds, AllocatedBytes = bytes, State = world.Report() }));
        });
        test("Weapons: 10000 live projectiles retain bounded spatial collision work", () =>
        {
            using var world = new SimulationWorld([Armed("u", new(2048, 2048, 1, 1000, 0, projectile: ProjectileKind.Missile, projectileSpeed: 16))], 1253376, 327680, initialCapacity: 10000);
            for (int i = 0; i < 5000; i++)
            { int x = (i % 100) * 12288 + 2048, y = (i / 100) * 6144 + 2048; world.AddInitialUnit(0, new(x, y), 1); world.AddInitialUnit(0, new(x + 1024, y), 2); }
            for (int t = 0; t < 8; t++) world.Step();
            var timer = new System.Diagnostics.Stopwatch(); long bytes = GC.GetAllocatedBytesForCurrentThread(); timer.Start();
            for (int t = 0; t < 16; t++) world.Step();
            timer.Stop(); bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            NavigationChecks.Check(world.ProjectileCount == 10000, "Long-flight salvo lost projectiles");
            Console.WriteLine("OPENRTS_PROJECTILE_SAMPLE:" + System.Text.Json.JsonSerializer.Serialize(new { Entities = world.Count, Projectiles = world.ProjectileCount, Ticks = 16, StepMilliseconds = timer.Elapsed.TotalMilliseconds, AllocatedBytes = bytes, State = world.Report() }));
        });
    }
}
