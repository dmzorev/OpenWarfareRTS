using System.Text.Json;
using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    private enum WaveTrial { Triple, Five, Late, Hold, Release, FiveRelease, Parked, Divert, LateDivert }

    // The same pair crosses in alternating directions. Check both destinations
    // before each turnaround so a new order cannot conceal a missed crossing.
    private sealed partial class Waves
    {
        private readonly WaveTrial _trial;
        private readonly List<object> _attempts = [];
        private readonly List<(int Due, EntityId Id, WorldPosition Goal)> _trips = [];
        private readonly int _hold, _release;
        private readonly WorldPosition _newGoal;
        private WorldPosition? _heldAt;
        private int _arrived, _movingAt6000, _controlAt6000;
        private long _settled;

        public Waves(WaveTrial trial, int change, List<WorldCommand> journal, Func<int, int, WorldPosition> point, TrafficPattern? pattern)
        {
            _trial = trial;
            _pattern = pattern;
            if (pattern is not null)
            {
                Schedule(pattern, change, journal, point);
                return;
            }
            if (trial == WaveTrial.Parked) return;
            int count = trial switch
            {
                WaveTrial.Triple or WaveTrial.Late => 3,
                WaveTrial.Five or WaveTrial.FiveRelease => 5,
                _ => 1
            };
            int gap = trial == WaveTrial.Late ? 185 : 150;
            for (int wave = 0; wave < count; wave++)
                for (int i = 0; i < 2; i++)
                {
                    int tick = change + 1 + wave * gap;
                    var id = new EntityId((uint)(37 + i));
                    var goal = point((wave % 2 == 0 ? 54 : 44) - i, 8 + i);
                    _trips.Add((tick + gap - 1, id, goal));
                    // The initial commands are shared with stone-cancel.
                    if (wave != 0) journal.Add(new(tick, 0, 6 + 2 * wave + i, CommandKind.Move, id, goal));
                }
            if (trial is WaveTrial.Divert or WaveTrial.LateDivert)
            {
                // Both vehicles turn away before entering the aisle. Exercise
                // withdrawal both before and during a multi-tick preview.
                int incoming = change + (trial == WaveTrial.Divert ? 151 : 186);
                int turn = change + (trial == WaveTrial.Divert ? 177 : 189);
                for (int i = 0; i < 2; i++)
                {
                    var id = new EntityId((uint)(37 + i));
                    journal.Add(new(incoming, 0, 6 + i, CommandKind.Move, id, point(44 - i, 8 + i)));
                    journal.Add(new(turn, 0, 8 + i, CommandKind.Move, id, point(54 - i, 8 + i)));
                }
            }
            if (trial is WaveTrial.Hold or WaveTrial.Release or WaveTrial.FiveRelease)
            {
                _hold = change + 83;
                journal.Add(new(_hold, 0, 6, CommandKind.HoldPosition, new(29)));
            }
            if (trial is WaveTrial.Release or WaveTrial.FiveRelease)
            {
                _release = _hold + 500;
                _newGoal = point(43, 9);
                journal.Add(new(_release, 0, 7, CommandKind.Move, new(29), _newGoal));
            }
        }

        public void Read(SimulationWorld world, SimulationWorld control, EntityPose[] poses, TrafficRetry retry)
        {
            foreach (var trip in _trips)
            {
                if (world.Tick != trip.Due) continue;
                if (!world.TryReadNavigationProgress(trip.Id, out var p, out _, out bool moving) || moving || p != trip.Goal)
                {
                    if (_pattern is not null)
                    {
                        _missed.Add((world.Tick, trip.Id));
                        continue;
                    }
                    throw new InvalidOperationException($"{_trial} {_pattern}: missed crossing for {trip.Id} at {world.Tick}.");
                }
                _arrived++;
            }
            if (_hold != 0 && world.Tick >= _hold && (_release == 0 || world.Tick < _release))
            {
                if (world.Tick == _hold) _heldAt = poses.Single(p => p.Id.Value == 29).Previous;
                if (!world.TryReadNavigationProgress(new(29), out var p, out _, out bool moving) || moving || p != _heldAt)
                    throw new InvalidOperationException($"{_trial}: hold was overridden at {world.Tick}.");
            }
            if (world.Tick == 6000)
            {
                _movingAt6000 = world.MovingCount;
                _controlAt6000 = control.MovingCount;
            }
            if (world.MovingCount > 0) _settled = 0;
            else if (_settled == 0) _settled = world.Tick;
            if (retry.Finished == world.Tick)
                _attempts.Add(new
                {
                    retry.ClearSince, retry.Started, retry.Issued, retry.Finished,
                    Cause = retry.Plan!.Stale ? "Stale" : retry.Plan.Cancellation?.Cause.ToString()
                });
        }

        public void Finish(SimulationWorld world, SimulationWorld control, EntityPose[] poses, TrafficRetry retry, ArrivalZone zone,
            long host, long simulation, long normal, long peak)
        {
            if (_pattern is { Predict: false } or { Stress: true })
            {
                ReportWindows(world, control, poses, retry, zone, host, simulation);
                return;
            }
            if (_arrived != _trips.Count) throw new InvalidOperationException($"{_trial}: incomplete wave sequence.");
            if (_trial is WaveTrial.Hold or WaveTrial.Parked)
            {
                if (retry.Plan is not null || retry.Scans * 9 > retry.Skipped || world.Report() != control.Report())
                    throw new InvalidOperationException($"{_trial}: excessive observation or unexpected intervention.");
            }
            else
            {
                if (world.MovingCount != 0 || control.MovingCount != 4 || retry.Finished == 0 || retry.Issued == 0 ||
                    retry.Plan?.Cancellation is not null || retry.Plan!.Executing)
                    throw new InvalidOperationException($"{_trial}: failed to resolve the queue.");
                foreach (var pose in poses)
                    if (!control.TryReadNavigationProgress(pose.Id, out _, out var goal, out _) || pose.Current != goal)
                        throw new InvalidOperationException($"{_trial}: lost destination of {pose.Id}.");
                if (_release != 0 && (retry.Skipped == 0 || retry.Started <= _release || retry.Plan.Contains(new(29)) ||
                    poses.Single(p => p.Id.Value == 29).Current != _newGoal))
                    throw new InvalidOperationException($"{_trial}: incorrect restart after releasing the corridor.");
            }
            if (_pattern is not null)
            {
                ReportWindows(world, control, poses, retry, zone, host, simulation);
                return;
            }
            VerifyWindows(retry);
            var report = new
            {
                Test = _trial.ToString(), world.Tick, Trips = _trips.Count, Arrived = _arrived, MovingAt6000 = _movingAt6000,
                ControlAt6000 = _controlAt6000, world.MovingCount, Control = control.MovingCount, Settled = _settled,
                retry.Scans, retry.Skipped, retry.Windows, Attempts = _attempts, Plan = retry.Plan?.Result(), world.Report().StateHash,
                StepMilliseconds = new
                {
                    Forecast = Milliseconds(retry.ForecastTicks), Host = Milliseconds(host), Simulation = Milliseconds(simulation),
                    Control = Milliseconds(normal), PeakHost = Milliseconds(peak)
                }
            };
            Console.WriteLine($"OPENRTS_STONE_WAVES {JsonSerializer.Serialize(report, Json)}");
        }

        private void VerifyWindows(TrafficRetry retry)
        {
            bool divert = _trial is WaveTrial.Divert or WaveTrial.LateDivert;
            if (_trial is WaveTrial.Triple or WaveTrial.Five or WaveTrial.Late || divert)
            {
                int expected = _trial is WaveTrial.Five or WaveTrial.Late ? 2 : 1;
                if (_attempts.Count != 1 || retry.Windows.Count != expected ||
                    retry.Windows.Any(w => w.Available >= w.Minimum ||
                        (divert ? w.Withdrawn is null || w.Observed is not null :
                            w.Observed is null || w.Observed > w.Tick + w.Minimum || w.Withdrawn is not null)))
                    throw new InvalidOperationException($"{_trial}: incorrect traffic window or wasted plan.");
                bool late = _trial is WaveTrial.Late or WaveTrial.LateDivert;
                if ((retry.Windows[0].PlanningTicks > 0) != late || retry.Windows.Skip(1).Any(w => w.PlanningTicks != 0))
                    throw new InvalidOperationException($"{_trial}: unexpected forecast phase.");
            }
            else if (retry.Windows.Count != 0)
                throw new InvalidOperationException($"{_trial}: unexpected deferral.");
        }
    }
}
