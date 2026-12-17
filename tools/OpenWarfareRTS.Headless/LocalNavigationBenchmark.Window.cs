using OpenWarfareRTS.Core;
using static OpenWarfareRTS.Core.Geometry.MovementMath;

internal static partial class LocalNavigationBenchmark
{
    private sealed record WindowEstimate(long Tick, long Entry, int Minimum, int PlanningTicks)
    {
        public long Available => Entry - Tick - 1;
        public long? Observed { get; set; }
        public long? Withdrawn { get; set; }
    }

    private sealed partial class TrafficRetry
    {
        private const int Horizon = 64;
        private long _entry;
        private (EntityId Actor, WorldPosition Target) _approach, _deferred;
        private int _minimum;
        private WindowEstimate? _pending;
        public List<WindowEstimate> Windows { get; } = [];

        // Follow observed waypoints at terrain speed, without guessing future
        // commands, acceleration or turns. Never retain a borrowed route span.
        private void Predict(long tick, NavigationGrid grid, int speed, in NavigationForecastIntent intent)
        {
            var local = intent.LocalPath.Span;
            var route = intent.Route.Span;
            var waypoint = intent.Waypoint;
            var first = !local.IsEmpty ? local[0] : waypoint ?? (route.IsEmpty ? intent.Position : route[0]);
            if (_pending is not null && _deferred == (intent.Id, first) && tick < _pending.Entry)
            {
                _entry = Math.Min(_entry, _pending.Entry);
                return;
            }
            int localIndex = 0, routeIndex = 0;
            var p = intent.Position;
            int maximum = intent.Profile?.Drive?.ForwardSpeed ?? speed;
            for (int i = 1; i <= Horizon && tick + i < _entry; i++)
            {
                while (localIndex < local.Length && local[localIndex] == p) localIndex++;
                if (waypoint == p) waypoint = null;
                while (routeIndex < route.Length && route[routeIndex] == p) routeIndex++;
                var target = localIndex < local.Length ? local[localIndex] :
                    waypoint ?? (routeIndex < route.Length ? route[routeIndex] : p);
                if (target == p) return;
                int step = maximum * (intent.Profile?.At(grid, p).Speed ?? 1024) / 1024;
                if (step <= 0) return;
                p = StepTowards(p, target, step);
                // The live guard also yields to traffic half a cell ahead.
                if (_old.Blocks(StepTowards(p, target, grid.CellSize / 2), intent.Body))
                {
                    _entry = tick + i;
                    _approach = (intent.Id, first);
                    return;
                }
            }
        }

        // Every member of a connected queue must reach its slot. Even at full
        // speed that requires at least the longest displacement along either axis.
        // Leave independent queues to the ordinary component planner.
        private int RequiredTicks(SimulationWorld world, UnitDefinition[] types, EntityPose[] poses)
        {
            _blockers.Clear();
            _blockers.Add(_blocked.First().Key);
            int size;
            do
            {
                size = _blockers.Count;
                foreach (var (id, other) in _blocked)
                    if (_blockers.Contains(id) || _blockers.Contains(other))
                    {
                        _blockers.Add(id);
                        _blockers.Add(other);
                    }
            } while (_blockers.Count != size);

            int need = 0;
            foreach (var pose in poses)
            {
                if (!_blocked.ContainsKey(pose.Id)) continue;
                if (!_blockers.Contains(pose.Id) || types[pose.UnitType].Locomotor.Drive is not { } drive ||
                    !world.TryReadNavigationProgress(pose.Id, out var from, out var to, out _)) return 0;
                int distance = Math.Max(Math.Abs(from.X - to.X), Math.Abs(from.Y - to.Y));
                need = Math.Max(need, (distance + drive.ForwardSpeed - 1) / drive.ForwardSpeed);
            }
            return need;
        }

        private bool Defer(long tick)
        {
            if (_minimum == 0 || _entry > tick + _minimum)
            {
                if (_pending is not null) _pending.Withdrawn = tick;
                _pending = null;
                return false;
            }
            if (_pending is null)
            {
                int spent = Plan is { Planning: true } ? (int)(tick - Started + 1) : 0;
                _deferred = _approach;
                _pending = new(tick, _entry, _minimum, spent);
                Windows.Add(_pending);
            }
            return true;
        }
    }
}
