using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Samples;

internal static partial class NavigationBaselineBenchmark
{
    internal static void Compare(string contentRoot, int workers, bool reverse, int ticks, TextWriter output)
    {
        if (ticks < 32) throw new ArgumentOutOfRangeException(nameof(ticks), "Use at least 32 ticks to include all field batches and edits.");
        var warm = Wall("warm", "vehicle", 3, 32, workers, reverse);
        CompareCase(warm, workers, reverse, TextWriter.Null);
        foreach (var item in ComparisonCases(contentRoot, workers, reverse, ticks))
            CompareCase(item, workers, reverse, output);
    }

    private static IEnumerable<Case> ComparisonCases(string contentRoot, int workers, bool reverse, int ticks, bool coarseCorridors = false)
    {
        foreach (var item in Cases(workers, reverse, ticks, coarseCorridors))
            if (item.Name is "open-M" or "maze-M" or "group-M") yield return item;

        foreach (int size in new[] { 64, 256, 512 })
        {
            var wall = NavigationBaselineScenario.Wall(size, size, size / 2, size / 2, 3);
            yield return new($"wall-{size}", ticks, () =>
            {
                var world = World(wall, workers, reverse, 1, coarseCorridors);
                world.AddInitialUnit(1, At(wall, 4, 8));
                return world;
            }, _ => [Move(1, 1, At(wall, size - 6, 8))]);
        }

        var batchGrid = NavigationBaselineScenario.Wall(64, 64, 32, 30, 5);
        var twoGaps = batchGrid.WithBlocked(batchGrid.Index(new(32, 8)), false);
        yield return new("coarse-fallback", ticks, () =>
        {
            var world = World(twoGaps, workers, reverse, 1, coarseCorridors);
            world.AddInitialUnit(1, At(twoGaps, 4, 8));
            return world;
        }, _ => [Move(1, 1, At(twoGaps, 58, 8))]);
        SimulationWorld Batch()
        {
            var world = World(batchGrid, workers, reverse, 32, coarseCorridors);
            for (int i = 0; i < 32; i++)
                world.AddInitialUnit(1, At(batchGrid, 4 + i % 8 * 2, 4 + i / 8 * 2));
            return world;
        }
        yield return new("unique-32", ticks, Batch, _ => Enumerable.Range(0, 32)
            .Select(i => Move(1, i + 1, At(batchGrid, 44 + i % 8 * 2, 8 + i / 8 * 3))).ToArray());
        yield return new("shared-32", ticks, Batch, _ => Enumerable.Range(1, 32)
            .Select(id => Move(1, id, At(batchGrid, 52, 8))).ToArray());

        yield return new("build-destroy", ticks, () =>
        {
            var world = World(batchGrid, workers, reverse, 2, coarseCorridors);
            world.AddInitialUnit(1, At(batchGrid, 4, 8));
            return world;
        }, _ => [Move(1, 1, At(batchGrid, 52, 8))], (_, tick) => tick switch
        {
            4 => [new(4, 0, 2, CommandKind.Spawn, Position: new(32 * batchGrid.CellSize, 31 * batchGrid.CellSize), UnitType: 4)],
            8 => [new(8, 0, 3, CommandKind.Destroy, new(2))],
            _ => []
        });

        var large = NavigationBaselineScenario.Wall(256, 256, 128, 106, 8);
        yield return new("10k-32-moving", Math.Min(ticks, 384), () =>
        {
            var world = World(large, workers, reverse, 10_000, coarseCorridors);
            for (int i = 0; i < 32; i++) world.AddInitialUnit(1, At(large, 4 + i % 8 * 2, 4 + i / 8 * 2));
            for (int i = 0; i < 9_968; i++)
            {
                int x = 2 + i % 125 * 2;
                if (x >= 128) x += 2;
                world.AddInitialUnit(0, At(large, x, 170 + i / 125));
            }
            return world;
        }, _ => Enumerable.Range(0, 32).Select(i => Move(1, i + 1, At(large, 225 + i % 8 * 2, 8 + i / 8 * 3))).ToArray());

        var manifest = GameContent.LoadManifest(contentRoot, null);
        var catalog = manifest.LoadUnits();
        var map = GameMap.Load(manifest.Files.Read("common/maps/old-quarry.yaml"), catalog);
        yield return new("old-quarry", ticks, () =>
        {
            var grid = map.Grid;
            var world = SimulationWorld.CreateWithMechanics(new() { UseCoarseCorridors = coarseCorridors }, catalog.Units, grid.Width * grid.CellSize, grid.Height * grid.CellSize,
                navigationGrid: grid, navigationWorkers: workers, fieldsPerTick: 4, speedPerTick: 1024,
                reverseNavigationJobs: reverse);
            int tank = Array.FindIndex(catalog.Units.ToArray(), unit => unit.Id == "tank");
            world.AddInitialUnit(tank, At(grid, 8, 19));
            return world;
        }, _ => [Move(1, 1, At(map.Grid, 65, 19))]);
    }

