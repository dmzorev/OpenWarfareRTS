using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class PatrolChecks
{
    private static readonly EntityId Scout = new(1), Enemy = new(2), Other = new(3);
    private static readonly WorldPosition Origin = new(2048, 4096), First = new(10240, 4096), Second = new(10240, 8192);

    private static UnitDefinition ScoutType(bool mobileFire = false, int range = 2048, int damage = 8, int guard = 4096) =>
        new("scout", 500, ["idle", "move", "fire"],
            weapons: [new("main", new(range, range, damage, 3, 0), FireWhileMoving: mobileFire)], guardRadius: guard);

    private static SimulationWorld World(params UnitDefinition[] types) => new(types, 32768, 16384, speedPerTick: 512);

    private static WorldCommand At(CommandKind kind, WorldPosition point, bool queued = false, EntityId actor = default) =>
        new(0, 0, 0, kind, actor == default ? Scout : actor, point, Queued: queued);

    private static WorldCommand Stance(UnitStance stance, EntityId actor = default) =>
        SimulationSession.StanceCommand(new([actor == default ? Scout : actor]), stance);

    private static void Send(SimulationWorld world, params WorldCommand[] orders) =>
        world.Step(orders.Select((order, i) => order.WithStamp(world.Tick + 1, 0, i + 1)).ToArray());

    private static EntityPose Pose(SimulationWorld world, EntityId actor = default) =>
        Poses(world).Single(p => p.Id == (actor == default ? Scout : actor));

    private static bool Advance(SimulationWorld world, int ticks, Func<SimulationWorld, bool> condition)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.Step();
            if (condition(world)) return true;
        }
        return false;
    }

    private static bool Fired(SimulationWorld world, EntityId target) =>
        world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == Scout && e.TargetEntity == target);

    public static void Run(Action<string, Action> test)
    {
        test("Patrol: first click makes a round trip and Shift appends waypoints without restarting it", () =>
        {
            using var world = World(new UnitDefinition("worker", 500));
            world.AddInitialUnit(0, Origin, 1);
            Send(world, At(CommandKind.Patrol, Origin));
            NavigationChecks.Check(Pose(world).Order.Kind != UnitActionKind.Patrol, "A one-point loop was accepted");
            Send(world, At(CommandKind.Patrol, First));
            NavigationChecks.Check(Advance(world, 20, w => Pose(w).Current == First) &&
                Advance(world, 20, w => Pose(w).Current == Origin), "A single click did not create an out-and-back patrol");
            Send(world, At(CommandKind.Patrol, Second, queued: true), At(CommandKind.Patrol, Second, queued: true));
            NavigationChecks.Check(Pose(world).Order is { QueuedCount: 0, Destination: var goal } && goal == First,
                "Appending or repeating a waypoint changed the current leg or created a queued order");
            foreach (var point in new[] { First, Second, Origin, First })
                NavigationChecks.Check(Advance(world, 25, w => Pose(w).Current == point), $"Patrol did not visit {point} in order");
        });

        test("Patrol: a queued route uses the position at activation and restores its appended waypoints from a snapshot", () =>
        {
            static SimulationWorld Create()
            {
                var world = World(new UnitDefinition("worker", 500));
                world.AddInitialUnit(0, Origin, 1);
                return world;
            }
            using var world = Create();
            _ = world.CaptureSnapshot();
            var start = new WorldPosition(4096, 4096);
            Send(world, At(CommandKind.Move, start), At(CommandKind.Patrol, First, queued: true),
                At(CommandKind.Patrol, Second, queued: true));
            NavigationChecks.Check(Pose(world).Order.QueuedCount == 1, "Appending a point created a second queued patrol");
            using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            var visited = new List<WorldPosition>();
            for (int i = 0; i < 80; i++)
            {
                world.Step();
                copy.Step();
                NavigationChecks.Check(copy.Report() == world.Report() && copy.Events.SequenceEqual(world.Events), "Patrol replay diverged after restore");
                var pose = Pose(world);
                if (pose.Current == pose.Order.Destination && (visited.Count == 0 || visited[^1] != pose.Current))
                    visited.Add(pose.Current);
                if (i == 16)
                {
                    using var activeCopy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                    NavigationChecks.Check(activeCopy.Report() == world.Report(), "An active leg was omitted from the snapshot");
                }
            }
            NavigationChecks.Check(visited.Take(4).SequenceEqual([start, First, Second, start]), "Patrol used issuance position or lost a queued waypoint");
        });

        test("Patrol: a group keeps separate destinations with stable waypoints across navigation workers", () =>
        {
            static SimulationWorld Create(int workers)
            {
                var world = new SimulationWorld([new("worker", 500)], 16384, 12288,
                    speedPerTick: 512, navigationGrid: new(16, 12), navigationWorkers: workers, reverseNavigationJobs: workers > 1);
                world.AddInitialUnit(0, Origin, 1);
                world.AddInitialUnit(0, new(2048, 5120), 1);
                return world;
            }
            using var world = Create(1);
            using var parallel = Create(4);
            var group = new EntitySet([Scout, Enemy]);
            WorldCommand[] orders = [At(CommandKind.Patrol, First) with { Recipients = group },
                At(CommandKind.Patrol, Second, queued: true) with { Recipients = group }];
            Send(world, orders);
            Send(parallel, orders);
            var first = Poses(world).Select(p => p.Order.Destination).ToArray();
            NavigationChecks.Check(first.Distinct().Count() == 2, "Group members received the same patrol destination");
            bool sawSecond = false;
            for (int i = 0; i < 80; i++)
            {
                world.Step();
                parallel.Step();
                NavigationChecks.Check(world.Report() == parallel.Report(), "Patrol depends on navigation worker count");
                sawSecond |= Poses(world).All(p => Math.Abs(p.Order.Destination.Y - Second.Y) < 1024);
            }
            NavigationChecks.Check(sawSecond, "Group members lost the appended waypoint");
        });

        test("Patrol: when every remaining waypoint projects to the current position the loop ends", () =>
        {
            var grid = new NavigationGrid(8, 8);
            using var world = new SimulationWorld([new("worker", 500, body: BodyShape.None)],
                8192, 8192, speedPerTick: 512, navigationGrid: grid);
            var point = new WorldPosition(4095, 2560);
            world.AddInitialUnit(0, new(5632, point.Y), 1);
            Send(world, At(CommandKind.Patrol, point), At(CommandKind.Patrol, new(6656, point.Y), queued: true));
            NavigationChecks.Check(Advance(world, 20, w => Pose(w).Current == point), "Test unit did not reach its first point");
            int safe = grid.CellAt(point);
            Send(world, Enumerable.Range(0, grid.CellCount).Where(cell => cell != safe)
                .Select(cell => At(CommandKind.BlockCell, grid.Center(cell))).ToArray());
            NavigationChecks.Check(Pose(world).Current == point && Pose(world).Order.Phase == OrderPhase.Idle &&
                world.Events.ToArray().Any(e => e.Kind == WorldEventKind.NoRoute && e.Entity == Scout),
                "Patrol kept retrying a circuit with no reachable distinct point");
        });

        test("Patrol: Aggressive chains contacts and a queued Move starts at the waypoint after combat", () =>
        {
            using var world = World(ScoutType(range: 1536, damage: 500), new("target", 500));
            world.AddInitialUnit(0, Origin, 1);
            world.AddInitialUnit(1, new(4800, 6200), 2);
            world.AddInitialUnit(1, new(5500, 6550), 2);
            var next = new WorldPosition(10240, 7500);
            Send(world, Stance(UnitStance.Aggressive), At(CommandKind.Patrol, First), At(CommandKind.Move, next, queued: true));
            NavigationChecks.Check(Advance(world, 30, w => w.Count == 1), "Aggressive did not finish both contacts");
            NavigationChecks.Check(Pose(world).Order is { Kind: UnitActionKind.Patrol, QueuedCount: 1, Destination: var goal } && goal == First,
                "Combat completion consumed the queued order before the waypoint");
            NavigationChecks.Check(Advance(world, 30, w => Pose(w).Current == First) &&
                Advance(world, 18, w => Pose(w).Current == next) && Pose(world).Order.Kind == UnitActionKind.Move,
                "The next queued order failed to start at the waypoint");
        });

        test("Patrol: Defensive breaks pursuit beyond twice its contact radius and rejoins the same leg", () =>
        {
            using var world = World(ScoutType(range: 1024, guard: 3072), new("runner", 500));
            world.AddInitialUnit(0, Origin, 1);
            world.AddInitialUnit(1, new(3500, 6300), 2);
            Send(world, At(CommandKind.Patrol, First));
            NavigationChecks.Check(Pose(world).Order.Target == Enemy, "Defensive did not acquire the initial contact");
            Send(world, At(CommandKind.Move, new(3500, 11800), actor: Enemy));
            NavigationChecks.Check(Advance(world, 16, w => Pose(w, Enemy).Current.Y > Origin.Y + 3072 && Pose(w).Order.Target == Enemy),
                "Defensive stopped pursuit at the acquisition radius");
            NavigationChecks.Check(Advance(world, 18, w => Pose(w, Enemy).Current.Y > Origin.Y + 6144 &&
                Pose(w).Order.Target == default && Pose(w).Order.Phase == OrderPhase.Withdrawing), "Defensive crossed its leash");
            NavigationChecks.Check(Advance(world, 45, w => Pose(w).Current == First), "Defensive failed to rejoin the interrupted leg");
        });

        test("Patrol: Maintain Formation fires in place or on the move and never follows a retreating target", () =>
        {
            foreach (bool mobileFire in new[] { false, true })
            {
                using var world = World(ScoutType(mobileFire), new("target", 500));
                world.AddInitialUnit(0, Origin, 1);
                world.AddInitialUnit(1, new(5400, 5200), 2);
                Send(world, Stance(UnitStance.MaintainFormation), At(CommandKind.Patrol, First));
                NavigationChecks.Check(Advance(world, 20, w => Fired(w, Enemy)), "Maintain Formation did not fire");
                var fire = Pose(world);
                NavigationChecks.Check((fire.Previous != fire.Current) == mobileFire && fire.Current.Y == Origin.Y,
                    "Maintain Formation chased or ignored FireWhileMoving");
                Send(world, At(CommandKind.Move, new(5400, 13000), actor: Enemy));
                NavigationChecks.Check(Advance(world, 28, w => Pose(w).Current == First), "Maintain Formation failed to resume its original leg");
            }
        });

        test("Patrol: Return Fire answers an attacker on the route and Hold Fire suppresses further combat", () =>
        {
            var shooter = new UnitDefinition("attacker", 500, ["idle", "move", "fire"], weapon: new(4096, 4096, 8, 200, 0));
            using var world = World(ScoutType(range: 2600), shooter, new("target", 500));
            world.AddInitialUnit(0, Origin, 1);
            world.AddInitialUnit(1, new(5200, 5300), 2);
            world.AddInitialUnit(2, new(3000, 4200), 2);
            Send(world, Stance(UnitStance.ReturnFire), Stance(UnitStance.HoldFire, Enemy), At(CommandKind.Patrol, First));
            NavigationChecks.Check(!Advance(world, 3, w => Fired(w, Enemy) || Fired(w, Other)), "Return Fire fired without a provocation");
            Send(world, new WorldCommand(0, 0, 0, CommandKind.AttackTarget, Enemy, TargetEntity: Scout));
            NavigationChecks.Check(Advance(world, 8, w => Fired(w, Enemy)) && Pose(world, Other).Health == 500,
                "Return Fire ignored its attacker or fired at a bystander");
            int health = Pose(world, Enemy).Health;
            Send(world, Stance(UnitStance.HoldFire));
            NavigationChecks.Check(Advance(world, 25, w => Pose(w).Current == First) &&
                Pose(world, Enemy).Health == health && Pose(world, Other).Health == 500, "Hold Fire fired or lost the interrupted waypoint");
            NavigationChecks.Check(Advance(world, 25, w => Pose(w).Current == Origin), "Hold Fire reset the patrol route");
        });
    }
}
