using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

internal static partial class NavigationBaselineBenchmark
{
    private readonly record struct Milestone(int Tick, double StepMs);

    private sealed class Receiver(WorldPosition start, WorldPosition? requested)
    {
        internal readonly WorldPosition Start = start;
        internal readonly WorldPosition? Requested = requested;
        internal WorldPosition Target = start;
        internal Milestone? FirstStep, Arrival;
        internal bool Rejected;
    }

    private sealed record LiveRun(double ColdTickMs, double EditTickMaxMs, double ActiveP95Ms, double MaxTickMs, double StepMs,
        int Receivers, int Started, int Arrived, int RequestedArrivals, Milestone? FirstStep, Milestone? LastFirstStep,
        Milestone? FirstArrival, Milestone? LastArrival, int Fields, int GroupTrees, int Corridors, int CorridorFieldFallbacks,
        int CorridorWaits, int GlobalRoutes, int GlobalFallbacks, int GlobalGraphBuilds, int GlobalGraphHits,
        int MovingAtEnd, int NoRoute, int Adjusted, int LocalSearches, int Yields, int QueueWaits, string StateHash);

    internal static void CompareLiveRoutes(string contentRoot, int workers, bool reverse, int ticks, TextWriter output)
    {
        if (ticks < 32) throw new ArgumentOutOfRangeException(nameof(ticks), "Use at least 32 ticks to include pending requests and edits.");
        var fields = PreparationCases(contentRoot, workers, reverse, ticks).ToArray();
        var corridors = PreparationCases(contentRoot, workers, reverse, ticks, coarseCorridors: true).ToArray();
        for (int i = 0; i < fields.Length; i++)
        {
            if (fields[i].Name is not ("wall-M" or "group-M" or "build-destroy" or "old-quarry")) continue;
            MeasureLiveRoutes(fields[i] with { Ticks = 32 });
            MeasureLiveRoutes(corridors[i] with { Ticks = 32 });
        }

        for (int i = 0; i < fields.Length; i++)
        {
            bool corridorsFirst = ((i & 1) != 0) != reverse;
            var first = MeasureLiveRoutes(corridorsFirst ? corridors[i] : fields[i]);
            var second = MeasureLiveRoutes(corridorsFirst ? fields[i] : corridors[i]);
            var (baseline, experiment) = corridorsFirst ? (second, first) : (first, second);
            var name = fields[i].Name;
            if (baseline.Corridors != 0 || experiment.NoRoute > baseline.NoRoute ||
                baseline.Receivers == 1 && baseline.Arrived > experiment.Arrived && ticks >= 1024)
                throw new InvalidOperationException($"Route selection or arrival regressed in {name}: {JsonSerializer.Serialize(new { baseline, experiment })}");
            if (name == "shared-32" && (experiment.Corridors != 0 || experiment.Fields != 1) ||
                name == "group-M" && (experiment.Corridors != 0 || experiment.GroupTrees == 0) ||
                name is "wall-256" or "wall-512" or "coarse-fallback" && experiment.Corridors == 0)
                throw new InvalidOperationException($"Unexpected route selection in {name}.");
            if (name == "unique-32" && ticks >= 1024 &&
                (experiment.Arrived < baseline.Arrived || experiment.Arrived == baseline.Arrived &&
                    experiment.LastArrival.GetValueOrDefault().Tick > baseline.LastArrival.GetValueOrDefault().Tick))
                throw new InvalidOperationException($"Pending corridors changed crowd arrivals in {name}.");
            output.WriteLine("OPENRTS_NAVIGATION_LIVE:" + JsonSerializer.Serialize(new
            {
                Case = name, Workers = workers, Reverse = reverse, fields[i].Ticks, Baseline = baseline, Corridors = experiment
            }));
        }
    }

