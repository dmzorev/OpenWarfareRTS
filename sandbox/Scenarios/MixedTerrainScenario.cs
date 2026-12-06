using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Samples;

internal static class MixedTerrainScenario
{
    private const int Width = 96, Height = 64, CellSize = 1024;
    internal static readonly WorldPosition Goal = Center(79, 27);

    internal sealed record Fixture(SimulationWorld World, UnitDefinition[] Types, EntityId[] Members, WorldCommand Move);

    internal static Fixture Create(int workers, bool reverse)
    {
        var terrain = new byte[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            bool barrier = x is >= 39 and <= 48 && y is not (>= 27 and <= 33);
            bool island = x is >= 28 and <= 32 && y is >= 33 and <= 49;
            bool mud = x is >= 18 and <= 38 && y is >= 22 and <= 42 ||
                x is >= 51 and <= 70 && y is >= 16 and <= 40;
            terrain[y * Width + x] = barrier || island ? (byte)2 : mud ? (byte)1 : (byte)0;
        }

        string[] names = ["small", "medium", "heavy"];
        BodyShape[] bodies = [BodyShape.Circle(256), BodyShape.Circle(512), BodyShape.Box(1024, 1024)];
        int[] groundSpeed = [1024, 896, 768], mudSpeed = [768, 640, 384], mudCost = [1400, 1750, 2400];
        var types = names.Select((id, i) => new UnitDefinition(id, 100, body: bodies[i], locomotor: new(id,
            [new(true, true, groundSpeed[i], 1024), new(true, true, mudSpeed[i], mudCost[i]), TerrainRule.Blocked],
            bodies[i]))).ToArray();
        var world = new SimulationWorld(types, Width * CellSize, Height * CellSize, speedPerTick: 384,
            navigationGrid: new(Width, Height, terrain: terrain), navigationWorkers: workers,
            reverseNavigationJobs: reverse, players: [new(1, "Allied", 0)]);
        var ids = new EntityId[72];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = world.AddInitialUnit(i % types.Length, Center(4 + 3 * (i % 8), 33 + 3 * (i / 8)), 1);
        return new(world, types, ids, new(1, 0, 1, CommandKind.MoveGroup, Position: Goal, Recipients: new(ids)));
    }

    internal static void Verify()
    {
        var fixture = Create(workers: 4, reverse: false);
        using var world = fixture.World;
        world.Step([fixture.Move]);
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        var slots = poses.Select(pose => pose.Order.Destination).ToHashSet();
        if (slots.Count != fixture.Members.Length) throw new InvalidOperationException("The mixed group needs distinct slots.");
        const int checkpoint = 1120, searchHorizon = 1280;
        int searches = world.NavigationLocalSearches;
        for (int tick = 2; tick <= checkpoint; tick++)
        {
            world.Step();
            searches += world.NavigationLocalSearches;
        }
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(1, true).World);
        while (world.Tick < 2000 && world.MovingCount > 0)
        {
            world.Step();
            if (world.Tick <= searchHorizon) searches += world.NavigationLocalSearches;
            restored.Step();
            if (world.Report() != restored.Report() || !world.Events.SequenceEqual(restored.Events))
                throw new InvalidOperationException("The restored mixed group diverged.");
        }
        world.CopyPoses(poses);
        if (world.MovingCount != 0 || !slots.SetEquals(poses.Select(pose => pose.Current)))
            throw new InvalidOperationException("The mixed group did not fill its original slots.");
        if (searches > 1000)
            throw new InvalidOperationException($"The mixed group ran {searches} local searches by tick {searchHorizon}, above the limit of 1000.");
    }

    private static WorldPosition Center(int x, int y) => new(x * CellSize + CellSize / 2, y * CellSize + CellSize / 2);
}
