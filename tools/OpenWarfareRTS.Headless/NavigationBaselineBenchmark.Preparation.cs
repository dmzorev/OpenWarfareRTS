using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;

internal static partial class NavigationBaselineBenchmark
{
    private sealed record PreparationRun(double FirstTickMs, double EditTickMaxMs, double ActiveP95Ms, double StepMs,
        long StepAllocatedBytes, double ClearanceMs, long ClearanceBytes, long TileChecks, long Sweeps,
        double ComponentsMs, long ComponentFloods, long ComponentNodes, double FieldMs, long FieldNodes,
        int MovingAtEnd, string StateHash, List<WorldEvent> Events,
        List<(int Revision, int Start, int Goal, WorldPosition Origin, WorldPosition Target, long Cost)> Routes);

    internal static void ComparePreparation(string contentRoot, int workers, bool reverse, int ticks, TextWriter output)
    {
        if (ticks < 32) throw new ArgumentOutOfRangeException(nameof(ticks), "Use at least 32 ticks to include all field batches and edits.");
        VerifyPreparation();
        var cases = PreparationCases(contentRoot, workers, reverse, ticks).ToArray();
        var warmups = cases.Where(item => item.Name is "wall-M" or "group-M" or "build-destroy" or "old-quarry");
        foreach (var item in warmups)
        {
            MeasurePreparation(item with { Ticks = 32 }, addressed: false);
            MeasurePreparation(item with { Ticks = 32 }, addressed: true);
        }
        bool addressedFirst = reverse;
        foreach (var item in cases)
        {
            var first = MeasurePreparation(item, addressedFirst);
            var second = MeasurePreparation(item, !addressedFirst);
            var (full, addressed) = addressedFirst ? (second, first) : (first, second);
            addressedFirst = !addressedFirst;
            if (full.StateHash != addressed.StateHash || !full.Events.SequenceEqual(addressed.Events) ||
                !full.Routes.SequenceEqual(addressed.Routes))
                throw new InvalidOperationException($"Preparation changed {item.Name}: hash parity={full.StateHash == addressed.StateHash}, " +
                    $"event parity={full.Events.SequenceEqual(addressed.Events)}, route parity={full.Routes.SequenceEqual(addressed.Routes)}.");
            output.WriteLine("OPENRTS_NAVIGATION_PREPARATION:" + JsonSerializer.Serialize(new
            {
                Case = item.Name, Workers = workers, Reverse = reverse, item.Ticks, full.StateHash,
                Events = full.Events.Count, PointRoutes = full.Routes.Count, Full = Summary(full), Addressed = Summary(addressed)
            }));
        }
    }

    private static IEnumerable<Case> PreparationCases(string contentRoot, int workers, bool reverse, int ticks, bool coarseCorridors = false) =>
        Cases(workers, reverse, ticks, coarseCorridors)
            .Concat(ComparisonCases(contentRoot, workers, reverse, ticks, coarseCorridors)
                .Where(item => item.Name is not ("open-M" or "maze-M" or "group-M")))
            .Append(IsolatedStrip(workers, reverse, ticks, coarseCorridors));

    private static Case IsolatedStrip(int workers, bool reverse, int ticks, bool coarseCorridors)
    {
        var blocked = Enumerable.Range(0, 512).Select(y => new GridCell(40, y))
            .Concat(Enumerable.Range(0, 32).Select(y => new GridCell(20, y)));
        var grid = new NavigationGrid(512, 512, blocked);
        return new("isolated-strip-512", ticks, () =>
        {
            var world = World(grid, workers, reverse, 1, coarseCorridors);
            world.AddInitialUnit(1, At(grid, 4, 8));
            return world;
        }, _ => [Move(1, 1, At(grid, 35, 8))]);
    }

    private static object Summary(PreparationRun run) => new
    {
        run.FirstTickMs, run.EditTickMaxMs, run.ActiveP95Ms, run.StepMs, run.StepAllocatedBytes,
        run.ClearanceMs, run.ClearanceBytes, run.TileChecks, run.Sweeps, run.ComponentsMs,
        run.ComponentFloods, run.ComponentNodes, run.FieldMs, run.FieldNodes, run.MovingAtEnd,
        NoRoute = run.Events.Count(e => e.Kind == WorldEventKind.NoRoute),
        Adjusted = run.Events.Count(e => e.Kind == WorldEventKind.DestinationAdjusted)
    };

