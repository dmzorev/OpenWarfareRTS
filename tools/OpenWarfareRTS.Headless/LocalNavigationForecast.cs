using OpenWarfareRTS.Core;

internal sealed partial class LocalNavigationForecast
{
    private const int Horizon = 32, Window = 4, Windows = Horizon / Window;
    private const int PairBudget = 4096, SweepBudget = 8192;
    private readonly int _minGroup;
    private readonly Dictionary<long, int> _groups = new();
    private readonly (int X, int Index)[] _byX;
    private readonly bool[] _eligible, _projected, _alarmed;
    private readonly WorldPosition[] _points;
    private readonly Bounds[] _bounds;
    private readonly long[] _durations, _activeDurations;
    private int _activeTicks, _lastActiveTick, _budgetTicks, _maxSweeps;
    private long _eligibleAgents, _missingRoutes, _pairs, _redundantPairs, _nearPairs, _timePairs, _sweeps, _contacts, _riskPairs;

    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        public bool Intersects(Bounds other) =>
            Left <= other.Right && Right >= other.Left && Top <= other.Bottom && Bottom >= other.Top;
    }

    public void Observe(long worldTick, NavigationGrid grid, int speed, ReadOnlySpan<NavigationForecastIntent> intents)
    {
        int tick = (int)worldTick;
        _groups.Clear();
        foreach (ref readonly var intent in intents)
            if (intent.Moving && intent.Cohort != 0)
                _groups[intent.Cohort] = _groups.GetValueOrDefault(intent.Cohort) + 1;
        int eligible = 0, largestHalfWidth = 0;
        for (int i = 0; i < intents.Length; i++)
        {
            ref readonly var intent = ref intents[i];
            _eligible[i] = intent.Moving && (_minGroup == 1 || _groups.GetValueOrDefault(intent.Cohort) >= _minGroup);
            if (_eligible[i])
            {
                eligible++;
                if (!HasRoute(intent)) _missingRoutes++;
            }
            _byX[i] = (intent.Position.X, i);
            largestHalfWidth = Math.Max(largestHalfWidth, intent.Body.HalfWidth);
        }
        if (eligible == 0) return;
        _activeTicks++;
        _lastActiveTick = tick;
        _eligibleAgents += eligible;
        Array.Sort(_byX, 0, intents.Length);
        Array.Clear(_projected, 0, intents.Length);
        Array.Clear(_alarmed, 0, intents.Length);
        int reach = speed * Horizon;
        int pairs = 0, sweeps = 0;
        int scanStart = 0, scanRange = 2 * (reach + largestHalfWidth);
        for (int i = 0; i < intents.Length && pairs < PairBudget && sweeps < SweepBudget; i++)
        {
            int a = _byX[i].Index;
            ref readonly var actor = ref intents[a];
            if (!_eligible[a] || !HasRoute(actor)) continue;
            while (_byX[scanStart].X < actor.Position.X - scanRange) scanStart++;
            for (int j = scanStart; j < intents.Length && pairs < PairBudget && sweeps < SweepBudget; j++)
            {
                int b = _byX[j].Index;
                if (i == j || j < i && _eligible[b]) continue;
                ref readonly var other = ref intents[b];
                int dx = other.Position.X - actor.Position.X;
                if (dx > scanRange) break;
                pairs++;
                if (!HasRoute(other)) continue;
                if (_alarmed[a] && (!other.Moving || _alarmed[b])) { _redundantPairs++; continue; }
                // Cheap reachable rectangles come before path projection.
                int combinedReach = (actor.Moving ? reach : 0) + (other.Moving ? reach : 0);
                if (Math.Abs(dx) > combinedReach + actor.Body.HalfWidth + other.Body.HalfWidth ||
                    Math.Abs(actor.Position.Y - other.Position.Y) > combinedReach + actor.Body.HalfHeight + other.Body.HalfHeight)
                    continue;
                _nearPairs++;
                Project(a, actor, grid, speed);
                Project(b, other, grid, speed);
                if (!PredictPair(a, actor.Body, b, other.Body, ref sweeps)) continue;
                _riskPairs++;
                if (!_alarmed[a]) { _alarmed[a] = true; Alarm(actor.Id, tick); }
                if (other.Moving && !_alarmed[b]) { _alarmed[b] = true; Alarm(other.Id, tick); }
            }
        }
        _pairs += pairs;
        _sweeps += sweeps;
        _maxSweeps = Math.Max(_maxSweeps, sweeps);
        if (pairs == PairBudget || sweeps == SweepBudget) _budgetTicks++;
    }

    private static bool HasRoute(in NavigationForecastIntent intent) =>
        !intent.Moving || intent.Waypoint.HasValue || !intent.Route.IsEmpty || !intent.LocalPath.IsEmpty;

    private void Project(int index, in NavigationForecastIntent intent, NavigationGrid grid, int speed)
    {
        if (_projected[index]) return;
        _projected[index] = true;
        int offset = index * (Horizon + 1);
        var position = intent.Position;
        _points[offset] = position;
        int local = 0, route = 0, remainder = intent.Remainder;
        var localPath = intent.LocalPath.Span;
        var routePoints = intent.Route.Span;
        var waypoint = intent.Waypoint;
        for (int t = 1; t <= Horizon; t++)
        {
            while (local < localPath.Length && localPath[local] == position) local++;
            if (waypoint == position) waypoint = null;
            while (route < routePoints.Length && routePoints[route] == position) route++;
            WorldPosition? target = local < localPath.Length ? localPath[local] :
                waypoint ?? (route < routePoints.Length ? routePoints[route] : null);
            if (target is { } next)
            {
                int step = speed;
                if (intent.Profile is { } profile)
                {
                    int budget = speed * profile.At(grid, position).Speed + remainder;
                    step = budget / 1024;
                    remainder = budget % 1024;
                }
                if (step > 0) position = SimulationWorld.StepTowards(position, next, step);
            }
            _points[offset + t] = position;
        }

        for (int w = 0; w < Windows; w++)
        {
            int first = offset + w * Window;
            var start = _points[first];
            int left = start.X, right = start.X, top = start.Y, bottom = start.Y;
            for (int t = first + 1; t <= first + Window; t++)
            {
                var p = _points[t];
                left = Math.Min(left, p.X); right = Math.Max(right, p.X);
                top = Math.Min(top, p.Y); bottom = Math.Max(bottom, p.Y);
            }
            _bounds[index * Windows + w] = new(left - intent.Body.HalfWidth, top - intent.Body.HalfHeight,
                right + intent.Body.HalfWidth, bottom + intent.Body.HalfHeight);
        }
    }

    private bool PredictPair(int a, BodyShape actor, int b, BodyShape other, ref int sweeps)
    {
        bool sameWindow = false, contact = false;
        int overlappingTicks = 0;
        int ai = a * (Horizon + 1), bi = b * (Horizon + 1);
        for (int w = 0; w < Windows; w++)
        {
            if (!_bounds[a * Windows + w].Intersects(_bounds[b * Windows + w]))
            {
                overlappingTicks = 0;
                continue;
            }
            if (!sameWindow) { _timePairs++; sameWindow = true; }
            for (int t = w * Window; t < (w + 1) * Window; t++)
            {
                if (sweeps == SweepBudget) return false;
                var a0 = _points[ai + t]; var a1 = _points[ai + t + 1];
                var b0 = _points[bi + t]; var b1 = _points[bi + t + 1];
                sweeps++;
                if (!BodyGeometry.Overlap(a0, a1, actor, b0, b1, other))
                {
                    overlappingTicks = 0;
                    continue;
                }
                if (!contact) { _contacts++; contact = true; }
                if (++overlappingTicks >= Window || a0 == a1 || b0 == b1 ||
                    (long)(a1.X - a0.X) * (b1.X - b0.X) + (long)(a1.Y - a0.Y) * (b1.Y - b0.Y) < 0)
                    return true;
            }
        }
        return false;
    }
}
