using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class ForceFireChecks
{
    private static readonly EntityId Gun = new(1), Target = new(2), Bystander = new(3);
    private static readonly WorldPosition Start = new(2048, 4096), Point = new(6144, 4096);

    private static SimulationWorld World(WeaponDefinition weapon, params UnitDefinition[] other) =>
        new([new("gun", 200, ["idle", "move", "fire"], weapon: weapon), .. other], 16384, 12288, speedPerTick: 512);

    private static WorldCommand Fire(EntityId target = default, WorldPosition? point = null, bool queued = false) =>
        SimulationSession.ToCommand(new(UnitActionKind.ForceFire, new([Gun]), point ?? Point, target, queued));

    private static WorldCommand HoldFire() => SimulationSession.StanceCommand(new([Gun]), UnitStance.HoldFire);

    private static void Send(SimulationWorld world, params WorldCommand[] orders) =>
        world.Step(orders.Select((order, i) => order.WithStamp(world.Tick + 1, 0, i + 1)).ToArray());

    private static EntityPose Pose(SimulationWorld world, EntityId id) => Poses(world).Single(p => p.Id == id);
    private static WorldEvent[] Shots(SimulationWorld world) =>
        world.Events.ToArray().Where(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == Gun).ToArray();

    private static bool Advance(SimulationWorld world, int ticks, Func<SimulationWorld, bool> condition)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
            if (condition(world)) return true;
        }
        return false;
    }

    public static void Run(Action<string, Action> test)
    {
        test("Force Fire: ground fire repeats through cooldown in every stance until Move replaces it", () =>
        {
            foreach (var stance in Enum.GetValues<UnitStance>())
            {
                using var world = World(new WeaponDefinition(8192, 8192, 20, 3, 0));
                world.AddInitialUnit(0, Start, 1);
                var next = new WorldPosition(2048, 7000);
                Send(world, SimulationSession.StanceCommand(new([Gun]), stance), Fire(),
                    new WorldCommand(0, 0, 0, CommandKind.Move, Gun, next, Queued: true));
                var ticks = new List<long>();
                for (int i = 0; i < 10; i++)
                {
                    foreach (var shot in Shots(world))
                    {
                        NavigationChecks.Check(shot.Position == Point && shot.TargetEntity == default, "The shot lost its fixed ground point");
                        ticks.Add(shot.Tick);
                    }
                    world.Step();
                }
                NavigationChecks.Check(ticks.SequenceEqual([1L, 4L, 7L, 10L]) && Pose(world, Gun).Order.QueuedCount == 1,
                    $"Ground fire stopped, broke cooldown, or released the queue under {stance}");
                Send(world, new WorldCommand(0, 0, 0, CommandKind.Move, Gun, next));
                NavigationChecks.Check(Shots(world).Length == 0 &&
                    !Advance(world, 14, w => Shots(w).Length > 0) &&
                    Pose(world, Gun) is { Current: var at, Order.QueuedCount: 0 } && at == next,
                    "Move did not stop firing and replace the old queue");
            }
        });

        test("Force Fire: a selected ally takes damage and allied splash bystanders stay protected", () =>
        {
            using var world = World(new WeaponDefinition(8192, 8192, 15, 2, 0, splashRadius: 900), new UnitDefinition("target", 200));
            world.AddInitialUnit(0, Start, 1);
            world.AddInitialUnit(1, Point, 1);
            world.AddInitialUnit(1, new(Point.X, Point.Y + 500), 1);
            Send(world, HoldFire(), Fire(Target));
            NavigationChecks.Check(Shots(world).Single().TargetEntity == Target && Pose(world, Target).Health == 185,
                "The explicitly selected ally did not take damage");
            Advance(world, 4, _ => false);
            NavigationChecks.Check(Pose(world, Target).Health == 155 && Pose(world, Bystander).Health == 200,
                "Fire on the ally stopped or spread its friendly-fire exception to another ally");
        });

        test("Force Fire: hitscan ground fire damages an enemy crossing the firing line and keeps aiming at the point", () =>
        {
            using var world = World(new WeaponDefinition(8192, 8192, 20, 2, 0), new UnitDefinition("target", 200));
            world.AddInitialUnit(0, Start, 1);
            world.AddInitialUnit(1, new(4300, 4096), 2);
            Send(world, HoldFire(), Fire());
            NavigationChecks.Check(Shots(world) is [{ TargetEntity.Value: 0 }] && Pose(world, Target).Health == 180,
                "Ground fire was cosmetic or switched to the actor");
            Send(world, new WorldCommand(0, 0, 0, CommandKind.Move, Target, new(4300, 7200)));
            Advance(world, 7, _ => false);
            NavigationChecks.Check(Pose(world, Target).Health == 180 &&
                Pose(world, Gun).Order is { Kind: UnitActionKind.ForceFire, Destination: var id } && id == Point,
                "Force Fire followed the enemy instead of retaining the ground point");
        });

        test("Force Fire: tracks the moving enemy, then releases the queued order on target death", () =>
        {
            using var world = World(new WeaponDefinition(2800, 2800, 30, 2, 0), new UnitDefinition("target", 85));
            world.AddInitialUnit(0, Start, 1);
            world.AddInitialUnit(1, Point, 2);
            world.AddInitialUnit(1, new(3100, 5000), 2);
            var next = new WorldPosition(6000, 9000);
            Send(world, HoldFire(), Fire(Target), new WorldCommand(0, 0, 0, CommandKind.Move, Gun, next, Queued: true),
                new WorldCommand(0, 0, 0, CommandKind.Move, Target, new(Point.X, 7000)));
            NavigationChecks.Check(Advance(world, 28, w => Shots(w) is [{ TargetEntity: var id }] && id == Target) &&
                Pose(world, Gun).Current.X > Start.X && Pose(world, Target).Current.Y > Point.Y,
                "Fire did not follow and engage the moving actor");
            NavigationChecks.Check(Advance(world, 18, w => Poses(w).All(p => p.Id != Target)) &&
                Pose(world, Bystander).Health == 85, "The target survived or the closer enemy took over");
            NavigationChecks.Check(Advance(world, 24, w => Pose(w, Gun).Current == next) &&
                Pose(world, Gun).Order.Kind == UnitActionKind.Move, "The queue did not resume on death");
        });

        test("Force Fire: a ground target respects minimum range and fires after withdrawal", () =>
        {
            using var world = World(new WeaponDefinition(5000, 5000, 20, 3, 0, minRange: 1024));
            world.AddInitialUnit(0, Start, 1);
            var close = new WorldPosition(Start.X + 400, Start.Y);
            Send(world, HoldFire(), Fire(point: close));
            NavigationChecks.Check(Shots(world).Length == 0 &&
                Advance(world, 15, w => Shots(w) is [{ Position: var at }] && at == close) &&
                Pose(world, Gun).Current.X < Start.X, "Ground fire ignored minimum range or failed to withdraw");
        });

        test("Force Fire: an in-flight shot retains its selected ally through Stop and snapshot restore", () =>
        {
            static SimulationWorld Create()
            {
                var world = World(new WeaponDefinition(8192, 8192, 25, 30, 0, projectile: ProjectileKind.Cannon,
                    projectileSpeed: 512), new UnitDefinition("target", 200));
                world.AddInitialUnit(0, Start, 1);
                world.AddInitialUnit(1, Point, 1);
                world.AddInitialUnit(1, new(4200, Point.Y), 1);
                return world;
            }
            using var world = Create();
            _ = world.CaptureSnapshot();
            Send(world, HoldFire(), Fire(Target));
            NavigationChecks.Check(world.ProjectileCount == 1, "The cannon did not launch");
            Send(world, new WorldCommand(0, 0, 0, CommandKind.Stop, Gun));
            using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            for (int i = 0; i < 15; i++)
            {
                world.Step();
                copy.Step();
                NavigationChecks.Check(world.Report() == copy.Report() && world.Events.SequenceEqual(copy.Events),
                    "The pending forced hit diverged after restoring the snapshot");
            }
            NavigationChecks.Check(Pose(world, Target).Health == 175 && Pose(world, Bystander).Health == 200 &&
                world.ProjectileCount == 0, "In-flight fire was canceled, hit a different ally, or kept firing after Stop");
        });

        test("Force Fire: incompatible targets cannot replace the active movement and queue", () =>
        {
            using var world = World(new WeaponDefinition(4096, 4096, 20, 3, 0, targets: new(["air"])),
                new UnitDefinition("ground", 200));
            world.AddInitialUnit(0, Start, 1);
            world.AddInitialUnit(1, Point, 1);
            var first = new WorldPosition(7000, 5000);
            var next = new WorldPosition(7000, 9000);
            Send(world, new WorldCommand(0, 0, 0, CommandKind.Move, Gun, first),
                new WorldCommand(0, 0, 0, CommandKind.Move, Gun, next, Queued: true));
            Send(world, Fire(), Fire(Target));
            NavigationChecks.Check(Pose(world, Gun).Order is { Kind: UnitActionKind.Move, QueuedCount: 1, Destination: var goal } &&
                goal == first && world.Events.ToArray().Count(e => e.Kind == WorldEventKind.InvalidOrder) == 2,
                "Invalid Force Fire replaced a legal earlier order");
        });

        test("Force Fire: losing a target in fog stops a stationary weapon without revealing the target", () =>
        {
            var turret = new UnitDefinition("turret", 200, ["idle", "fire"], movable: false,
                weapon: new(8192, 8192, 4, 2, 0), visionRadius: 3072);
            using var world = SimulationWorld.CreateWithMechanics(new GameplayMechanics { FogCellSize = 1024 },
                [turret, new("runner", 200)], 16384, 12288, speedPerTick: 512,
                players: [new(1, "Blue"), new(2, "Red")]);
            world.AddInitialUnit(0, Start, 1);
            world.AddInitialUnit(1, new(4000, 4096), 2);
            Send(world, HoldFire(), Fire(Target));
            NavigationChecks.Check(Shots(world) is [{ TargetEntity.Value: 2 }], "Test target was not initially visible");
            Send(world, new WorldCommand(0, 0, 0, CommandKind.Move, Target, Point with { X = 10000 }));
            NavigationChecks.Check(Advance(world, 15, w => !w.IsVisible(1, Target)), "The target never left sight");
            int health = Pose(world, Target).Health;
            NavigationChecks.Check(!Advance(world, 10, w => Shots(w).Length > 0) &&
                Pose(world, Gun).Order is { Phase: OrderPhase.Idle, Target.Value: 0 } && Pose(world, Target).Health == health,
                "Fire continued to track an unseen actor");
        });
    }
}
