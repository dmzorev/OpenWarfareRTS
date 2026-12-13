using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class StanceChecks
{
    private static readonly EntityId Guard = new(1), Enemy = new(2), Ward = new(3), Other = new(4);
    private static readonly WorldPosition Start = new(2048, 4096), Post = new(8192, 4096);

    private static UnitDefinition Fighter(string id, bool movingFire = false, int range = 1024, int? guard = 4096,
        int cooldown = 3, int damage = 8, int? acquire = null) =>
        new(id, 500, ["idle", "move", "fire"], weapons: [new("main", new(range, acquire ?? range, damage, cooldown, 0), FireWhileMoving: movingFire)],
            guardRadius: guard);

    private static SimulationWorld World(params UnitDefinition[] types) => new(types, 32768, 16384, tickRate: 10, speedPerTick: 512);

    private static WorldCommand Order(CommandKind kind, EntityId actor, WorldPosition point = default, EntityId target = default, bool queued = false) =>
        new(0, 0, 0, kind, actor, point, TargetEntity: target, Queued: queued);

    private static WorldCommand Stance(UnitStance stance, params EntityId[] actors) =>
        SimulationSession.StanceCommand(new(actors), stance);

    private static void Send(SimulationWorld w, params WorldCommand[] commands) =>
        w.Step(commands.Select((c, i) => c.WithStamp(w.Tick + 1, 0, i + 1)).ToArray());

    private static EntityPose Pose(SimulationWorld w, EntityId id) => Poses(w).Single(p => p.Id == id);
    private static bool Fired(SimulationWorld w, EntityId source, EntityId target) =>
        w.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == source && e.TargetEntity == target);

    private static bool Advance(SimulationWorld w, int ticks, Func<SimulationWorld, bool> condition)
    {
        for (int i = 0; i < ticks; i++)
        {
            w.Step();
            if (condition(w)) return true;
        }
        return false;
    }

    private sealed class GuardPostsOnly : OrderHandler
    {
        public override bool StartAt(in OrderExecution actor, WorldPosition point) =>
            BuiltIn(UnitActionKind.Defend).StartAt(actor, point);
        public override void Advance(in OrderExecution actor)
        {
            if (!actor.Moving) actor.SetPhase(OrderPhase.Holding);
        }
    }

    private sealed class FollowUntilPassive : OrderHandler
    {
        public override bool StartOn(in OrderExecution actor, EntityId target) =>
            actor.TryGetTarget(out _, out _, out uint owner) && owner == actor.Owner ? actor.Halt() : actor.Reject();

        public override void Advance(in OrderExecution actor) => actor.SetPhase(OrderPhase.Holding);

        public override void OnStanceChanged(in OrderExecution actor, UnitStance previous)
        {
            if (actor.PolicyFor(previous).Automatic && !actor.Policy.Automatic) actor.Complete();
        }
    }

    public static void Run(Action<string, Action> test)
    {
        test("Stances: the active handler owns stance transitions and releases its queue after restore", () =>
        {
            const UnitStance passive = (UnitStance)17;
            var policies = CombatStances.Standard.With(passive, new(Pursuit.None, AutomaticFire.Disabled));
            var rules = new GameplayMechanics
            {
                Stances = policies,
                Orders = new Dictionary<UnitActionKind, GameplayRegistration<OrderHandler>>
                {
                    [UnitActionKind.Follow] = new("test.follow-until-passive", 1, static () => new FollowUntilPassive())
                }
            };
            SimulationWorld Create()
            {
                var world = SimulationWorld.CreateWithMechanics(rules, [Fighter("guard")], 32768, 16384);
                world.AddInitialUnit(0, Start, 1);
                world.AddInitialUnit(0, Post, 1);
                return world;
            }

            using var game = Create();
            Send(game, Order(CommandKind.Follow, Guard, target: new(2)),
                Order(CommandKind.Move, Guard, Post, queued: true));
            NavigationChecks.Check(Pose(game, Guard).Order is { Phase: OrderPhase.Holding, QueuedCount: 1 },
                "The replacement did not read its target or retain the queued move");
            using var restored = SimulationWorld.RestoreSnapshot(game.CaptureSnapshot(), Create);
            foreach (var world in new[] { game, restored })
            {
                Send(world, SimulationSession.StanceCommand(new([Guard]), passive, policies));
                NavigationChecks.Check(Pose(world, Guard) is { Stance: passive, Order: { Kind: UnitActionKind.Move, QueuedCount: 0 } }
                    && Pose(world, Guard).Current.X > Start.X, "The custom stance transition did not release its queued move");
            }
            NavigationChecks.Check(game.Report() == restored.Report(), "Handler activation after restore changed the state hash");
        });

        test("Stances: game-local policy and replaced order survive replay and do not leak across worlds", () =>
        {
            const UnitStance passive = (UnitStance)16;
            var policies = CombatStances.Standard.With(passive, new(Pursuit.None, AutomaticFire.Disabled))
                .With(UnitStance.Aggressive, new(Pursuit.None, AutomaticFire.Disabled));
            var rules = new GameplayMechanics
            {
                Stances = policies,
                Orders = new Dictionary<UnitActionKind, GameplayRegistration<OrderHandler>>
                {
                    [UnitActionKind.Defend] = new("test.posts", 1, () => new GuardPostsOnly())
                }
            };
            SimulationWorld Create(GameplayMechanics mechanics)
            {
                var world = SimulationWorld.CreateWithMechanics(mechanics, [Fighter("guard"), new("enemy", 500)],
                    32768, 16384, tickRate: 10, speedPerTick: 512);
                world.AddInitialUnit(0, Start, 1);
                world.AddInitialUnit(1, new(Start.X + 768, Start.Y), 2);
                return world;
            }

            using var game = Create(rules);
            using var standard = Create(new());
            using var onlyPolicies = Create(new() { Stances = policies });
            NavigationChecks.Check(onlyPolicies.Report().StateHash != standard.Report().StateHash, "Stances were absent from the hash");
            NavigationChecks.Check(game.Report().StateHash != onlyPolicies.Report().StateHash, "Order replacement was absent from the hash");
            Send(standard, Stance(UnitStance.Aggressive, Guard));
            Send(game, Stance(UnitStance.Aggressive, Guard));
            for (int tick = 0; tick < 8; tick++) { standard.Step(); game.Step(); }
            NavigationChecks.Check(Pose(standard, Enemy).Health < 500 && Pose(game, Enemy).Health == 500,
                "The stance replacement was ignored or shared");
            Send(game, SimulationSession.StanceCommand(new([Guard]), passive, policies),
                Order(CommandKind.Defend, Guard, Post), Order(CommandKind.Move, Guard, Start, queued: true));
            Send(game, Order(CommandKind.Defend, Guard, target: Enemy));
            NavigationChecks.Check(Pose(game, Guard) is { Stance: passive, Order: { Kind: UnitActionKind.Defend, QueuedCount: 1 } } &&
                game.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder),
                "A rejected entity target replaced a point order or its queue");
            using var restored = SimulationWorld.RestoreSnapshot(game.CaptureSnapshot(), () => Create(rules));
            for (int i = 0; i < 20; i++) { game.Step(); restored.Step(); }
            NavigationChecks.Check(Pose(game, Guard).Current == Post && Pose(game, Guard).Order.Phase == OrderPhase.Holding &&
                game.Report().StateHash == restored.Report().StateHash, "Custom order did not advance identically after restore");
        });

        test("Stances: Defend acquires around the destination immediately and keeps an intercepted enemy only within 2R", () =>
        {
            foreach (var stance in new[] { UnitStance.Aggressive, UnitStance.Defensive })
            {
                using var w = World(Fighter("guard"), new("enemy", 500));
                w.AddInitialUnit(0, Start, 1);
                w.AddInitialUnit(1, new(Post.X, Post.Y + 4352), 2);
                Send(w, Stance(stance, Guard), Order(CommandKind.Defend, Guard, Post));
                NavigationChecks.Check(Pose(w, Guard).Order.Target == default, "Defend acquired a new target outside R");
                Send(w, Order(CommandKind.Move, Enemy, new(Post.X, Post.Y + 2048)));
                NavigationChecks.Check(Advance(w, 6, world => Pose(world, Guard).Order.Target == Enemy) &&
                    Pose(w, Guard).Current.X < Post.X, "Defend waited for arrival before intercepting a visible enemy");
                Send(w, Order(CommandKind.Move, Enemy, new(Post.X, Post.Y + 12000)));
                NavigationChecks.Check(Advance(w, 17, world => Pose(world, Enemy).Current.Y > Post.Y + 4096 &&
                    Pose(world, Guard).Order.Target == Enemy), "Existing pursuit stopped at acquisition radius R");
                NavigationChecks.Check(Advance(w, 50, world => Pose(world, Guard) is { Current: var at, Order.Phase: OrderPhase.Holding } && at == Post)
                    && Pose(w, Guard).Order.Target == default, "Defend did not break pursuit at 2R and return to the post");
            }
        });

        test("Stances: Defend falls back to weapon range and can leave the queue at a safe boundary", () =>
        {
            using var w = World(Fighter("guard", guard: null, acquire: 4096), new("enemy", 500));
            w.AddInitialUnit(0, Start, 1);
            w.AddInitialUnit(1, new(Post.X, Post.Y + 1500), 2);
            var next = new WorldPosition(10000, 2048);
            Send(w, Order(CommandKind.Defend, Guard, Post), Order(CommandKind.Move, Guard, next, queued: true));
            NavigationChecks.Check(Pose(w, Guard).Order.QueuedCount == 1 && Pose(w, Guard).Order.Target == default,
                "Defend used AcquireRange instead of WeaponRange or dropped the queued order");
            NavigationChecks.Check(Advance(w, 40, world => Pose(world, Guard).Current == next) && Pose(w, Enemy).Health == 500,
                "A queued order did not start after reaching the guarded point");
        });

        test("Stances: Defend picks a compatible mount and runs a queued order immediately after interception", () =>
        {
            var guard = new UnitDefinition("guard", 500, ["idle", "move", "fire"], weapons: [
                new("short", new(1024, 1024, 1, 3, 0, modifiers: new Dictionary<string, int> { ["Steel"] = 0 })),
                new("long", new(4096, 4096, 500, 3, 0))
            ]);
            using var w = World(guard, new("enemy", 500, armor: "Steel"));
            w.AddInitialUnit(0, Start, 1);
            w.AddInitialUnit(1, new(Post.X, Post.Y + 3300), 2);
            var next = new WorldPosition(2048, 8000);
            Send(w, Order(CommandKind.Defend, Guard, Post), Order(CommandKind.Move, Guard, next, queued: true));
            NavigationChecks.Check(Pose(w, Guard).Order.Target == Enemy, "The short incompatible mount masked the long mount");
            NavigationChecks.Check(Advance(w, 45, world => Pose(world, Guard).Current == next) && w.Count == 1,
                "The queued Move failed to start after the interception");
        });

        test("Stances: Defend following a hostile actor may choose a nearer enemy and resume after combat", () =>
        {
            using var w = World(Fighter("guard"), new("enemy", 500));
            w.AddInitialUnit(0, Start, 1);
            w.AddInitialUnit(1, Post, 2);
            w.AddInitialUnit(1, new(6144, 4096), 2);
            Send(w, Order(CommandKind.Defend, Guard, target: Enemy));
            NavigationChecks.Check(Pose(w, Guard).Order is { Kind: UnitActionKind.Defend, Target: var target } && target == Ward,
                "Defend on an enemy concentrated fire on the anchor instead of the nearer enemy");
            Send(w, Stance(UnitStance.HoldFire, Guard), Order(CommandKind.Move, Enemy, new(13500, 4096)));
            NavigationChecks.Check(Advance(w, 42, world => Pose(world, Guard).Current.X >= 12500 &&
                    Pose(world, Guard).Order.Phase == OrderPhase.Holding) && Pose(w, Enemy).Health == 500,
                "Changing stance canceled Guard or let it continue firing");
        });

        test("Stances: switching to Maintain Formation releases the pursuit and restores the route", () =>
        {
            foreach (var kind in new[] { CommandKind.Defend, CommandKind.AttackMove })
            {
                using var w = World(Fighter("guard", movingFire: true), new("enemy", 500));
                w.AddInitialUnit(0, Start, 1);
                w.AddInitialUnit(1, new(5400, 6200), 2);
                Send(w, Stance(UnitStance.Aggressive, Guard), Order(kind, Guard, Post));
                NavigationChecks.Check(Pose(w, Guard).Order.Phase == OrderPhase.Approaching ||
                    Advance(w, 4, world => Pose(world, Guard).Order.Phase == OrderPhase.Approaching),
                    $"{kind} did not start pursuing a target off the route");
                Send(w, Stance(UnitStance.MaintainFormation, Guard));
                NavigationChecks.Check(Advance(w, 30, world => Pose(world, Guard).Current == Post) &&
                    Pose(w, Enemy).Health == 500, $"Switching stance kept pursuing or lost the {kind} route");
            }
        });

        test("Stances: Move and Follow fire on the move only with an eligible mount and stance", () =>
        {
            foreach (var stance in Enum.GetValues<UnitStance>())
            foreach (var kind in new[] { CommandKind.Move, CommandKind.Follow })
            foreach (bool movingFire in new[] { false, true })
            {
                using var w = World(Fighter("guard", movingFire, range: 2048), new("target", 500));
                w.AddInitialUnit(0, Start, 1);
                w.AddInitialUnit(1, new(5500, 5120), 2);
                w.AddInitialUnit(1, Post, 1);
                Send(w, Stance(stance, Guard), Order(kind, Guard, Post, kind == CommandKind.Follow ? Ward : default));
                bool fired = Advance(w, 9, world => Pose(world, Enemy).Health < 500);
                NavigationChecks.Check(fired == (movingFire && stance is not (UnitStance.ReturnFire or UnitStance.HoldFire)),
                    $"Incorrect incidental fire during {kind} under {stance} with FireWhileMoving={movingFire}");
                while (w.Tick < 10) w.Step();
                NavigationChecks.Check(Pose(w, Guard).Current == new WorldPosition(Start.X + 5120, Start.Y), "Incidental fire interrupted the movement");
            }
        });

        test("Stances: Return Fire answers a recent attacker of the guarded ally but ignores bystanders", () =>
        {
            using var w = World(Fighter("guard", range: 4096), Fighter("enemy", range: 4096, guard: 0, cooldown: 200), new("ward", 500));
            w.AddInitialUnit(0, Start, 1);
            w.AddInitialUnit(1, new(4500, 4096), 2);
            w.AddInitialUnit(2, new(3500, 5000), 1);
            w.AddInitialUnit(2, new(2700, 4300), 2);
            Send(w, Stance(UnitStance.ReturnFire, Guard), Stance(UnitStance.HoldFire, Enemy), Order(CommandKind.Defend, Guard, target: Ward));
            NavigationChecks.Check(!Advance(w, 6, world => Fired(world, Guard, Enemy) || Fired(world, Guard, Other)), "Return Fire acquired an unprovoked target");
            Send(w, Order(CommandKind.AttackTarget, Enemy, target: Ward));
            NavigationChecks.Check(Fired(w, Enemy, Ward), "Test attacker did not hit the ward");
            NavigationChecks.Check(Advance(w, 8, world => Fired(world, Guard, Enemy)) && Pose(w, Other).Health == 500,
                "Return Fire did not answer the attack on the guarded ally or attacked the bystander");
        });

        test("Stances: Return Fire answers while moving and preserves the destination", () =>
        {
            using var w = World(Fighter("guard", movingFire: true, range: 2048),
                Fighter("enemy", range: 4096, guard: 0, cooldown: 200), new("bystander", 500));
            w.AddInitialUnit(0, Start, 1);
            w.AddInitialUnit(1, new(4800, 4096), 2);
            w.AddInitialUnit(2, new(3100, 4300), 2);
            Send(w, Stance(UnitStance.ReturnFire, Guard), Stance(UnitStance.HoldFire, Enemy),
                Order(CommandKind.Move, Guard, Post), Order(CommandKind.AttackTarget, Enemy, target: Guard));
            NavigationChecks.Check(Fired(w, Enemy, Guard), "Test attacker did not hit the moving unit");
            NavigationChecks.Check(Advance(w, 6, world => Fired(world, Guard, Enemy) &&
                Pose(world, Guard).Current != Pose(world, Guard).Previous), "Return Fire did not answer during movement");
            NavigationChecks.Check(Advance(w, 15, world => Pose(world, Guard).Current == Post) &&
                Pose(w, Ward).Health == 500, "Return Fire took a bystander or interrupted the explicit move");
        });

        test("Stances: Return Fire memory survives snapshots and expires after ten seconds away", () =>
        {
            static SimulationWorld Create()
            {
                var world = World(Fighter("guard", range: 2048), Fighter("enemy", range: 4096, guard: 0, cooldown: 200));
                world.AddInitialUnit(0, Start, 1);
                world.AddInitialUnit(1, new(5000, 4096), 2);
                return world;
            }
            using var w = Create();
            _ = w.CaptureSnapshot();
            Send(w, Stance(UnitStance.ReturnFire, Guard), Stance(UnitStance.HoldFire, Enemy),
                Order(CommandKind.AttackTarget, Enemy, target: Guard));
            NavigationChecks.Check(Fired(w, Enemy, Guard), "Test attacker did not hit");
            Send(w, Order(CommandKind.Move, Enemy, new(3000, 4096)));
            using var restored = SimulationWorld.RestoreSnapshot(w.CaptureSnapshot(), Create);
            for (int i = 0; i < 7; i++)
            {
                w.Step();
                restored.Step();
                NavigationChecks.Check(restored.Report().StateHash == w.Report().StateHash, "Restore diverged with an active Return Fire memory");
            }
            NavigationChecks.Check(Pose(w, Enemy).Health < 500, "Return Fire forgot an attacker before it got in range");
            Send(w, Order(CommandKind.Move, Enemy, new(9000, 4096)));
            Advance(w, 118, _ => false);
            int health = Pose(w, Enemy).Health;
            Send(w, Order(CommandKind.Move, Enemy, new(3000, 4096)));
            Advance(w, 26, _ => false);
            NavigationChecks.Check(Pose(w, Enemy).Health == health, "Expired attacker was still eligible");
        });

        test("Stances: Defensive returns to its Idle anchor, Aggressive stays, and Maintain Formation never pursues", () =>
        {
            foreach (var stance in new[] { UnitStance.Aggressive, UnitStance.Defensive, UnitStance.MaintainFormation })
            {
                using var w = World(Fighter("guard", damage: 500), new("enemy", 100));
                w.AddInitialUnit(0, Start, 1);
                w.AddInitialUnit(1, new(4700, 4096), 2);
                Send(w, Stance(stance, Guard), Order(CommandKind.Stop, Guard));
                Advance(w, 30, _ => false);
                NavigationChecks.Check((Pose(w, Guard).Current == Start) == (stance != UnitStance.Aggressive) &&
                    (w.Count == 2) == (stance == UnitStance.MaintainFormation), $"Wrong Idle movement under {stance}");
            }
        });

        test("Stances: Attack-Move exempts unarmed facilities in Defensive and Maintain Formation, but direct Attack ignores Hold Fire", () =>
        {
            foreach (var stance in new[] { UnitStance.Aggressive, UnitStance.Defensive, UnitStance.MaintainFormation, UnitStance.HoldFire })
            {
                using var w = World(Fighter("guard", range: 2500),
                    new("factory", 500, movable: false, footprint: new(1, 1, [new(0, 0, new(false))])),
                    new("truck", 500));
                w.AddInitialUnit(0, Start, 1);
                w.AddInitialUnit(1, new(4096, 3072), 2);
                w.AddInitialUnit(2, new(5200, 4700), 2);
                Send(w, Stance(stance, Guard), Order(CommandKind.AttackMove, Guard, Post));
                Advance(w, 15, _ => false);
                NavigationChecks.Check((Pose(w, Enemy).Health < 500) == (stance == UnitStance.Aggressive), $"Incorrect factory filter under {stance}");
                if (stance is UnitStance.Defensive or UnitStance.MaintainFormation)
                    NavigationChecks.Check(Pose(w, Ward).Health < 500, "The filter exempted an unarmed mobile unit");
                if (stance != UnitStance.HoldFire) continue;
                Send(w, Order(CommandKind.AttackTarget, Guard, target: Enemy));
                NavigationChecks.Check(Advance(w, 25, world => Pose(world, Enemy).Health < 500) && Pose(w, Guard).Stance == stance,
                    "Hold Fire blocked a direct Attack or was reset by it");
            }
        });

        test("Stances: Defend with Hold Fire still autocasts repair on the ward, unlike Follow", () =>
        {
            foreach (var order in new[] { CommandKind.Defend, CommandKind.Follow })
            {
                var repair = new UnitDefinition("repair", 500, ["idle", "move", "fire"], weapon: new(3072, 3072, 8, 3, 0, effect: WeaponEffect.Repair),
                    abilities: [new("repair", "main", AutoCast: true)]);
                using var w = World(repair, Fighter("enemy", range: 4096, guard: 0, cooldown: 200), new("ward", 500));
                w.AddInitialUnit(0, Start, 1);
                w.AddInitialUnit(1, new(5800, 4096), 2);
                w.AddInitialUnit(2, new(4000, 4096), 1);
                Send(w, Stance(UnitStance.HoldFire, Guard, Enemy), Order(order, Guard, target: Ward),
                    Order(CommandKind.AttackTarget, Enemy, target: Ward));
                NavigationChecks.Check(Pose(w, Ward).Health < 500, "Test attacker did not damage the ward");
                Advance(w, 12, _ => false);
                NavigationChecks.Check((Pose(w, Ward).Health == 500) == (order == CommandKind.Defend), "Guard ward repair did not respect the order");
            }
        });
    }
}
