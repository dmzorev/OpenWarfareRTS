using System.Text.Json;
using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    private const string InterruptionCase = "stone-east-36-near-south";
    private enum Interruption { Redirect, Stop, Hold, Group, Return, SameGoal, Queued, Crossing, Alongside, Occupied, Invalid }

    private static void CheckInterruption(Interruption test, Scenario scenario, ChainPlan plan, int ticks,
        int workers, bool reverseJobs)
    {
        var world = scenario.World;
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
                    journal.Add(new(change, 0, 2 + i, CommandKind.Spawn, Position: Point(44 - i, y), Owner: 1));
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

        bool uninterrupted = test is Interruption.Alongside or Interruption.Invalid;
        bool rejected = false;
        int compared = 0;
        var poses = new EntityPose[world.Count];
        SimulationWorld? control = null;
        try
        {
            for (int tick = start; tick <= ticks; tick++)
            {
                var commands = journal.Where(c => c.Tick == tick).ToArray();
                // Replay from just before cancellation without issuing the external schedule.
                var snapshot = tick >= change && plan.Executing && !uninterrupted ? world.CaptureSnapshot() : null;
                world.TryReadNavigationProgress(helper, out var before, out _, out _);
                plan.Issue(world);
                world.Step(commands);
                plan.CheckStep(world);
                if (world.Count != poses.Length) poses = new EntityPose[world.Count];
                world.CopyPoses(poses);
                CheckSweeps(world, scenario.Types, poses);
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
                    control = SimulationWorld.RestoreSnapshot(snapshot, () => Create(InterruptionCase, workers, reverseJobs).World);
                }
                if (control is not null)
                {
                    control.Step(commands);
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
            if (test is Interruption.Crossing or Interruption.Alongside)
                for (int i = 0; i < 2; i++)
                    AssertStopped(new((uint)(37 + i)), Point(54 - i, test == Interruption.Crossing ? 8 + i : 7));

            var result = new
            {
                Test = test.ToString(), Start = start, Change = change, Cause = cancel?.Cause.ToString(),
                Actor = cancel?.Actor.Value, CancelTick = cancel?.Tick, ComparedTicks = compared,
                Units = world.Count, world.MovingCount, world.Report().StateHash
            };
            Console.WriteLine($"OPENRTS_STONE_CANCEL {JsonSerializer.Serialize(result, Json)}");
        }
        finally { control?.Dispose(); }

        void AssertStopped(EntityId id, WorldPosition at)
        {
            if (!world.TryReadNavigationProgress(id, out var current, out _, out bool moving) || current != at || moving)
                throw new InvalidOperationException($"{test}: vehicle {id} failed to stop at {at}.");
        }
    }
}
