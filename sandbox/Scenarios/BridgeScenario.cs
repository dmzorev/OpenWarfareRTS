using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Samples;

internal static class BridgeScenario
{
    private const int Width = 21, Depth = 15, Size = 1024, RiverStart = 9, RiverEnd = 12;
    private static WorldPosition Cell(int x, int y, int elevation = 0) => new(x * Size + Size / 2, y * Size + Size / 2, elevation);
    private static readonly WorldPosition Start = Cell(2, 7), Goal = Cell(17, 7);
    private static readonly UnitDefinition[] Types =
    [
        new("ground", 100),
        new("bridge-control", 100, movable: false),
        new("helicopter", 100, flight: new(speed: 512)),
        new("attacker", 100, ["idle", "move", "fire"], weapon: new(3072, 3072, 100, 1000, 0)),
        new("engineer", 100, ["idle", "move", "fire"], weapon: new(3072, 3072, 40, 2, 0, effect: WeaponEffect.Repair)),
        new("wide-ground", 100, body: BodyShape.Box(256, 1600))
    ];

    internal sealed record DetourResult(int OpenRevision, int ClosedRevision, int RestoredRevision, int WarmFields,
        int ReusedFields, int ClosedFields, int RestoredFields, int DetourCrossingRow, int RestoredCrossingRow, string Hash);
    internal sealed record CollapseResult(uint[] LostOnDeck, uint AirborneSurvivor, uint LandedAfterRepair,
        long CollapseTick, long RepairTick, long ArrivalTick, string Hash);

    internal static DetourResult VerifyDetour(int workers, bool reverseJobs)
    {
        using var world = Create(true, workers, reverseJobs, out var bridge);
        var mover = world.AddInitialUnit(0, Start, 1);
        var attacker = world.AddInitialUnit(3, Cell(5, 2), 1);
        var engineer = world.AddInitialUnit(4, Cell(7, 1), 1);
        var originalGrid = world.NavigationGrid!;
        Step(world, CommandKind.Move, mover, position: Goal);
        int warmFields = world.NavigationBuiltFields;
        Check(warmFields > 0, "The open bridge route did not warm a distance field.");
        world.Step();
        int reusedFields = world.NavigationBuiltFields;
        Check(reusedFields == 0, "The next tick did not reuse the ready field.");

        Step(world, CommandKind.AttackTarget, attacker, target: bridge);
        int closedRevision = world.NavigationGrid!.Revision;
        Check(closedRevision > originalGrid.Revision && HasEvent(world, WorldEventKind.BridgeCollapsed, bridge),
            "An explicit attack did not collapse the neutral bridge.");
        Check(!originalGrid.IsBlocked(originalGrid.CellAt(Cell(10, 4))) && world.NavigationGrid.IsBlocked(originalGrid.CellAt(Cell(10, 4))),
            "Closing the bridge failed to preserve a previously acquired grid.");
        world.Step();
        int closedFields = world.NavigationBuiltFields;
        Check(closedFields > 0, "The active order used stale fields after collapse.");
        int detour = CrossAndArrive(world, mover);
        Check(detour is 12 or 13, $"Expected the southern detour, crossed row {detour}.");

        Step(world, CommandKind.Move, mover, position: Cell(18, 9));
        Until(world, () => Pose(world, mover).Current == Cell(18, 9), "First unit did not clear the exit.");
        Step(world, CommandKind.Spawn, position: Start, owner: 1);
        var second = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.Spawned).Entity;
        Step(world, CommandKind.Move, second, position: Goal);
        Check(world.NavigationBuiltFields == 0, "The same destination did not reuse the field for the closed bridge.");

