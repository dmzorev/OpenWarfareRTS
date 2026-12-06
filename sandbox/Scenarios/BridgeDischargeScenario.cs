using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Samples;

internal static class BridgeDischargeScenario
{
    internal const int Left = 18, Right = 37, Row = 15, ReleaseTick = 260;
    internal const int MoveTick = 72, Ticks = 720;
    private const int Size = 1536, Width = 56, Depth = 34;
    internal static readonly WorldPosition Goal = Center(48, Row);
    internal static readonly WorldPosition Parked = Center(33, Row);

    internal sealed record Fixture(SimulationWorld World, UnitDefinition[] Types, EntityId[] Column,
        EntityId Blocker, WorldCommand[] Commands);

    internal static Fixture Create(bool blocked, bool registered, int workers, bool reverse)
    {
        var barrier = from y in Enumerable.Range(0, Depth)
                      where registered || y != Row
                      from x in Enumerable.Range(Left, Right - Left)
                      select new GridCell(x, y);
        var grid = new NavigationGrid(Width, Depth, barrier, Size);
        var body = BodyShape.Box(320, 384);
        UnitDefinition[] types = [new("through-flow", 100, body: body), new("exit-actor", 100, body: body)];
        if (registered) types = [.. types, new("bridge-control", 100, movable: false, body: BodyShape.None)];
        var world = new SimulationWorld(types, Width * Size, Depth * Size, speedPerTick: 384, navigationGrid: grid,
            navigationWorkers: workers, reverseNavigationJobs: reverse, players: [new(1, "Allied", 0)]);
        if (registered)
        {
            var bridge = world.AddInitialUnit(types.Length - 1, Center(Left - 1, Row));
            world.AddInitialBridge(bridge, Enumerable.Range(Left, Right - Left).Select(x => new GridCell(x, Row)));
        }
        var blocker = world.AddInitialUnit(1, Center(42, 23), 1);
        var column = new EntityId[24];
        for (int i = 0; i < column.Length; i++)
            column[i] = world.AddInitialUnit(0, Center(5 + i % 6, 13 + i / 6), 1);
        var move = new WorldCommand(MoveTick, 0, 2, CommandKind.MoveGroup, Position: Goal, Recipients: new(column));
        WorldCommand[] commands = blocked
            ? [new(1, 0, 1, CommandKind.Move, blocker, Parked), move, new(ReleaseTick, 0, 3, CommandKind.Move, blocker, Center(42, 23))]
            : [move];
        return new(world, types, column, blocked ? blocker : default, commands);
    }

    internal static void Verify()
    {
        var fixture = Create(blocked: true, registered: true, workers: 4, reverse: false);
        using var world = fixture.World;
        var commands = fixture.Commands.ToLookup(command => command.Tick);
        var poses = new EntityPose[world.Count];
        for (int tick = 1; tick <= MoveTick; tick++) world.Step(commands[tick].ToArray());
        world.CopyPoses(poses);
        var slots = poses.Where(pose => fixture.Column.Contains(pose.Id)).Select(pose => pose.Order.Destination).ToHashSet();
        if (slots.Count != fixture.Column.Length) throw new InvalidOperationException("The column did not receive distinct slots.");
        const int checkpoint = 480;
        for (int tick = MoveTick + 1; tick <= checkpoint; tick++) world.Step(commands[tick].ToArray());
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(),
            () => Create(blocked: true, registered: true, workers: 1, reverse: true).World);
        for (int tick = checkpoint + 1; tick <= Ticks; tick++)
        {
            world.Step();
            restored.Step();
            if (world.Report() != restored.Report() || !world.Events.SequenceEqual(restored.Events))
                throw new InvalidOperationException("Restoring a departing column changed its group slots or events.");
        }
        world.CopyPoses(poses);
        if (world.MovingCount != 0 || !slots.SetEquals(poses.Where(pose => fixture.Column.Contains(pose.Id))
            .Select(pose => pose.Current)))
            throw new InvalidOperationException("The discharged group did not fill its original slots.");
    }

    private static WorldPosition Center(int x, int y) => new(x * Size + Size / 2, y * Size + Size / 2);
}