    private static WorldPosition At(NavigationGrid grid, int x, int y) => grid.Center(grid.Index(new(x, y)));

    private static void CompareCase(Case item, int workers, bool reverse, TextWriter output)
    {
        using var world = item.Create();
        var samples = new List<WeightedRouteSample>();
        var planner = world.NavigationDiagnostics!.Planner;
        planner.ObserveWeightedRoute = samples.Add;
        var commands = item.Commands(world);
        var destinations = commands.Where(command => command.Kind == CommandKind.Move)
            .ToDictionary(command => command.Entity, command => command.Position);
        bool group = commands.Any(command => command.Kind == CommandKind.MoveGroup);
        int actors = group ? world.Count : destinations.Count;
        var poses = new EntityPose[world.Count + 1];
        var started = new Dictionary<EntityId, int>();
        var measuredResolvers = new HashSet<DestinationResolver>();
        var active = new List<double>();
        double first = 0, max = 0, total = 0, fieldMs = 0, groupMs = 0;
        long movementTicks = 0, fieldBytes = 0, fields = 0, expanded = 0, searches = 0;
        int noRoute = 0, adjusted = 0, arrivals = 0, revisions = 0, previousRevision = planner.Grid.Revision;
        long? stoppedAt = null;
        long allocated = 0;
        for (int tick = 1; tick <= item.Ticks; tick++)
        {
            var batch = tick == 1 ? commands : item.PerTick?.Invoke(world, tick) ?? [];
            bool wasMoving = world.MovingCount != 0;
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            long before = Stopwatch.GetTimestamp();
            world.Step(batch);
            double elapsed = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
            allocated += GC.GetTotalAllocatedBytes(precise: true) - bytes;
            if (tick == 1) first = elapsed;
            max = Math.Max(max, elapsed);
            total += elapsed;
            if (wasMoving || batch.Length != 0) active.Add(elapsed);
            fieldMs += world.NavigationBuildMilliseconds;
            groupMs += world.GroupRouteBuildMilliseconds;
            movementTicks += world.NavigationMovementDiagnostics.NavigationMovementTicks;
            fields += world.NavigationBuiltFields;
            expanded += world.NavigationVisitedCells;
            searches += world.NavigationLocalSearches;
            fieldBytes = Math.Max(fieldBytes, planner.RetainedFieldBytes);
            measuredResolvers.UnionWith(planner.Resolvers);
            if (previousRevision != planner.Grid.Revision) { revisions++; previousRevision = planner.Grid.Revision; }
            foreach (var value in world.Events)
            {
                if (value.Kind == WorldEventKind.NoRoute) noRoute++;
                if (value.Kind == WorldEventKind.DestinationAdjusted) adjusted++;
            }
            if (started.Count < actors || tick == item.Ticks)
            {
                world.CopyPoses(poses);
                foreach (var pose in poses.AsSpan(0, world.Count))
                {
                    bool point = destinations.TryGetValue(pose.Id, out var target);
                    if ((group || point) && pose.Previous != pose.Current) started.TryAdd(pose.Id, tick);
                    if (tick == item.Ticks && point && pose.Current == target) arrivals++;
                }
            }
            if (world.MovingCount == 0 && stoppedAt is null) stoppedAt = tick;
        }
        int distinctGoals = samples.Select(sample => (sample.Geometry, sample.Goal)).Distinct().Count();
        int expected = item.Name switch
        {
            "open-M" or "group-M" => 0,
            "unique-32" or "10k-32-moving" => 32,
            "build-destroy" => 3,
            _ => 1
        };
        if (distinctGoals != expected || item.Name == "build-destroy" && revisions != 2)
            throw new InvalidOperationException($"Fixture {item.Name}: expected {expected} distinct field keys, captured {distinctGoals} over {revisions} revisions.");
        var identity = new
        {
            Case = item.Name, Workers = workers, Reverse = reverse, Ticks = item.Ticks, Entities = poses.Length - 1,
            ActiveOrders = actors, Width = planner.Grid.Width, Height = planner.Grid.Height, Revisions = revisions,
            Queries = samples.Count, DistinctGoals = distinctGoals
        };
        var clearance = new
        {
            Builds = measuredResolvers.Count(resolver => resolver.Geometry.ClearanceBuildTicks != 0),
            Milliseconds = Milliseconds(measuredResolvers.Sum(resolver => resolver.Geometry.ClearanceBuildTicks)),
            MaskBytes = measuredResolvers.Where(resolver => resolver.Geometry.ClearanceBuildTicks != 0)
                .Sum(resolver => (long)resolver.Geometry.Nodes.CellCount),
            ComponentBuilds = measuredResolvers.Count(resolver => resolver.ComponentBuildTicks != 0),
            ComponentMilliseconds = Milliseconds(measuredResolvers.Sum(resolver => resolver.ComponentBuildTicks))
        };
        var baseline = new
        {
            FirstTickMs = first, ActiveTickP95Ms = Percentile(active, .95), ActiveTickP99Ms = Percentile(active, .99),
            MaxTickMs = max, StepTotalMs = total, StepAllocatedBytes = allocated, FieldBuilds = fields,
            FieldExpanded = expanded, FieldMs = fieldMs, FieldPathMs = Milliseconds(samples.Sum(sample => sample.PathTicks)),
            PeakFieldArrayBytes = fieldBytes, GroupRouteMs = groupMs, GroupSlotSearchMs = Milliseconds(world.NavigationMovementDiagnostics.GroupSlotSearchTicks),
            MovementLoopMs = Milliseconds(movementTicks),
            LocalSearches = searches, FirstMotionTick = started.Count == 0 ? (int?)null : started.Values.Min(),
            LastObservedMotionStart = started.Count == 0 ? (int?)null : started.Values.Max(), Started = started.Count,
            ExactPointArrivals = arrivals, StoppedAtTick = stoppedAt, MovingAtEnd = world.MovingCount,
            WaitingAtEnd = world.NavigationWaitingCount, NoRoute = noRoute, Adjusted = adjusted, world.Report().StateHash
        };
        var astar = Replay(samples, guided: false, requireFallback: false);
        var guided = Replay(samples, guided: true, requireFallback: item.Name == "coarse-fallback");
        output.WriteLine("OPENRTS_NAVIGATION_COMPARE:" + JsonSerializer.Serialize(new { identity, clearance, baseline, astar, guided }));
    }