        Step(world, CommandKind.RepairTarget, engineer, target: bridge);
        Until(world, () => HasEvent(world, WorldEventKind.BridgeRestored, bridge), "Engineer did not restore the bridge.");
        int restoredRevision = world.NavigationGrid!.Revision;
        Check(restoredRevision > closedRevision && world.TryGetBridge(bridge, out bool open) && open,
            "Repair did not commit an open revision.");
        world.Step();
        int restoredFields = world.NavigationBuiltFields;
        Check(restoredFields > 0, "The closed-map distance field survived restoration.");
        int crossing = CrossAndArrive(world, second);
        Check(crossing is >= 3 and <= 5, $"The restored route skipped the deck and crossed row {crossing}.");
        return new(originalGrid.Revision, closedRevision, restoredRevision, warmFields, reusedFields,
            closedFields, restoredFields, detour, crossing, world.Report().StateHash);
    }

    internal static CollapseResult VerifyCollapse(int workers, bool reverseJobs)
    {
        using var world = CreateCollapse(workers, reverseJobs, out var bridge, out var mover, out var ground,
            out var partiallyOnDeck, out var bank, out var landed, out var airborne, out var landing, out var engineer);
        Check(world.BridgeSupportOf(ground) == bridge && world.BridgeSupportOf(partiallyOnDeck) == bridge &&
            world.BridgeSupportOf(landed) == bridge && world.BridgeSupportOf(bank) == default &&
            world.BridgeSupportOf(airborne) == default, "The bridge did not distinguish bodies on the deck, the bank and the air.");
        world.Step([new(1, 0, 1, CommandKind.Move, mover, Goal),
            new(1, 0, 2, CommandKind.Land, landing, Cell(10, 3))]);
        world.Step([new(2, 0, 1, CommandKind.Destroy, bridge),
            new(2, 0, 2, CommandKind.RepairTarget, engineer, TargetEntity: bridge)]);
        long collapsed = world.Tick;
        var losses = world.Events.ToArray().Where(e => e.Kind == WorldEventKind.Destroyed).Select(e => e.Entity.Value).ToArray();
        Check(losses.SequenceEqual(new[] { ground.Value, partiallyOnDeck.Value, landed.Value }.Order()),
            "Collapse did not remove exactly the supported bodies in ID order.");
        Check(Pose(world, bridge).Health == 0 && Pose(world, mover).Order.Phase == OrderPhase.Waiting &&
            Pose(world, mover).Order.Destination == Goal &&
            Pose(world, airborne).Flight.Airborne && Pose(world, bank).Current == Cell(8, 4),
            "Collapse affected the wrong actor, lost the order, or repaired in the same tick.");
        var waiting = Pose(world, mover).Current;
        Step(world, CommandKind.Stop, engineer);
        for (int i = 0; i < 20; i++) world.Step();
        Check(Pose(world, mover).Current == waiting && Pose(world, mover).Order.Phase == OrderPhase.Waiting &&
            Pose(world, landing).Current.Elevation > 0 && !world.TryGetFlight(landed, out _),
            "A mover or aircraft entered the closed deck.");

        Step(world, CommandKind.UnblockCell, position: Cell(10, 4));
        Check(world.NavigationGrid!.IsBlocked(world.NavigationGrid.CellAt(Cell(10, 4))), "A terrain command bypassed a closed bridge.");
        Step(world, CommandKind.Move, airborne, position: Cell(15, 4));
        Until(world, () => Pose(world, airborne).Current.X == Cell(15, 4).X, "Airborne crossing depended on the bridge.");

        int closedRevision = world.NavigationGrid.Revision;
        Step(world, CommandKind.RepairTarget, engineer, target: bridge);
        Until(world, () => Pose(world, bridge).Health is > 0 and < 100, "Expected a partially repaired bridge.");
        Check(world.TryGetBridge(bridge, out bool stillOpen) && !stillOpen &&
            world.NavigationGrid.Revision == closedRevision, "A partial repair changed the crossing revision.");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () =>
            CreateCollapse(workers, reverseJobs, out _, out _, out _, out _, out _, out _, out _, out _, out _));
        Check(restored.Report() == world.Report(), "Snapshot lost the closed bridge, work or waiting order.");
        int repairs = 0;
        long repairTick = 0;
        for (int i = 0; i < 120; i++)
        {
            world.Step();
            restored.Step();
            Check(restored.Report() == world.Report() && restored.Events.SequenceEqual(world.Events), $"Restored bridge world diverged at tick {world.Tick}.");
            if (HasEvent(world, WorldEventKind.BridgeRestored, bridge)) { repairs++; repairTick = world.Tick; }
            if (Pose(world, mover).Current == Goal && Pose(world, landing).Flight.Phase == FlightPhase.Landed) break;
        }
        Check(repairs == 1 && Pose(world, mover).Current == Goal && world.BridgeSupportOf(landing) == bridge,
            "Repair did not resume the order and allow landing on the restored deck.");
        return new(losses, airborne.Value, landing.Value, collapsed, repairTick, world.Tick, world.Report().StateHash);
    }

    internal static void VerifyClearance(int workers, bool reverseJobs)
    {
        using var world = Create(false, workers, reverseJobs, out var bridge);
        var wide = world.AddInitialUnit(5, Start, 1);
        int intactRevision = world.NavigationGrid!.Revision;
        Step(world, CommandKind.Move, wide, position: Goal);
        for (int i = 0; i < 50; i++) world.Step();
        Check(Pose(world, wide).Current.X < RiverStart * Size && world.BridgeSupportOf(wide) == default,
            "A unit wider than the deck crossed the river.");
        Step(world, CommandKind.Destroy, bridge);
        int ruinedRevision = world.NavigationGrid.Revision;
        Step(world, CommandKind.Destroy, bridge);
        Check(ruinedRevision > intactRevision && ruinedRevision == world.NavigationGrid.Revision &&
            !HasEvent(world, WorldEventKind.BridgeCollapsed, bridge), "A repeated collapse changed topology.");
    }

    internal static (int Fields, string Hash) VerifyMovementBeforeCombat(int workers, bool reverseJobs)
    {
        using var world = Create(true, workers, reverseJobs, out var bridge);
        var approaching = world.AddInitialUnit(0, Cell(8, 4) with { X = RiverStart * Size - 448 }, 1);
        var leaving = world.AddInitialUnit(0, Cell(11, 5) with { X = RiverEnd * Size - 128 }, 1);
        var moverA = world.AddInitialUnit(0, Start, 1);
        var moverB = world.AddInitialUnit(0, Cell(2, 9), 1);
        var attacker = world.AddInitialUnit(3, Cell(5, 2), 1);
        world.Step([new(1, 0, 1, CommandKind.Move, approaching, Cell(14, 4)),
            new(1, 0, 2, CommandKind.Move, leaving, Cell(14, 5)),
            new(1, 0, 3, CommandKind.Move, moverA, Goal),
            new(1, 0, 4, CommandKind.Move, moverB, Cell(17, 9)),
            new(1, 0, 5, CommandKind.AttackTarget, attacker, TargetEntity: bridge)]);
        Check(world.NavigationBuiltFields == 2, "The collapse tick did not exercise two pending fields.");
        Check(HasEvent(world, WorldEventKind.BridgeCollapsed, bridge) && HasEvent(world, WorldEventKind.Destroyed, approaching) &&
            !HasEvent(world, WorldEventKind.Destroyed, leaving) && Pose(world, leaving).Current.X > RiverEnd * Size + 256,
            "Combat collapse did not use committed positions after movement.");
        return (world.NavigationBuiltFields, world.Report().StateHash);
    }

    internal static string VerifyGroup(int workers, bool reverseJobs)
    {
        using var world = Create(false, workers, reverseJobs, out var bridge);
        var first = world.AddInitialUnit(0, Start, 1);
        var second = world.AddInitialUnit(0, Cell(2, 9), 1);
        var engineer = world.AddInitialUnit(4, Cell(7, 1), 1);
        world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: Goal, Recipients: new([first, second]))]);
        var firstGoal = Pose(world, first).Order.Destination;
        var secondGoal = Pose(world, second).Order.Destination;
        Check(firstGoal != secondGoal && firstGoal.X > RiverEnd * Size && secondGoal.X > RiverEnd * Size,
            "The group did not receive two distinct destinations across the river.");
        Step(world, CommandKind.Destroy, bridge);
        Check(Pose(world, first).Order.Phase == OrderPhase.Waiting && Pose(world, second).Order.Phase == OrderPhase.Waiting,
            "Collapse did not hold both group members on the bank.");
        Step(world, CommandKind.RepairTarget, engineer, target: bridge);
        Until(world, () => Pose(world, first).Current == firstGoal && Pose(world, second).Current == secondGoal,
            "The repaired crossing did not resume the group's original destinations.");
        return world.Report().StateHash;
    }

    internal static string VerifyAdmission(int workers, bool reverseJobs, bool alongY)
    {
        const int row = 7;
        using var world = CreateTraffic(workers, reverseJobs, out var first, out var following, out var opposite, out var blocker);
        var firstGoal = Point(17, row);
        var followingGoal = Point(17, row - 2);
        var returnGoal = Point(6, row - 2);
        var oppositeGoal = Point(3, row);
        var start = Pose(world, first).Current;
        Step(world, CommandKind.Move, first, position: firstGoal);
        for (int i = 0; i < 12; i++)
        {
            Check(!OnDeck(first), "Traffic entered a deck with its exit occupied.");
            world.Step();
        }
        Check(Pose(world, first).Order.Destination == firstGoal && Along(Pose(world, first).Current) >= Along(start),
            "Waiting at the bridge changed the order.");
        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Move, blocker, Point(14, row + 2)),
            new(world.Tick + 1, 0, 2, CommandKind.Move, following, followingGoal)]);
        Until(world, () => OnDeck(first), "A cleared exit did not admit its queue.");
        Until(world, () => OnDeck(following), "The follower did not enter the deck.");
        Check(OnDeck(first), "A reversal must start with two actors on the deck.");

        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Stop, first),
            new(world.Tick + 1, 0, 2, CommandKind.Move, opposite, oppositeGoal)]);
        var stopped = Pose(world, first).Current;
        for (int i = 0; i < 16; i++)
        {
            world.Step();
            Check(Pose(world, first).Current == stopped, "The stop order did not leave its occupant on the deck.");
            Check(!OnDeck(opposite), "Stopping on the deck let the opposite stream enter.");
        }
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () =>
            CreateTraffic(1, !reverseJobs, out _, out _, out _, out _));
        bool cleared = false, drained = false;
        Advance([new(world.Tick + 1, 0, 1, CommandKind.Move, first, returnGoal)]);
        for (int i = 0; i < 256; i++)
        {
            if (!cleared && OnDeck(first))
                Check(!OnDeck(opposite), "A reversal on the occupied deck admitted opposing traffic.");
            cleared |= !OnDeck(first);
            drained |= Along(Pose(world, first).Current) > Along(stopped);
            if (Pose(world, first).Current == returnGoal && Pose(world, following).Current == followingGoal &&
                Pose(world, opposite).Current == oppositeGoal)
            {
                Check(drained, "A reversal did not drain the original stream before entering the other direction.");
                return world.Report().StateHash;
            }
            Advance([]);
        }
        throw new InvalidOperationException("The reversing unit or the opposite queue did not reach its goal.");

        void Advance(WorldCommand[] commands)
        {
            world.Step(commands);
            restored.Step(commands);
            Check(restored.Report() == world.Report() && restored.Events.SequenceEqual(world.Events),
                "Snapshot restoration changed a bridge queue.");
        }

        WorldPosition Point(int x, int y) => alongY ? Cell(y, x) : Cell(x, y);
        int Along(WorldPosition point) => alongY ? point.Y : point.X;
        bool OnDeck(EntityId actor)
        {
            int position = Along(Pose(world, actor).Current);
            return position + BodyShape.Default.HalfWidth > RiverStart * Size &&
                position - BodyShape.Default.HalfWidth < RiverEnd * Size;
        }

        SimulationWorld CreateTraffic(int count, bool reverse, out EntityId incoming, out EntityId follower,
            out EntityId other, out EntityId parked)
        {
            GridCell Grid(int x, int y) => alongY ? new(y, x) : new(x, y);
            var river = Enumerable.Range(0, Width).SelectMany(y =>
                Enumerable.Range(RiverStart, RiverEnd - RiverStart).Select(x => Grid(x, y)));
            var grid = new NavigationGrid(Width, Width, river);
            var simulation = new SimulationWorld(Types.Take(2), Width * Size, Width * Size,
                speedPerTick: 256, navigationGrid: grid, navigationWorkers: count, reverseNavigationJobs: reverse,
                players: [new(1, "First"), new(2, "Following")]);
            var bridgeId = simulation.AddInitialUnit(1, Point(7, row - 2));
            simulation.AddInitialBridge(bridgeId, Enumerable.Range(RiverStart, RiverEnd - RiverStart).Select(x => Grid(x, row)));
            incoming = simulation.AddInitialUnit(0, Point(RiverStart - 1, row), 1);
            follower = simulation.AddInitialUnit(0, Point(RiverStart - 2, row), 2);
            other = simulation.AddInitialUnit(0, Point(16, row), 1);
            parked = simulation.AddInitialUnit(0, Point(RiverEnd, row), 1);
            return simulation;
        }
    }

    internal static void VerifyBothBanks()
    {
        foreach (var projectile in new[] { ProjectileKind.Hitscan, ProjectileKind.Cannon, ProjectileKind.Missile, ProjectileKind.Grenade })
            foreach (bool farBank in new[] { false, true })
            {
                var weapon = new WeaponDefinition(2048, 2048, 100, 1000, 0, projectile: projectile,
                    splashRadius: projectile == ProjectileKind.Grenade ? 256 : 0, spatialTrajectory: projectile == ProjectileKind.Missile);
                using var world = CreateCombatCrossing(weapon, out var bridge);
                var attacker = world.AddInitialUnit(1, Cell(farBank ? 18 : 3, 3, 1024), 1);
                var engineer = world.AddInitialUnit(2, Cell(farBank ? 18 : 3, 4, 1024), 1);
                world.SynchronizeVisibility();
                Check(world.IsVisible(1, bridge), "The bridge was hidden on the visible bank.");
                if (farBank)
                    Check(world.Fog!.At(1, Pose(world, bridge).Current) != CellVisibility.Visible, "The far-bank test revealed the original anchor.");
                Step(world, CommandKind.AttackTarget, attacker, target: bridge);
                Until(world, () => world.TryGetBridge(bridge, out bool open) && !open, $"{projectile} failed to collapse the bridge from the chosen bank.");
                Check(OnBank(Pose(world, attacker)), "The attacker crossed the bridge to reach the other bank.");
                Step(world, CommandKind.RepairTarget, engineer, target: bridge);
                Until(world, () => world.TryGetBridge(bridge, out bool open) && open, "The engineer failed to repair the bridge from the chosen bank.");
                Check(OnBank(Pose(world, engineer)), "The engineer switched banks before completing the repair.");

                bool OnBank(EntityPose pose) => farBank ? pose.Current.X >= 16 * Size : pose.Current.X < 6 * Size;
            }
    }

    internal static void VerifyDeckCombat()
    {
        foreach (var projectile in new[] { ProjectileKind.Hitscan, ProjectileKind.Cannon, ProjectileKind.Missile })
        {
            var weapon = new WeaponDefinition(3072, 3072, 20, 20, 0, projectile: projectile,
                spatialTrajectory: projectile == ProjectileKind.Missile);
            using var world = CreateCombatCrossing(weapon, out var bridge);
            var deck = world.AddInitialUnit(1, Cell(16, 4, 1024), 1);
            var shore = world.AddInitialUnit(1, Cell(17, 3, 1024), 2);
            Step(world, CommandKind.Move, deck, position: Cell(12, 4, 1024));
            Until(world, () => Pose(world, deck).Current.X < 16 * Size, "The unit did not start crossing the deck.");
            var stopped = Pose(world, deck).Current;
            Step(world, CommandKind.Stop, deck);
            Check(Pose(world, deck).Current == stopped && world.BridgeSupportOf(deck) == bridge, "Stop moved the unit off the deck.");
            var goal = Cell(15, 4, 1024);
            Step(world, CommandKind.Move, deck, position: goal);
            Until(world, () => Pose(world, deck).Current == goal && world.MovingCount == 0, "Move did not stop on the deck.");
            Check(world.BridgeSupportOf(deck) == bridge, "The stopping point was moved off the deck.");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.HoldPosition, deck),
                new(world.Tick + 1, 0, 2, CommandKind.AttackTarget, shore, TargetEntity: deck)]);
            Until(world, () => Pose(world, deck).Health < 100 && Pose(world, shore).Health < 100,
                $"{projectile} did not hit in both directions between the deck and bank.");
            Check(Pose(world, deck).Current == goal && Pose(world, deck).Order.Kind == UnitActionKind.HoldPosition &&
                world.TryGetBridge(bridge, out bool open) && open && Pose(world, bridge).Health == 100,
                "Combat displaced the holding unit or damaged its supporting bridge.");
        }
    }

    internal static void VerifyUnderpass()
    {
        using var world = CreateCrossing(out var bridge, out var above, out var below);
        var top = UnderpassScenario.Point(10.5f, 8.5f, UnderpassScenario.DeckLevel);
        var floor = top with { Elevation = 0 };
        world.Step([new(1, 0, 1, CommandKind.Move, above, top), new(1, 0, 2, CommandKind.Move, below, floor)]);
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => CreateCrossing(out _, out _, out _));
        for (int i = 0; i < 50 && (Pose(world, above).Current != top || Pose(world, below).Current != floor); i++)
        {
            world.Step(); restored.Step();
            Check(world.Report() == restored.Report(), "Restoring a lower route changed its simulation.");
        }
        Check(Pose(world, above).Current == top && Pose(world, below).Current == floor &&
            Pose(world, below).UnderBridge && !Pose(world, above).UnderBridge &&
            world.TryGetConditions(below, out var conditions) && conditions.HasFlag(GameplayConditions.UnderBridge) &&
            world.BridgeSupportOf(above) == bridge && world.BridgeSupportOf(below) == default,
            "The two units did not stop independently at the same ground coordinates.");
        var upperExit = UnderpassScenario.Point(15.5f, 8.5f, UnderpassScenario.DeckLevel);
        var exit = UnderpassScenario.Point(10.5f, 12.5f);
        restored.Step([new(restored.Tick + 1, 0, 1, CommandKind.Move, above, upperExit),
            new(restored.Tick + 1, 0, 2, CommandKind.Move, below, exit)]);
        Until(restored, () => Pose(restored, above).Current == upperExit && Pose(restored, below).Current == exit,
            "The two crossings did not reach their respective exits.");
        Check(!Pose(restored, below).UnderBridge, "The covered state survived exit from an intact underpass.");
        Step(world, CommandKind.Destroy, bridge);
        Check(HasEvent(world, WorldEventKind.Destroyed, above) && Pose(world, below).Current == floor && !Pose(world, below).UnderBridge,
            "Collapsing the upper deck affected the lower route or left its visual condition enabled.");
        Step(world, CommandKind.Move, below, position: exit);
        Until(world, () => Pose(world, below).Current == exit, "The lower route failed after collapse.");
        Step(world, CommandKind.RepairTarget, new(4), target: bridge);
        Until(world, () => world.TryGetBridge(bridge, out bool open) && open, "The upper deck failed to reopen.");
        Step(world, CommandKind.Move, below, position: floor);
        Until(world, () => Pose(world, below).Current == floor && Pose(world, below).UnderBridge,
            "Repair interfered with reentry into the lower crossing.");

        static SimulationWorld CreateCrossing(out EntityId bridge, out EntityId above, out EntityId below)
        {
            var world = UnderpassScenario.Create([Types[1], Types[0], Types[4]], 0, out bridge, fog: false);
            above = world.AddInitialUnit(1, UnderpassScenario.Point(5.5f, 8.5f, UnderpassScenario.DeckLevel), 1);
            below = world.AddInitialUnit(1, UnderpassScenario.Point(10.5f, 4.5f), 1);
            world.AddInitialUnit(2, UnderpassScenario.Point(6.5f, 9.5f, UnderpassScenario.DeckLevel), 1);
            return world;
        }
    }

    internal static void VerifyUnderpassCombat()
    {
        var top = UnderpassScenario.Point(10.5f, 8.5f, UnderpassScenario.DeckLevel);
        var lower = top with { Elevation = 0 };
        var beneath = UnderpassScenario.Point(12.5f, 8.5f);
        var outside = UnderpassScenario.Point(10.5f, 4.5f);
        var cliff = UnderpassScenario.Point(17.375f, 8.5f, UnderpassScenario.CliffLevel);
        var openCliff = cliff with { Y = outside.Y };
        foreach (var projectile in new[] { ProjectileKind.Hitscan, ProjectileKind.Cannon })
        {
            CheckCombat(top, lower, expected: false, projectile, fog: true);
            CheckCombat(cliff, lower, expected: false, projectile, fog: true);
            CheckCombat(top, lower, expected: false, projectile, fog: false);
            CheckCombat(lower, beneath, expected: true, projectile, fog: true);
            CheckCombat(lower, outside, expected: true, projectile, fog: true);
            CheckCombat(openCliff, outside, expected: false, projectile, fog: true, visible: true);
            CheckCombat(openCliff, lower, expected: false, projectile, fog: true, visible: true);
        }

        static void CheckCombat(WorldPosition from, WorldPosition to, bool expected, ProjectileKind projectile, bool fog, bool? visible = null)
        {
            var weapon = new WeaponDefinition(12288, 12288, 20, 12, 0, projectile: projectile, projectileSpeed: 1024);
            var defender = new UnitDefinition("ranger", 100, ["idle", "fire"], weapon: weapon, movable: false, visionRadius: 12288);
            using var world = UnderpassScenario.Create([Types[1], defender], 0, out _, fog);
            var first = world.AddInitialUnit(1, from, 1);
            var second = world.AddInitialUnit(1, to, 2);
            world.SynchronizeVisibility();
            if (fog) Check(world.IsVisible(1, second) == (visible ?? expected) && world.IsVisible(2, first) == (visible ?? expected),
                $"Bridge visibility did not match the segment {from} → {to}.");
            world.Step([new(1, 0, 1, CommandKind.AttackTarget, first, TargetEntity: second),
                new(1, 0, 2, CommandKind.AttackTarget, second, TargetEntity: first)]);
            for (int i = 0; i < 16; i++) world.Step();
            Check((Pose(world, first).Health < 100) == expected && (Pose(world, second).Health < 100) == expected,
                $"{projectile} did not respect the slab in combat {from} ↔ {to}.");
        }
    }

    private static SimulationWorld CreateCombatCrossing(WeaponDefinition weapon, out EntityId bridge)
    {
        const int width = 22, depth = 8, level = 1024;
        var river = from x in Enumerable.Range(6, 10)
                    from y in Enumerable.Range(0, depth)
                    select new GridCell(x, y);
        var deck = from x in Enumerable.Range(6, 10)
                   from y in Enumerable.Range(3, 2)
                   select new GridCell(x, y);
        UnitDefinition[] types =
        [
            Types[1],
            new("attacker", 100, ["idle", "move", "fire"], weapon: weapon, visionRadius: 4096, sensors: new()),
            new("engineer", 100, ["idle", "move", "fire"], weapon: Types[4].Weapon, visionRadius: 4096, sensors: new())
        ];
        var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = Size, FogMode = FogMode.Hidden },
            types, width * Size, depth * Size, speedPerTick: 512, players: [new(1, "Blue"), new(2, "Red")],
            navigationGrid: new(width, depth, river, surface: Enumerable.Repeat(new SurfaceSample(level), width * depth)));
        try
        {
            bridge = world.AddInitialUnit(0, Cell(4, 2, level));
            world.AddInitialBridge(bridge, deck);
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    private static SimulationWorld Create(bool detour, int workers, bool reverseJobs, out EntityId bridge)
    {
        var river = from x in Enumerable.Range(RiverStart, RiverEnd - RiverStart)
                    from y in Enumerable.Range(0, Depth)
                    where !detour || y is not (12 or 13)
                    select new GridCell(x, y);
        var deck = from x in Enumerable.Range(RiverStart, RiverEnd - RiverStart)
                   from y in Enumerable.Range(3, 3)
                   select new GridCell(x, y);
        var world = new SimulationWorld(Types.Take(detour ? 5 : Types.Length), Width * Size, Depth * Size,
            speedPerTick: 512, navigationGrid: new(Width, Depth, river), navigationWorkers: workers,
            reverseNavigationJobs: reverseJobs);
        try
        {
            bridge = world.AddInitialUnit(1, Cell(7, 2));
            world.AddInitialBridge(bridge, deck);
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    private static SimulationWorld CreateCollapse(int workers, bool reverseJobs, out EntityId bridge, out EntityId mover,
        out EntityId ground, out EntityId partiallyOnDeck, out EntityId bank, out EntityId landed,
        out EntityId airborne, out EntityId landing, out EntityId engineer)
    {
        var world = Create(false, workers, reverseJobs, out bridge);
        try
        {
            mover = world.AddInitialUnit(0, Start, 1);
            ground = world.AddInitialUnit(0, Cell(10, 4), 1);
            partiallyOnDeck = world.AddInitialUnit(0, Cell(8, 5) with { X = RiverStart * Size - 128 }, 1);
            bank = world.AddInitialUnit(0, Cell(8, 4), 1);
            landed = world.AddInitialUnit(2, Cell(11, 5), 1);
            airborne = world.AddInitialUnit(2, Cell(10, 4, 1536), 1);
            landing = world.AddInitialUnit(2, Cell(10, 3, 1536), 1);
            engineer = world.AddInitialUnit(4, Cell(7, 1), 1);
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    private static int CrossAndArrive(SimulationWorld world, EntityId mover)
    {
        int row = -1;
        Until(world, () =>
        {
            var at = Pose(world, mover).Current;
            if (row < 0 && at.X >= RiverEnd * Size) row = at.Y / Size;
            return at == Goal;
        }, "The actor did not reach the destination.");
        return row;
    }

    private static EntityPose Pose(SimulationWorld world, EntityId id)
    {
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        return poses.Single(p => p.Id == id);
    }

    private static void Step(SimulationWorld world, CommandKind kind, EntityId actor = default, EntityId target = default,
        WorldPosition position = default, uint owner = 0) =>
        world.Step([new(world.Tick + 1, 0, 1, kind, actor, position, Owner: owner, TargetEntity: target)]);

    private static bool HasEvent(SimulationWorld world, WorldEventKind kind, EntityId actor) =>
        world.Events.ToArray().Any(e => e.Kind == kind && e.Entity == actor);

    private static void Until(SimulationWorld world, Func<bool> ready, string message)
    {
        for (int i = 0; i < 120; i++)
        {
            if (ready()) return;
            world.Step();
        }
        Check(ready(), message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal static class UnderpassScenario
{
    internal const int Width = 22, Depth = 17;
    internal const int West = 8, East = 14, North = 7, South = 10;
    internal const int DeckLevel = 2048, CliffLevel = 4096;

    internal static IEnumerable<GridCell> Deck =>
        from y in Enumerable.Range(North, South - North)
        from x in Enumerable.Range(West, East - West)
        select new GridCell(x, y);

    internal static WorldPosition Point(float x, float y, int elevation = 0) => new((int)(x * 1024), (int)(y * 1024), elevation);

    internal static bool LowLane(int x) => x is >= West and < East;
    internal static bool OnDeck(int x, int y) => LowLane(x) && y is >= North and < South;

    internal static NavigationGrid Grid(bool lower, byte road = 0, byte grass = 0)
    {
        var cells = from y in Enumerable.Range(0, Depth) from x in Enumerable.Range(0, Width) select (x, y);
        bool Bank(int x, int y) => (x == West || x == East - 1) && (lower || !OnDeck(x, y));
        bool Cliff(int x, int y) => x == 16 || Bank(x, y);
        return new(Width, Depth, lower ? null : Deck,
            terrain: cells.Select(p => LowLane(p.x) || p.y is >= North and < South ? road : grass),
            surface: cells.Select(p => new SurfaceSample(p.x >= 16 ? CliffLevel :
                !LowLane(p.x) || Bank(p.x, p.y) || !lower && OnDeck(p.x, p.y) ? DeckLevel : 0)),
            cliffs: cells.Where(p => Cliff(p.x, p.y)).Select(p => new GridCell(p.x, p.y)));
    }

    internal static SimulationWorld Create(UnitDefinition[] types, int anchorType, out EntityId bridge, bool fog = true,
        byte road = 0, byte grass = 0, int speed = 512, int tickRate = 25, int workers = 1, int credits = 0)
    {
        var upper = Grid(lower: false, road, grass);
        var lower = Grid(lower: true, road, grass);
        var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = fog ? 1024 : null },
            types, Width * 1024, Depth * 1024, speedPerTick: speed, tickRate: tickRate, navigationGrid: upper,
            navigationWorkers: workers, players: [new(1, "Синий", credits), new(2, "Красный")]);
        try
        {
            bridge = world.AddInitialUnit(anchorType, Point(7.5f, 6.5f, DeckLevel),
                states: types[anchorType].States.Contains("bridge-deck") ? types[anchorType].StateMask("bridge-deck") : 0);
            world.AddInitialBridgeWithUnderpass(bridge, Deck, lower, road, workers);
            return world;
        }
        catch { world.Dispose(); throw; }
    }
}
