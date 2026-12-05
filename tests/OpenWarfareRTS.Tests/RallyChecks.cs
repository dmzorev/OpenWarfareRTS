using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class RallyChecks
{
    private static readonly EntityId Factory = new(1), Target = new(2);
    private static readonly WorldPosition FactoryPoint = new(4608, 4608), TargetPoint = new(9728, 6656);

    private static SimulationWorld World(UnitDefinition target, uint targetOwner = 1, int duration = 3, bool fog = false)
    {
        var factory = new UnitDefinition("factory", 300, ["idle"], movable: false, visionRadius: 6144,
            footprint: new(1, 1, [new(0, 0, new(false))]),
            taskQueues: [new("units", exit: new(0, 2048))],
            products: [new("infantry", "infantry", "units")]);
        var infantry = new UnitDefinition("infantry", 100, ["idle", "move", "fire"],
            body: BodyShape.Circle(128), build: new(duration), passenger: new("infantry"),
            weapon: new(2048, 2048, 5, 10, 0));
        var world = SimulationWorld.CreateWithMechanics(new GameplayMechanics { FogCellSize = fog ? 1024 : null },
            [factory, infantry, target], 24576, 16384, speedPerTick: 512, navigationGrid: new(24, 16),
            players: [new(1, "Blue"), new(2, "Red")]);
        world.AddInitialUnit(0, FactoryPoint, 1);
        world.AddInitialUnit(2, TargetPoint, targetOwner);
        return world;
    }

    private static WorldCommand Rally(EntityId target = default, WorldPosition? point = null) =>
        new(0, 0, 0, CommandKind.SetRally, Factory, point ?? TargetPoint, TargetEntity: target);

    private static WorldCommand Train() => new(0, 0, 0, CommandKind.EnqueueTask, Factory, Action: "infantry");

    private static void Send(SimulationWorld world, params WorldCommand[] orders) =>
        world.Step(orders.Select((order, i) => order.WithStamp(world.Tick + 1, 0, i + 1)).ToArray());

    private static EntityPose Pose(SimulationWorld world, EntityId id) => Poses(world).Single(p => p.Id == id);

    private static EntityId Release(SimulationWorld world)
    {
        for (int i = 0; i < 80; i++)
        {
            if (world.Events.ToArray().FirstOrDefault(e => e.Kind == WorldEventKind.Produced && e.Entity == Factory) is { TargetEntity.Value: > 0 } created)
                return created.TargetEntity;
            world.Step();
        }
        throw new InvalidOperationException("The factory did not release a unit");
    }

    internal static void Run(Action<string, Action> test)
    {
        test("Rally: point issues Move while an ally issues persistent Defend", () =>
        {
            using var world = World(new("ally", 300));
            var ground = new WorldPosition(6656, 8704);
            Send(world, Rally(point: ground), Train());
            var first = Release(world);
            NavigationChecks.Check(Pose(world, first).Order is { Kind: UnitActionKind.Move, Destination: var goal } && goal == ground,
                "Ground rally failed to assign Move");

            Send(world, Rally(Target), Train(), new WorldCommand(0, 0, 0, CommandKind.Move, Target, new(13000, 6656)));
            var second = Release(world);
            NavigationChecks.Check(Pose(world, Factory).RallyTarget == Target &&
                Pose(world, second).Order.Kind == UnitActionKind.Defend && Pose(world, first).Order.Destination == ground,
                "Actor rally did not assign Defend or changed a previous release");
            for (int i = 0; i < 35; i++) world.Step();
            NavigationChecks.Check(Pose(world, second).Current.X > TargetPoint.X &&
                Pose(world, second).Order.Kind == UnitActionKind.Defend, "Defend followed the old coordinate instead of the ally");
        });

        test("Rally: a visible enemy gets Attack, and ownership at release decides between Attack and Defend", () =>
        {
            var target = new UnitDefinition("hostile", 300, movable: false,
                footprint: new(1, 1, [new(0, 0, new(false))]), capturable: new(1),
                abilities: [new("capture", "", Kind: AbilityKind.Capture, Range: 8192)]);
            using (var world = World(target, targetOwner: 2))
            {
                Send(world, Rally(Target), Train());
                var soldier = Release(world);
                world.Step();
                NavigationChecks.Check(Pose(world, soldier).Order is { Kind: UnitActionKind.Attack, Target: var id } && id == Target,
                    "Enemy rally failed to assign Attack to its selected actor");
            }

            using var captured = World(target, targetOwner: 2, duration: 10);
            // Use an ordinary capture ability so the target ID survives the ownership change.
            var capturer = captured.AddInitialUnit(2, new(11776, TargetPoint.Y), 1);
            Send(captured, Rally(Target), Train());
            Send(captured, new WorldCommand(0, 0, 0, CommandKind.CaptureTarget, capturer, TargetEntity: Target));
            var next = Release(captured);
            NavigationChecks.Check(Pose(captured, Target).Presentation.Owner == 1 &&
                Pose(captured, next).Order.Kind == UnitActionKind.Defend, "The factory kept the old hostile relation after capture");
        });

        test("Rally: released infantry boards a suitable transport, and falls back to Defend when full", () =>
        {
            using var world = World(new("carrier", 300, transport: new(["infantry"], 1)));
            Send(world, Rally(Target), Train());
            var passenger = Release(world);
            NavigationChecks.Check(Pose(world, passenger).Order.Kind == UnitActionKind.Enter, "A compatible carrier did not get Enter");
            for (int i = 0; i < 35 && Pose(world, passenger).Carrier == default; i++) world.Step();
            NavigationChecks.Check(Pose(world, passenger).Carrier == Target, "The rally order never boarded the carrier");
            Send(world, Train());
            var next = Release(world);
            NavigationChecks.Check(Pose(world, next).Order.Kind == UnitActionKind.Defend, "A full allied carrier did not get Defend");
        });

        test("Rally: a destroyed or hidden actor falls back to its saved point", () =>
        {
            foreach (bool hidden in new[] { false, true })
            {
                using var world = World(new("enemy", 300), targetOwner: 2, duration: 28, fog: hidden);
                Send(world, Rally(Target), Train());
                Send(world, new WorldCommand(0, 0, 0, hidden ? CommandKind.Move : CommandKind.Destroy,
                    Target, new(22000, TargetPoint.Y)));
                var soldier = Release(world);
                NavigationChecks.Check(Pose(world, soldier).Order is { Kind: UnitActionKind.Move, Destination: var goal } && goal == TargetPoint,
                    "An unavailable actor did not fall back to the last saved coordinate");
                NavigationChecks.Check(Pose(world, Factory).Rally == TargetPoint, "Fallback read the enemy's hidden position");
            }
        });

        test("Rally: object, fallback and pending production survive runtime snapshot restore", () =>
        {
            static SimulationWorld Create() => World(new("ally", 300), duration: 8);
            using var world = Create();
            _ = world.CaptureSnapshot();
            Send(world, Rally(Target), Train());
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            NavigationChecks.Check(Pose(restored, Factory).RallyTarget == Target && Pose(restored, Factory).Rally == TargetPoint,
                "The saved rally did not preserve the object and fallback coordinate");
            for (int i = 0; i < 14; i++)
            {
                world.Step();
                restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report() && world.Events.SequenceEqual(restored.Events),
                    "Restored production issued a different rally order");
            }
        });
    }
}
