using OpenWarfareRTS.Core;
using static OpenWarfareRTS.Core.Geometry.MovementMath;

internal static partial class LocalNavigationBenchmark
{
    private enum TrafficTrial { Crossing, Redirect, Hold, Occupied, Alongside, StopRetry, SecondWave }

    private sealed record TrafficGroup(long Cohort, HashSet<EntityId> Members);

    // The last interrupted plan supplies the corridors to observe only
    // until the next quiet interval. Never replay its legs or assignments.
    private sealed partial class TrafficRetry : IDisposable
    {
        private const int ClearTicks = 8, SleepAfter = 32, RecheckTicks = 64;
        private int _quietWindow = ClearTicks;
        private EntityId _occupant;
        private WorldPosition _occupiedAt;
        private long _refresh, _stationarySince;
        private bool _watching, _forecast, _predict;
        private long _firstPossible;
        public int Scans { get; private set; }
        public long ForecastTicks { get; private set; }
        public int Skipped { get; private set; }
        public bool HasIssued { get; private set; }
        private readonly GroundMovement _movement;
        private GroundMovement.ReservationScope _old;
        private readonly HashSet<EntityId> _group = [];
        private readonly Dictionary<EntityId, (EntityId Other, long Start, long Tick)> _waits = [];
        private readonly HashSet<EntityId> _moved = [];
        private readonly HashSet<EntityId> _blockers = [];
        private readonly Dictionary<EntityId, EntityId> _blocked = [];
        private long _tick;
        private int _clearTicks;
        private bool _busy;
        public ChainPlan? Plan { get; private set; }
        public long ClearSince { get; private set; }
        public long Started { get; private set; }
        public long Issued { get; private set; }
        public long Finished { get; private set; }

        public static TrafficRetry? AfterCancellation(GroundMovement movement, ChainPlan plan, bool predict = true) =>
            plan.Scope is { Cancellation.Cause: GroundMovement.CancellationCause.CrossTraffic } scope
                ? new TrafficRetry(movement, scope) { _predict = predict } : null;

        private TrafficRetry(GroundMovement movement, GroundMovement.ReservationScope old)
        {
            _movement = movement;
            _old = old;
            Watch();
        }

        private void Watch()
        {
            _watching = true;
            _clearTicks = 0;
            _waits.Clear();
            _occupant = default;
            Subscribe(true);
        }

        private void Subscribe(bool enabled)
        {
            if (_forecast == enabled) return;
            if (enabled)
            {
                _movement.ObserveNavigationForecast += Observe;
                _movement.ObserveLocalNavigation += Blocked;
                _firstPossible = long.MaxValue;
            }
            else
            {
                _movement.ObserveNavigationForecast -= Observe;
                _movement.ObserveLocalNavigation -= Blocked;
            }
            _forecast = enabled;
        }

        private void Observe(long tick, NavigationGrid grid, int speed, ReadOnlySpan<NavigationForecastIntent> intents)
        {
            _tick = tick;
            _entry = long.MaxValue;
            Scans++;
            var previous = _occupant;
            _occupant = default;
            _busy = false;
            _group.Clear();
            foreach (ref readonly var intent in intents)
            {
                if (intent.Cohort == _old.Cohort)
                {
                    _group.Add(intent.Id);
                    continue;
                }
                if (_occupant != default) continue;
                if (_old.Blocks(intent.Position, intent.Body))
                {
                    _busy = true;
                    if (previous != intent.Id || _occupiedAt != intent.Position)
                        _stationarySince = tick;
                    _occupant = intent.Id;
                    _occupiedAt = intent.Position;
                    _refresh = tick + RecheckTicks;
                    continue;
                }
                if (!intent.Moving) continue;
                var path = intent.LocalPath.Span;
                var route = intent.Route.Span;
                var next = !path.IsEmpty ? path[0] : intent.Waypoint ?? (route.IsEmpty ? intent.Position : route[0]);
                if (_old.Blocks(StepTowards(intent.Position, next, grid.CellSize / 2), intent.Body))
                    _busy = true;
                else if (_predict && !_busy && _clearTicks + 1 >= _quietWindow && tick >= _firstPossible)
                    Predict(tick, grid, speed, intent);
            }
        }

        private void Blocked(LocalNavigationEvent e)
        {
            if (e.Kind != LocalNavigationEventKind.BodyBlocked || !_group.Contains(e.Actor) || !_group.Contains(e.Other)) return;
            var start = _waits.TryGetValue(e.Actor, out var last) && last.Other == e.Other && last.Tick == _tick - 1
                ? last.Start : _tick;
            _waits[e.Actor] = (e.Other, start, _tick);
            _firstPossible = Math.Min(_firstPossible, start + StableBlockTicks - 1);
        }

