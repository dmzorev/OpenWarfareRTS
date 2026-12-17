using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    private const string InterruptionCase = "stone-east-36-near-south";
    private enum Interruption { Redirect, Stop, Hold, Group, Return, SameGoal, Queued, Crossing, Alongside, Occupied, Invalid }

    private static void CheckInterruption(Interruption test, Scenario scenario, ChainPlan plan, int ticks,
        int workers, bool reverseJobs, TrafficTrial? trial, WaveTrial? waves, TrafficPattern? pattern, ArrivalZone zone)
    {
        var world = scenario.World;
        int originalCount = world.Count;
        var grid = world.NavigationGrid!;
        WorldPosition Point(int x, int y)
        {
            var p = Center(grid, x, y);
            return p with { Elevation = grid.SurfaceElevationAt(p) };
        }

        int start = (int)world.Tick + 1;
        int change = start + (test switch
        {
            Interruption.Hold => 80,
            Interruption.Return => 225,
            Interruption.Crossing or Interruption.Alongside => 40,
            _ => 13
        });

        var helper = new EntityId(29);
        var leader = new EntityId(35);
        var journal = new List<WorldCommand>();
        switch (test)
        {
            case Interruption.Redirect:
            case Interruption.Return:
                journal.Add(new(change, 0, 2, CommandKind.Move, helper, Point(43, 9)));
                break;
            case Interruption.Stop:
            case Interruption.Hold:
                journal.Add(new(change, 0, 2, test == Interruption.Stop ? CommandKind.Stop : CommandKind.HoldPosition, helper));
                break;
            case Interruption.Group:
                journal.Add(new(change, 0, 2, CommandKind.MoveSelected, Position: Point(43, 9),
                    Recipients: new([helper, new(34), new(28)])));
                break;
            case Interruption.SameGoal:
                world.TryReadNavigationProgress(leader, out _, out var goal, out _);
                journal.Add(new(change, 0, 2, CommandKind.Move, leader, goal));
                break;
            case Interruption.Queued:
                journal.Add(new(change, 0, 2, CommandKind.Stop, leader, Queued: true));
                break;
            case Interruption.Crossing:
            case Interruption.Alongside:
                for (int i = 0; i < 2; i++)
                {
                    int y = test == Interruption.Crossing ? 8 + i : 7;
                    journal.Add(new(change, 0, 2 + i, CommandKind.Spawn, Position: Point(44 - i, y), UnitType: pattern is not null && i == 1 ? 3 : 0, Owner: 1));
                    journal.Add(new(change + 1, 0, 4 + i, CommandKind.Move, new((uint)(37 + i)), Point(54 - i, y)));
                }
                break;
            case Interruption.Invalid:
                journal.Add(new(change, 0, 2, CommandKind.Follow, leader, TargetEntity: leader));
                break;
            case Interruption.Occupied:
                journal.Add(new(change, 0, 2, CommandKind.Spawn, Position: Point(48, 17), Owner: 1));
                break;
        }

        if (trial == TrafficTrial.Redirect)
            journal.Add(new(change + 83, 0, 6, CommandKind.Move, helper, Point(43, 9)));
        if (trial == TrafficTrial.Hold)
            journal.Add(new(change + 83, 0, 6, CommandKind.HoldPosition, helper));
        var waveRun = waves is { } wave ? new Waves(wave, change, journal, Point, pattern) : null;
        TrafficRetry? retry = null;
        long hostTicks = 0, stepTicks = 0, normalTicks = 0, peakHost = 0;
        WorldPosition? heldAt = null;
        bool uninterrupted = test is Interruption.Alongside or Interruption.Invalid;
        bool rejected = false;
        int compared = 0;
        var poses = new EntityPose[world.Count];
        SimulationWorld? control = null;
        try
        {
            for (int tick = start; tick <= ticks; tick++)
            {
                if (retry is { Issued: > 0 } && tick == retry.Issued + 10)
                {
                    if (trial == TrafficTrial.StopRetry) journal.Add(new(tick, 0, 6, CommandKind.Stop, helper));
                    if (trial == TrafficTrial.SecondWave)
                        journal.Add(new(tick, 0, 6, CommandKind.Spawn, Position: Point(48, 17), Owner: 1));
                }
                var commands = journal.Where(c => c.Tick == tick).ToArray();
                // Replay from just before cancellation without issuing the external schedule.
                var snapshot = tick >= change && plan.Executing && !uninterrupted ? world.CaptureSnapshot() : null;
                world.TryReadNavigationProgress(helper, out var before, out _, out _);
                plan.Issue(world);
                bool measure = retry is not null;
                long begin = measure ? Stopwatch.GetTimestamp() : 0;
                retry?.Issue(world, scenario.Types, poses, ticks);
                long step = measure ? Stopwatch.GetTimestamp() : 0;
                world.Step(commands);
                if (measure) stepTicks += Stopwatch.GetTimestamp() - step;
                plan.CheckStep(world);
                if (world.Count != poses.Length) poses = new EntityPose[world.Count];
                world.CopyPoses(poses);
                CheckSweeps(world, scenario.Types, poses);
                // Only spawns occur here. The original convoy keeps its dense indices.
                if (pattern is not null) zone.Read(poses.AsSpan(0, originalCount), tick);
                if (retry is not null)
                {
                    long read = Stopwatch.GetTimestamp();
                    retry.Read(world, poses);
                    long cost = step - begin + (Stopwatch.GetTimestamp() - read);
                    hostTicks += cost;
                    peakHost = Math.Max(peakHost, cost);
                }
                if (trial == TrafficTrial.Hold && tick == change + 83) heldAt = before;
                if (heldAt.HasValue) AssertStopped(helper, heldAt.Value);
                if (trial == TrafficTrial.StopRetry && retry?.Plan?.Cancellation?.Tick == tick) AssertStopped(helper, before);
                if (tick == change && test is Interruption.Hold or Interruption.Stop)
                    AssertStopped(helper, before);
                foreach (var e in world.Events)
                {
                    if (test == Interruption.Invalid && tick == change && e.Kind == WorldEventKind.InvalidOrder && e.Entity == leader)
                    {
                        rejected = true;
                        continue;
                    }
                    if (e.Kind is WorldEventKind.InvalidOrder or WorldEventKind.CellBlocked or
                    WorldEventKind.CellOccupied or WorldEventKind.NoRoute or WorldEventKind.MissingEntity)
                        throw new InvalidOperationException($"{test}: {e.Kind} for {e.Entity} at {tick}.");
                }
                if (plan.Cancellation is not null && control is null)
                {
                    if (snapshot is null || plan.Executing || world.NavigationMovementDiagnostics.Reservation is not null)
                        throw new InvalidOperationException($"{test}: unexpected reservation state at {tick}.");
                    if (trial is not null || waveRun is not null)
                        retry = TrafficRetry.AfterCancellation(world.NavigationMovementDiagnostics, plan, pattern?.Predict ?? true);
                    control = SimulationWorld.RestoreSnapshot(snapshot, () => (pattern?.Scenario(workers, reverseJobs) ?? Create(InterruptionCase, workers, reverseJobs)).World);
                    control.NavigationMovementDiagnostics.Recovery = GroundMovement.RecoveryMode.Normal;
                    if (pattern is not null) waveRun!.ObserveControl(control, plan.Scope!);
                }
                if (control is not null)
                {
                    long normal = measure ? Stopwatch.GetTimestamp() : 0;
                    control.Step(commands);
                    if (measure) normalTicks += Stopwatch.GetTimestamp() - normal;
                    waveRun?.Read(world, control, poses, retry!);
                    if (retry is { HasIssued: true }) continue;
                    compared++;
                    if (world.Report() != control.Report() || !world.Events.SequenceEqual(control.Events))
                        throw new InvalidOperationException($"{test}: stale reservation at {tick}.");
                }
            }
            var cancel = plan.Cancellation;
            var cause = test is Interruption.Crossing or Interruption.Occupied
                ? GroundMovement.CancellationCause.CrossTraffic : GroundMovement.CancellationCause.OrderChanged;
            uint actor = test switch
            {
                Interruption.Crossing or Interruption.Occupied => 37,
                Interruption.SameGoal or Interruption.Queued => leader.Value,
                Interruption.Group => 28,
                _ => helper.Value
            };
            long expectedTick = test switch
            {
                Interruption.Queued => change + 105, // Stop activates after the assigned slot is reached.
                Interruption.Crossing => change + 27, // The leading vehicle approaches the aisle.
                _ => change
            };
            if (uninterrupted ? cancel is not null || plan.Executing || world.MovingCount != 0 :
                cancel?.Cause != cause || cancel.Actor.Value != actor || cancel.Tick != expectedTick || compared == 0)
                throw new InvalidOperationException($"{test}: unexpected outcome {cancel} at {ticks}.");
            if (test == Interruption.Invalid && !rejected)
                throw new InvalidOperationException("Expected a rejected order.");
            if (test is Interruption.Redirect or Interruption.Return) AssertStopped(helper, Point(43, 9));
            if (waveRun is not null)
            {
                waveRun.Finish(world, control!, poses, retry!, zone, hostTicks, stepTicks, normalTicks, peakHost);
                return;
            }
            if (test is Interruption.Crossing or Interruption.Alongside)
                for (int i = 0; i < 2; i++)
                    AssertStopped(new((uint)(37 + i)), Point(54 - i, test == Interruption.Crossing ? 8 + i : 7));

            if (trial is not null)
            {
                if (trial is TrafficTrial.Crossing or TrafficTrial.Redirect)
                {
                    if (retry is not { ClearSince: > 0, Issued: > 0, Finished: > 0, Plan.Cancellation: null } ||
                        retry.Started <= retry.ClearSince || retry.Issued < retry.Started || world.MovingCount != 0 ||
                        control?.MovingCount != 4)
                        throw new InvalidOperationException($"{trial}: recovery failed or control changed.");
                    foreach (var pose in poses)
                    {
                        if (!control.TryReadNavigationProgress(pose.Id, out _, out var goal, out _))
                            throw new InvalidOperationException($"{trial}: missing control vehicle {pose.Id}.");
                        AssertStopped(pose.Id, goal);
                    }
                    if (trial == TrafficTrial.Redirect)
                    {
                        if (retry.Plan.Contains(helper)) throw new InvalidOperationException("Reassigned helper enlisted.");
                        AssertStopped(helper, Point(43, 9));
                    }
                }
                else if (trial is TrafficTrial.StopRetry or TrafficTrial.SecondWave)
                {
                    bool stop = trial == TrafficTrial.StopRetry;
                    var expected = stop ? GroundMovement.CancellationCause.OrderChanged : GroundMovement.CancellationCause.CrossTraffic;
                    if (retry?.Plan?.Cancellation is not { } stopped || stopped.Cause != expected ||
                        stopped.Actor != (stop ? helper : new EntityId(39)) || stopped.Tick != retry.Issued + 10 || retry.Plan.Executing)
                        throw new InvalidOperationException($"{trial}: the fresh plan was not cancelled.");
                }
                else if (retry?.Plan is not null)
                    throw new InvalidOperationException($"{trial}: unnecessary retry.");

                var report = new
                {
                    Test = trial.ToString(), CancelTick = cancel?.Tick, ComparedTicks = compared,
                    retry?.ClearSince, retry?.Started, retry?.Issued, retry?.Finished,
                    CancelledAgain = retry?.Plan?.Cancellation?.Cause.ToString(),
                    world.MovingCount, Control = control?.MovingCount, world.Report().StateHash,
                    Plan = retry?.Plan?.Result(),
                    StepMilliseconds = new
                    {
                        Host = Milliseconds(hostTicks), PeakHost = Milliseconds(peakHost),
                        Simulation = Milliseconds(stepTicks), Control = Milliseconds(normalTicks)
                    }
                };
                Console.WriteLine($"OPENRTS_STONE_RESUME {JsonSerializer.Serialize(report, Json)}");
                return;
            }
            var result = new
            {
                Test = test.ToString(), Start = start, Change = change, Cause = cancel?.Cause.ToString(),
                Actor = cancel?.Actor.Value, CancelTick = cancel?.Tick, ComparedTicks = compared,
                Units = world.Count, world.MovingCount, world.Report().StateHash
            };
            Console.WriteLine($"OPENRTS_STONE_CANCEL {JsonSerializer.Serialize(result, Json)}");
        }
        finally { retry?.Dispose(); control?.Dispose(); }

        void AssertStopped(EntityId id, WorldPosition at)
        {
            if (!world.TryReadNavigationProgress(id, out var current, out _, out bool moving) || current != at || moving)
                throw new InvalidOperationException($"{test}: vehicle {id} failed to stop at {at}.");
        }
    }
}
