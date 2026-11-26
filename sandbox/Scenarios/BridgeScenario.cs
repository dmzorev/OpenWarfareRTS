using OpenRTS.Core;
using OpenRTS.Core.Combat;
using OpenRTS.Core.Navigation;
using OpenRTS.Core.Orders;
using OpenRTS.Core.Presentation;

namespace OpenRTS.Samples;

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