        public void Issue(SimulationWorld world, UnitDefinition[] types, EntityPose[] poses, int deadline)
        {
            if (_watching && Plan is not { Planning: true })
            {
                // A stationary foreign body is sufficient proof of occupancy.
                // Recheck identity and position each tick, refresh the forecast
                // periodically, and require fresh wait edges after waking.
                if (_occupant != default)
                {
                    bool parked = world.Tick + 1 - _stationarySince >= SleepAfter && world.Tick + 1 < _refresh &&
                        world.TryReadNavigationProgress(_occupant, out var at, out _, out _) && at == _occupiedAt;
                    Subscribe(!parked);
                    if (parked) Skipped++;
                    return;
                }
                if (_tick != world.Tick || _clearTicks < _quietWindow || world.Tick < _firstPossible) return;
                _blockers.Clear();
                _blocked.Clear();
                foreach (var (id, edge) in _waits)
                {
                    if (edge.Tick != world.Tick || edge.Tick - edge.Start + 1 < StableBlockTicks || _moved.Contains(edge.Other)) continue;
                    _blocked.Add(id, edge.Other);
                    _blockers.Add(edge.Other);
                }
                if (_blocked.Count == 0) return;
                // Do not plan for a partial queue while
                // another edge of the same chain is still settling.
                foreach (var (id, edge) in _waits)
                    if (edge.Tick == world.Tick && !_blocked.ContainsKey(id) &&
                        (_blocked.ContainsKey(edge.Other) || _blockers.Contains(id) || _blockers.Contains(edge.Other))) return;
                if (_predict && _pending is null) _minimum = RequiredTicks(world, types, poses);
                if (Defer(world.Tick)) return;
                ClearSince = world.Tick - _clearTicks + 1;
                Started = world.Tick + 1;
                Issued = Finished = 0;
                Plan = new ChainPlan(world.NavigationGrid!, local: true, retryDeadline: deadline, allowRow: true,
                    trafficGroup: new(_old.Cohort, new(_group)));
                Plan.Start(world, types, poses, _blocked);
            }
            if (Plan is null) return;
            if (Plan.Planning)
            {
                // Keep observing while the preview is built. A new order can
                // arrive after the initial check. Pause without reserving any body.
                if (Started <= world.Tick && Defer(world.Tick)) return;
                Plan.PlanTick(world, poses);
                if (!Plan.Planning)
                {
                    _watching = false;
                    Subscribe(false);
                }
            }
            if (!Plan.Executing) return;
            if (Issued == 0) Issued = world.Tick + 1;
            HasIssued = true;
            Plan.Issue(world);
        }

        public void Read(SimulationWorld world, EntityPose[] poses)
        {
            if (!_watching && Plan is not null)
            {
                Plan.CheckStep(world);
                if (Plan.Planning || Plan.Executing || Finished != 0) return;
                Finished = world.Tick;
                if (Plan.Stale || Plan.Cancellation?.Cause == GroundMovement.CancellationCause.CrossTraffic)
                {
                    // A second interruption can occur during preview or execution.
                    // Require a full quiet window before spending another search.
                    if (Plan.Scope is not null) _old = Plan.Scope;
                    _quietWindow = StableBlockTicks;
                    Watch();
                }
                return;
            }
            if (!_forecast || _tick != world.Tick) return;
            ForecastTicks += _movement.NavigationForecastTicks;
            _moved.Clear();
            foreach (var pose in poses)
                if (pose.Current != pose.Previous)
                {
                    _moved.Add(pose.Id);
                    _waits.Remove(pose.Id);
                }
            if (_busy && Plan is { Planning: true })
            {
                Plan.Dispose();
                Plan = null;
                _quietWindow = StableBlockTicks;
            }
            if (_busy && _pending is not null)
            {
                // A wave caught before any work permits an earlier preview.
                // Keep the full cooldown when a search had to be discarded.
                if (_pending.PlanningTicks == 0) _quietWindow = StableBlockTicks - ClearTicks;
                _pending.Observed = _tick;
                _pending = null;
            }
            if (_busy) _clearTicks = 0;
            else _clearTicks++;
        }

        public void Dispose()
        {
            Subscribe(false);
            Plan?.Dispose();
        }
    }
}
