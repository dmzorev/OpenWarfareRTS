using System.Diagnostics;
using OpenWarfareRTS.Core;

internal sealed partial class LocalNavigationForecast
{
    private const int StallTicks = 8;
    private readonly Dictionary<EntityId, int> _indices;
    private readonly ActorTrace[] _trace;

    private readonly record struct Interval(int Start, int End)
    {
        public bool Intersects(int first, int last) => Start <= last && End >= first;
    }

    private sealed class ActorTrace
    {
        public readonly List<Interval> Alarms = [], Stalls = [];
        public int StallStart;
        public bool Blocked;
    }

    public LocalNavigationForecast(int minGroup, int ticks, Dictionary<EntityId, int> indices)
    {
        _minGroup = minGroup;
        _indices = indices;
        _trace = new ActorTrace[indices.Count];
        for (int i = 0; i < _trace.Length; i++) _trace[i] = new();
        _byX = new (int, int)[indices.Count];
        _eligible = new bool[indices.Count];
        _projected = new bool[indices.Count];
        _alarmed = new bool[indices.Count];
        _points = new WorldPosition[indices.Count * (Horizon + 1)];
        _bounds = new Bounds[indices.Count * Windows];
        _durations = new long[ticks];
        _activeDurations = new long[ticks];
    }

    public void Blocked(EntityId actor) => _trace[_indices[actor]].Blocked = true;

    private void Alarm(EntityId actor, int tick)
    {
        var alarms = _trace[_indices[actor]].Alarms;
        if (alarms.Count == 0 || alarms[^1].End < tick - 1) alarms.Add(new(tick, tick));
        else if (alarms[^1].End != tick) alarms[^1] = alarms[^1] with { End = tick };
    }

    public void ObserveResult(int tick, long duration, ReadOnlySpan<EntityPose> poses)
    {
        _durations[tick - 1] = duration;
        if (_lastActiveTick == tick) _activeDurations[_activeTicks - 1] = duration;
        for (int i = 0; i < poses.Length; i++)
        {
            var trace = _trace[i];
            if (trace.Blocked && poses[i].Previous == poses[i].Current)
            {
                if (trace.StallStart == 0) trace.StallStart = tick;
                int age = tick - trace.StallStart + 1;
                if (age == StallTicks) trace.Stalls.Add(new(trace.StallStart, tick));
                else if (age > StallTicks) trace.Stalls[^1] = trace.Stalls[^1] with { End = tick };
            }
            else trace.StallStart = 0;
            trace.Blocked = false;
        }
    }

    public object Result()
    {
        var lead = new List<long>();
        int actual = 0, missed = 0, late = 0, alerts = 0, falseAlerts = 0, censored = 0;
        int firstStallTick = int.MaxValue;
        int? firstStallLead = null;
        foreach (var trace in _trace)
        {
            actual += trace.Stalls.Count;
            alerts += trace.Alarms.Count;
            int firstCandidate = 0;
            foreach (var stall in trace.Stalls)
            {
                if (stall.Start < firstStallTick)
                {
                    firstStallTick = stall.Start;
                    firstStallLead = null;
                }
                int first = stall.Start - Horizon + 1;
                while (firstCandidate < trace.Alarms.Count && trace.Alarms[firstCandidate].End < first) firstCandidate++;
                if (firstCandidate < trace.Alarms.Count && trace.Alarms[firstCandidate].Start <= stall.Start)
                {
                    int advance = stall.Start - Math.Max(first, trace.Alarms[firstCandidate].Start);
                    lead.Add(advance);
                    if (stall.Start == firstStallTick) firstStallLead = Math.Max(firstStallLead ?? 0, advance);
                }
                else
                {
                    missed++;
                    if (firstCandidate < trace.Alarms.Count && trace.Alarms[firstCandidate].Start <= stall.End) late++;
                }
            }

            int firstStall = 0;
            foreach (var alarm in trace.Alarms)
            {
                while (firstStall < trace.Stalls.Count && trace.Stalls[firstStall].End < alarm.Start) firstStall++;
                if (firstStall < trace.Stalls.Count &&
                    alarm.Intersects(trace.Stalls[firstStall].Start - Horizon + 1, trace.Stalls[firstStall].End)) continue;
                if (alarm.End + Horizon + StallTicks - 2 > _durations.Length) censored++;
                else falseAlerts++;
            }
        }

        lead.Sort();
        Array.Sort(_durations);
        Array.Sort(_activeDurations, 0, _activeTicks);
        return new
        {
            MinActiveGroup = _minGroup, HorizonTicks = Horizon, WindowTicks = Window, StallTicks,
            ActiveTicks = _activeTicks, EligibleAgentTicks = _eligibleAgents, MissingRouteAgentTicks = _missingRoutes,
            Stages = new
            {
                CandidatePairs = _pairs, RedundantPairs = _redundantPairs, SpatialPairs = _nearPairs, TimePairs = _timePairs,
                SweptTests = _sweeps, ContactPairs = _contacts, RiskPairs = _riskPairs,
                BudgetTicks = _budgetTicks, MaxSweptTestsPerTick = _maxSweeps
            },
            Episodes = new
            {
                Actual = actual, Early = lead.Count(value => value > 0), SameTick = lead.Count(value => value == 0),
                Missed = missed, LateOnly = late, Alerts = alerts, FalseAlerts = falseAlerts, CensoredAlerts = censored,
                FirstStallTick = actual == 0 ? (int?)null : firstStallTick, FirstStallLead = firstStallLead,
                LeadMin = lead.Count == 0 ? (long?)null : lead[0],
                LeadP50 = lead.Count == 0 ? (long?)null : Percentile(lead, 50),
                LeadP90 = lead.Count == 0 ? (long?)null : Percentile(lead, 90),
                LeadMax = lead.Count == 0 ? (long?)null : lead[^1],
                LeadHistogram = lead.GroupBy(value => value).ToDictionary(values => values.Key, values => values.Count())
            },
            MicrosecondsPerTick = new
            {
                Mean = Microseconds(_durations.Average()), P50 = Microseconds(Percentile(_durations, 50)),
                P95 = Microseconds(Percentile(_durations, 95)), Max = Microseconds(_durations[^1]),
                ActiveP95 = _activeTicks == 0 ? (double?)null : Microseconds(_activeDurations[(_activeTicks * 95 + 99) / 100 - 1])
            }
        };
    }

    private static long Percentile(IReadOnlyList<long> ordered, int percentile) =>
        ordered[(int)(((long)ordered.Count * percentile + 99) / 100 - 1)];
    private static double Microseconds(double timestamps) => timestamps * 1_000_000 / Stopwatch.Frequency;
}
