using System.Text.Json;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Samples;

internal static partial class NavigationBaselineBenchmark
{
    private readonly record struct GlobalCase(string Name, int Size, int Count, bool Wall, bool Group, bool Weighted, int Ticks,
        bool MixedTerrain = false);

    internal static void CompareGlobalRoutes(string filter, int workers, bool reverse, int? ticks, TextWriter output)
    {
        GlobalCase[] cases =
        [
            new("open-512", 512, 1, Wall: false, Group: false, Weighted: false, Ticks: 640),
            new("wall-512", 512, 1, Wall: true, Group: false, Weighted: true, Ticks: 800),
            new("wall-1024", 1024, 1, Wall: true, Group: false, Weighted: false, Ticks: 1400),
            new("unique-32-512", 512, 32, Wall: true, Group: false, Weighted: true, Ticks: 800),
            new("group-wall-256", 512, 256, Wall: true, Group: true, Weighted: false, Ticks: 1000),
            new("group-open-4096", 512, 4096, Wall: false, Group: true, Weighted: false, Ticks: 1100),
            new("group-terrain-64", 512, 64, Wall: true, Group: true, Weighted: true, Ticks: 1600, MixedTerrain: true)
        ];
        if (filter.Length != 0 && !cases.Any(item => item.Name == filter))
            throw new ArgumentException($"Unknown L2 case '{filter}'. Available cases are {string.Join(", ", cases.Select(item => item.Name))}.");

        // Warm both planners on a separate world, leaving the measured world's caches cold.
        var warmup = new GlobalCase("warmup", 64, 16, Wall: true, Group: true, Weighted: false, Ticks: 32);
        foreach (bool global in new[] { false, true })
        {
            MeasureLiveRoutes(BuildGlobalCase(warmup, workers, reverse, global));
            MeasureLiveRoutes(BuildGlobalCase(warmup with { MixedTerrain = true, Weighted = true }, workers, reverse, global));
        }
        for (int i = 0; i < cases.Length; i++)
        {
            var item = cases[i];
            if (filter.Length != 0 && item.Name != filter) continue;
            item = item with { Ticks = ticks ?? item.Ticks };
            bool l2First = ((i & 1) != 0) != reverse;
            var first = MeasureLiveRoutes(BuildGlobalCase(item, workers, reverse, l2First));
            var second = MeasureLiveRoutes(BuildGlobalCase(item, workers, reverse, !l2First));
            var (baseline, l2) = l2First ? (second, first) : (first, second);
            if (baseline.Receivers != item.Count || l2.Receivers != item.Count ||
                baseline.GlobalRoutes != 0 || l2.GlobalRoutes + l2.GlobalFallbacks == 0 ||
                item.MixedTerrain && l2.GlobalGraphBuilds == 0)
                throw new InvalidOperationException($"Unexpected receivers or route selection in {item.Name}.");
            output.WriteLine("OPENRTS_NAVIGATION_L2:" + JsonSerializer.Serialize(new
            {
                Case = item.Name, Width = item.Size, Height = item.Size, Actors = item.Count,
                Order = item.Group ? "MoveGroup" : "Move", item.Ticks, Workers = workers, Reverse = reverse,
                Baseline = baseline, L2 = l2
            }));
        }
    }

    private static Case BuildGlobalCase(GlobalCase item, int workers, bool reverse, bool global)
    {
        int size = item.Size;
        int columns = (int)Math.Ceiling(Math.Sqrt(item.Count));
        int originY = size / 8;
        int goalX = size - columns - 12;
        return new(item.Name, item.Ticks, () =>
        {
            int gap = Math.Max(4, size / 16);
            var blocked = item.Wall ? Enumerable.Range(0, size).Where(y => y < size / 2 || y >= size / 2 + gap)
                .Select(y => new GridCell(size / 2, y)) : null;
            byte[]? terrain = item.MixedTerrain ? new byte[size * size] : null;
            if (terrain is not null)
                for (int y = 0; y < size; y++)
                    terrain.AsSpan(y * size + size / 3, size / 3).Fill(NavigationBaselineScenario.Mud);
            var grid = new NavigationGrid(size, size, blocked, terrain: terrain);
            UnitDefinition type = item.Weighted ? NavigationBaselineScenario.Infantry : new("scout", 100);
            var world = SimulationWorld.CreateWithMechanics(new() { UseGlobalRoutes = global }, [type],
                size * grid.CellSize, size * grid.CellSize, initialCapacity: item.Count,
                speedPerTick: 1024, navigationGrid: grid, navigationWorkers: workers, reverseNavigationJobs: reverse,
                fieldsPerTick: 4, cachedFields: 8);
            for (int i = 0; i < item.Count; i++)
                world.AddInitialUnit(0, Target(world, 4 + i % columns, originY + i / columns));
            return world;
        }, world => item.Group
            ? [new WorldCommand(1, 0, 1, CommandKind.MoveGroup,
                Position: Target(world, goalX + (columns - 1) / 2, originY + (columns - 1) / 2))]
            : Enumerable.Range(0, item.Count).Select(i =>
                Move(1, i + 1, Target(world, goalX + i % columns, originY + i / columns))).ToArray());
    }
}