    private static object Replay(List<WeightedRouteSample> samples, bool guided, bool requireFallback)
    {
        const int expansionBudget = 1_048_576;
        RouteGeometry? previous = null, coarse = null;
        RouteAStar? exact = null, coarseSearch = null;
        bool[]? corridor = null;
        var durations = new List<double>(samples.Count);
        long expanded = 0, coarseExpanded = 0, allocated = 0, peakArrays = 0;
        int found = 0, pending = 0, fallback = 0;
        double maxCostRatio = 1;
        ulong fingerprint = 14695981039346656037UL;
        foreach (var sample in samples)
        {
            var geometry = sample.Geometry;
            long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            long before = Stopwatch.GetTimestamp();
            if (!ReferenceEquals(previous, geometry))
            {
                previous = geometry;
                exact = new(geometry.Nodes.CellCount);
                if (guided)
                {
                    coarse = new(geometry.Terrain, geometry.Profile);
                    coarseSearch = new(coarse.Nodes.CellCount);
                    corridor = new bool[coarse.Nodes.CellCount];
                }
                peakArrays = Math.Max(peakArrays, exact.ArrayBytes + (coarseSearch?.ArrayBytes ?? 0) + (corridor?.Length ?? 0));
            }
            int[]? path = null;
            int detailVisits = 0;
            long cost = long.MaxValue;
            if (guided)
            {
                var rough = coarseSearch!.Find(coarse!, coarse!.Cell(sample.Origin), coarse.Cell(sample.Target),
                    expansionBudget, out int roughVisits, out _);
                coarseExpanded += roughVisits;
                if (rough is not null)
                {
                    RouteAStar.MarkCorridor(coarse, rough, corridor!);
                    path = exact!.Find(geometry, sample.Start, sample.Goal, expansionBudget / 8,
                        out detailVisits, out cost, corridor);
                }
                if (path is null) fallback++;
            }
            if (path is null)
            {
                path = exact!.Find(geometry, sample.Start, sample.Goal, expansionBudget - detailVisits,
                    out int fullVisits, out cost);
                detailVisits += fullVisits;
            }
            durations.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
            allocated += GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
            expanded += detailVisits;
            if (path is null)
            {
                if (detailVisits == expansionBudget) pending++;
                else if (sample.FieldCost != long.MaxValue)
                    throw new InvalidOperationException("Exact search lost a route found by the field.");
                continue;
            }
            if (cost < sample.FieldCost || !guided && cost != sample.FieldCost)
                throw new InvalidOperationException($"Search cost {cost} disagrees with field {sample.FieldCost}.");
            if (sample.FieldCost > 0) maxCostRatio = Math.Max(maxCostRatio, (double)cost / sample.FieldCost);
            found++;

            // Validate the real endpoint connectors and every returned segment independently of cached clearance bits.
            var from = sample.Origin;
            foreach (int node in path)
            {
                ValidateSegment(geometry, from, geometry.Point(node));
                from = geometry.Point(node);
                fingerprint = unchecked((fingerprint ^ (uint)node) * 1099511628211UL);
            }
            ValidateSegment(geometry, from, sample.Target);
            if (!TerrainGeometry.CanStop(geometry.Terrain, sample.Target, geometry.Profile.Body, geometry.Profile))
                throw new InvalidOperationException("Candidate did not preserve a legal destination.");
            fingerprint = unchecked((fingerprint ^ (ulong)cost) * 1099511628211UL);
        }
        if (requireFallback && (fallback != samples.Count || found != samples.Count))
            throw new InvalidOperationException("Coarse fallback fixture must recover every path with unrestricted A*.");
        return new
        {
            Found = found, Pending = pending, Fallback = fallback, Expanded = expanded, CoarseExpanded = coarseExpanded,
            TotalMs = durations.Sum(), QueryP95Ms = Percentile(durations, .95), MaxCostRatio = maxCostRatio,
            AllocatedBytes = allocated, PeakScratchArrayBytes = peakArrays, Fingerprint = fingerprint.ToString("X16")
        };
    }

    private static void ValidateSegment(RouteGeometry geometry, WorldPosition from, WorldPosition to)
    {
        if (!TerrainGeometry.Clear(geometry.Terrain, from, to, geometry.Profile.Body, geometry.Profile))
            throw new InvalidOperationException($"Unsafe candidate segment {from} → {to}.");
    }

    private static double Milliseconds(long stopwatchTicks) => TimeSpan.FromSeconds((double)stopwatchTicks / Stopwatch.Frequency).TotalMilliseconds;

    private static double Percentile(List<double> values, double fraction) =>
        values.Count == 0 ? 0 : values.Order().ElementAt((int)Math.Ceiling(values.Count * fraction) - 1);
}