    private static PreparationRun MeasurePreparation(Case item, bool addressed)
    {
        using var world = item.Create();
        var planner = world.NavigationDiagnostics!.Planner;
        if (addressed) planner.UseAddressedPreparation();
        var routes = new List<(int, int, int, WorldPosition, WorldPosition, long)>();
        planner.ObserveWeightedRoute = sample => routes.Add((sample.Geometry.Terrain.Revision, sample.Start, sample.Goal,
            sample.Origin, sample.Target, sample.FieldCost));
        var resolvers = new HashSet<DestinationResolver>();
        var events = new List<WorldEvent>();
        var active = new List<double>();
        var commands = item.Commands(world);
        double first = 0, editMax = 0, total = 0, fieldMs = 0;
        long allocation = 0, fieldNodes = 0;
        for (int tick = 1; tick <= item.Ticks; tick++)
        {
            var batch = tick == 1 ? commands : item.PerTick?.Invoke(world, tick) ?? [];
            bool moving = world.MovingCount != 0;
            int revision = planner.Grid.Revision;
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            long started = Stopwatch.GetTimestamp();
            world.Step(batch);
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            allocation += GC.GetTotalAllocatedBytes(precise: true) - bytes;
            if (tick == 1) first = elapsed;
            if (planner.Grid.Revision != revision) editMax = Math.Max(editMax, elapsed);
            if (moving || batch.Length != 0) active.Add(elapsed);
            total += elapsed;
            fieldMs += world.NavigationBuildMilliseconds;
            fieldNodes += world.NavigationVisitedCells;
            resolvers.UnionWith(planner.Resolvers);
            foreach (var entry in world.Events) events.Add(entry);
        }
        return new(first, editMax, Percentile(active, .95), total, allocation,
            Milliseconds(resolvers.Sum(r => r.Geometry.ClearanceBuildTicks)), resolvers.Sum(r => (long)r.Geometry.ClearanceBytes),
            resolvers.Sum(r => (long)r.Geometry.AddressedTileChecks), resolvers.Sum(r => (long)r.Geometry.AddressedSweeps),
            Milliseconds(resolvers.Sum(r => r.ComponentBuildTicks)), resolvers.Sum(r => (long)r.ComponentFloods),
            resolvers.Sum(r => (long)r.ComponentNodes), fieldMs, fieldNodes, world.MovingCount,
            world.Report().StateHash, events, routes);
    }

    private static void VerifyPreparation()
    {
        var separated = NavigationBaselineScenario.Wall(12, 10, 6, 0, 0);
        var transitOnly = new NavigationGrid(10, 6, Enumerable.Range(0, 6).Select(y => new GridCell(4, y)),
            terrain: Enumerable.Range(0, 60).Select(i => (byte)(i % 10 < 4 ? 1 : 0)));
        var partial = new NavigationGrid(9, 7, obstacles: [new WorldBox(3820, 0, 4380, 2800)]);
        var slopes = new SurfaceSample[8 * 6];
        slopes[12] = new(Elevation: 300);
        var cut = new NavigationGrid(8, 6, surface: slopes, cuts: new Dictionary<int, SurfaceCut>
        {
            [14] = new(SurfaceCorner.NorthEast, 600, UpperTerrain: 1)
        }, solidCliffs: true);
        var smallSamples = new NavigationGrid(10, 9, [new(5, 4)], cellSize: 350);
        var profiles = new[]
        {
            NavigationBaselineScenario.Infantry.Locomotor,
            NavigationBaselineScenario.Vehicle.Locomotor,
            NavigationBaselineScenario.Heavy.Locomotor,
            new Locomotor("transit-only", [TerrainRule.Ground, new(true, false, 1024, 1024)],
                body: BodyShape.Circle(256), maximumStep: 128)
        };
        foreach (var grid in new[] { separated, transitOnly, partial, cut, smallSamples })
            foreach (var profile in profiles)
                VerifyPreparation(grid, profile);
    }

    private static void VerifyPreparation(NavigationGrid grid, Locomotor profile)
    {
        var full = new DestinationResolver(grid, profile, exactGeometry: true);
        var addressed = new DestinationResolver(grid, profile, exactGeometry: true, addressed: true);
        var labels = new SortedDictionary<int, int>();
        var a = full.Geometry;
        var b = addressed.Geometry;
        // Query from the far side first to exercise component ID ordering independently of request order.
        for (int node = a.Nodes.CellCount - 1; node >= 0; node--)
        {
            if (a.Open(node) != b.Open(node) || a.Stop(node) != b.Stop(node))
                throw new InvalidOperationException($"Clearance or CanStop changed at node {node}.");
            for (int direction = 0; direction < 4; direction++)
            {
                int next = a.Neighbor(node, direction);
                if (a.Edge(node, next) != b.Edge(node, next))
                    throw new InvalidOperationException($"Swept edge changed at node {node}, direction {direction}.");
            }
            int expected = full.Component(node), actual = addressed.Component(node);
            if ((expected == 0) != (actual == 0) || labels.TryGetValue(expected, out int label) && actual != label)
                throw new InvalidOperationException($"Reachability changed at node {node}.");
            labels[expected] = actual;
            var point = a.Point(node);
            if (point.X <= grid.Width * grid.CellSize && point.Y <= grid.Height * grid.CellSize &&
                full.HasStoppingTerrain(point) != addressed.HasStoppingTerrain(point))
                throw new InvalidOperationException($"Stopping component changed at node {node}.");
        }
        int previous = -1;
        foreach (int label in labels.Values)
        {
            if (label <= previous) throw new InvalidOperationException("Component order changed.");
            previous = label;
        }
        for (int node = a.Nodes.CellCount - 1; node >= 0; node--)
            if (full.Component(node) != addressed.ComponentForPartition(node, default))
                throw new InvalidOperationException($"Group partition ordinal changed at node {node}.");
    }
}
