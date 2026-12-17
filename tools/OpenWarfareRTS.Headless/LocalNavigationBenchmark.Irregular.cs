using System.Text.Json;
using OpenWarfareRTS.Core;
using static OpenWarfareRTS.Core.Geometry.MovementMath;

internal static partial class LocalNavigationBenchmark
{
    private sealed record TrafficPattern(int Speed, int Gap, int Drift, bool Turn, bool Predict = true)
    {
        public Scenario Scenario(int workers, bool reverse) =>
            Relief(InterruptionCase, workers, reverse, StoneCases[InterruptionCase], Speed);

        public bool Stress => Drift is 1 or -2;

        public static IEnumerable<TrafficPattern> Cases(bool stress)
        {
            foreach (int speed in new[] { 96, 128, 160 })
            {
                if (stress)
                {
                    yield return new(speed, 192, 1, false);
                    yield return new(speed, 192, -2, false);
                    continue;
                }
                yield return new(speed, 154, 0, false);
                yield return new(speed, 178, -1, false);
                yield return new(speed, 192, -1, false);
                yield return new(speed, 166, 0, true);
            }
        }
    }

    private sealed partial class Waves
    {
        private readonly TrafficPattern? _pattern;
        private readonly List<long> _busyTicks = [];
        private readonly List<(long Tick, EntityId Id)> _missed = [];

        private void Schedule(TrafficPattern pattern, int change, List<WorldCommand> journal, Func<int, int, WorldPosition> point)
        {
            int start = change + 1;
            int[] offsets = [0, pattern.Gap, pattern.Gap + 211, pattern.Gap + 382, pattern.Gap + 575];
            for (int wave = 0; wave < offsets.Length; wave++)
                for (int i = 0; i < 2; i++)
                {
                    int tick = start + offsets[wave];
                    var id = new EntityId((uint)(37 + i));
                    if (pattern.Turn && wave == 2) continue;
                    bool west = wave % 2 == 1;
                    var goal = point((west ? 44 : 54) - i, 8 + i + (west ? pattern.Drift : 0));
                    if (wave != 0) journal.Add(new(tick, 0, 6 + 4 * wave + i, CommandKind.Move, id, goal));
                    if (wave == 1 && pattern.Turn)
                    {
                        goal = point(54 - i, 8 + i);
                        journal.Add(new(tick + 14, 0, 8 + 4 * wave + i, CommandKind.Move, id, goal));
                    }
                    _trips.Add((wave + 1 == offsets.Length ? tick + 210 : start + offsets[wave + 1] - 1, id, goal));
                }
        }

        // Monitor the independent replay even after a withdrawal or a successful
        // reservation. Only actual approaches in the original corridor count.
        public void ObserveControl(SimulationWorld control, GroundMovement.ReservationScope scope)
        {
            control.NavigationMovementDiagnostics.ObserveNavigationForecast += Observe;
            void Observe(long tick, NavigationGrid grid, int speed, ReadOnlySpan<NavigationForecastIntent> intents)
            {
                foreach (ref readonly var intent in intents)
                {
                    if (intent.Cohort == scope.Cohort) continue;
                    var path = intent.LocalPath.Span;
                    var route = intent.Route.Span;
                    var next = !path.IsEmpty ? path[0] : intent.Waypoint ?? (route.IsEmpty ? intent.Position : route[0]);
                    if (!scope.Blocks(intent.Position, intent.Body) &&
                        (!intent.Moving || !scope.Blocks(StepTowards(intent.Position, next, grid.CellSize / 2), intent.Body))) continue;
                    _busyTicks.Add(tick);
                    return;
                }
            }
        }

        private void ReportWindows(SimulationWorld world, SimulationWorld control, EntityPose[] poses, TrafficRetry retry, ArrivalZone zone, long host, long simulation)
        {
            if (_arrived + _missed.Count != _trips.Count)
                throw new InvalidOperationException("Run the entire wave sequence before scoring it.");
            int offTarget = 0;
            foreach (var pose in poses)
            {
                if (!control.TryReadNavigationProgress(pose.Id, out _, out var goal, out _))
                    throw new InvalidOperationException($"Missing control vehicle {pose.Id}.");
                if (pose.Current != goal) offTarget++;
            }
            int unconfirmed = 0;
            foreach (var estimate in retry.Windows)
            {
                if (estimate.Tick + estimate.Minimum > world.Tick) throw new InvalidOperationException("Incomplete observation.");
                if (!_busyTicks.Exists(t => t > estimate.Tick && t <= estimate.Tick + estimate.Minimum)) unconfirmed++;
            }
            var report = new
            {
                Pattern = _pattern, world.MovingCount, Due = _trips.Count, Settled = _settled, Arrived = _arrived, retry.Windows, Unconfirmed = unconfirmed,
                Zone = zone.Result(), OffTarget = offTarget, Missed = _missed.Select(m => new { m.Tick, m.Id }),
                Attempts = _attempts, world.Report().StateHash,
                StepMilliseconds = new { Host = Milliseconds(host), Simulation = Milliseconds(simulation), Forecast = Milliseconds(retry.ForecastTicks) }
            };
            Console.WriteLine($"OPENRTS_STONE_IRREGULAR {JsonSerializer.Serialize(report, Json)}");
        }
    }
}