    private static LiveRun MeasureLiveRoutes(Case item)
    {
        using var world = item.Create();
        var commands = item.Commands(world);
        var receivers = new Dictionary<EntityId, Receiver>();
        foreach (var command in commands)
            if (command.Kind == CommandKind.Move && world.TryReadNavigationProgress(command.Entity, out var position, out _, out _))
                receivers.Add(command.Entity, new(position, command.Position));
        if (commands.Any(command => command.Kind == CommandKind.MoveGroup))
        {
            var poses = new EntityPose[world.Count];
            world.CopyPoses(poses);
            foreach (var pose in poses) receivers.Add(pose.Id, new(pose.Current, null));
        }

        var planner = world.NavigationDiagnostics!.Planner;
        int searches = 0, yields = 0, queueWait = 0;
        var active = new List<double>();
        double cold = 0, edits = 0, peak = 0, total = 0;
        int fields = 0, trees = 0, noRoute = 0, adjusted = 0;
        for (int tick = 1; tick <= item.Ticks; tick++)
        {
            var batch = tick == 1 ? commands : item.PerTick?.Invoke(world, tick) ?? [];
            int revision = planner.Grid.Revision;
            bool movingBefore = world.MovingCount > 0;
            int prepared = world.GlobalMovesPrepared;
            int fallenBack = world.GlobalMovesFallenBack;
            long started = Stopwatch.GetTimestamp();
            world.Step(batch);
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            total += elapsed;
            peak = Math.Max(peak, elapsed);
            if (tick == 1) cold = elapsed;
            if (planner.Grid.Revision != revision) edits = Math.Max(edits, elapsed);
            if (movingBefore || batch.Length != 0 || prepared != world.GlobalMovesPrepared || fallenBack != world.GlobalMovesFallenBack) active.Add(elapsed);
            fields += world.NavigationBuiltFields;
            trees += world.GroupRouteBuilds;
            searches += world.NavigationLocalSearches;
            yields += world.NavigationYields;
            queueWait += world.NavigationQueueWaitingCount;
            foreach (var entry in world.Events)
            {
                if (entry.Kind == WorldEventKind.NoRoute)
                {
                    noRoute++;
                    if (receivers.TryGetValue(entry.Entity, out var rejected)) rejected.Rejected = true;
                }
                if (entry.Kind == WorldEventKind.DestinationAdjusted) adjusted++;
            }
            foreach (var (id, receiver) in receivers)
            {
                if (!world.TryReadNavigationProgress(id, out var position, out var target, out bool moving))
                { receiver.Arrival = null; continue; }
                if (position != receiver.Start) receiver.FirstStep ??= new(tick, total);
                if (target != receiver.Target) { receiver.Target = target; receiver.Arrival = null; }
                if (receiver.Rejected || moving || position != target) receiver.Arrival = null;
                else if (receiver.FirstStep is not null || receiver.Requested == position)
                    receiver.Arrival ??= new(tick, total);
            }
        }

        var starts = receivers.Values.Select(receiver => receiver.FirstStep).OfType<Milestone>().OrderBy(mark => mark.Tick).ToArray();
        var arrivals = receivers.Values.Select(receiver => receiver.Arrival).OfType<Milestone>().OrderBy(mark => mark.Tick).ToArray();
        int requestedArrivals = receivers.Values.Count(receiver => receiver.Arrival is not null && receiver.Requested == receiver.Target);
        return new(cold, edits, Percentile(active, .95), peak, total, receivers.Count, starts.Length, arrivals.Length, requestedArrivals,
            starts.Length == 0 ? null : starts[0], starts.Length == 0 ? null : starts[^1],
            arrivals.Length == 0 ? null : arrivals[0], arrivals.Length == 0 ? null : arrivals[^1],
            fields, trees, planner.CorridorRoutes, planner.CorridorFieldFallbacks, planner.CorridorWaits,
            world.GlobalMovesPrepared, world.GlobalMovesFallenBack, world.GlobalNavigation.GraphBuilds, world.GlobalNavigation.GraphHits,
            world.MovingCount, noRoute, adjusted, searches, yields, queueWait, world.Report().StateHash);
    }
}
