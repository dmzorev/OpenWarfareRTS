using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] AdmissionCases = ["bridge-one-way", "bridge-head-on", "exit-spillback"];

    public static void Run(string selected, int? ticks, int workers, bool reverseJobs, int forecastMinGroup, bool admission)
    {
        if (admission && selected.Length != 0 && !AdmissionCases.Contains(selected))
            throw new ArgumentException($"Passage admission is available for {string.Join(", ", AdmissionCases)}.");
        foreach (string name in selected.Length == 0 ? (admission ? AdmissionCases : Cases) : [selected])
            RunCase(name, ticks, workers, reverseJobs, forecastMinGroup, admission);
    }

    private static void RunCase(string name, int? tickLimit, int workers, bool reverseJobs, int forecastMinGroup, bool admission)
    {
        var scenario = Create(name, workers, reverseJobs);
        using var world = scenario.World;
        var passage = scenario.Passage;
        var gate = admission ? new PassageAdmission(
            new(passage.Left, passage.MainMinY, passage.Right, passage.MainMaxY), world.NavigationGrid!.CellSize) : null;
        world.NavigationMovementDiagnostics.PassageGate = gate;
        int ticks = tickLimit ?? scenario.Ticks;
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        var poseIndices = poses.Select((pose, i) => (pose.Id, i)).ToDictionary(p => p.Id, p => p.i);
        int exitBlocker = admission ? poseIndices.GetValueOrDefault(scenario.ExitBlocker, -1) : -1;
        var typesByEntity = poses.ToDictionary(p => p.Id, p => scenario.Types[p.UnitType].Id);
        var legs = scenario.Legs.Where(leg => leg.Tick <= ticks).Select(leg => new LegProgress(leg, poseIndices)).ToArray();
        var journal = scenario.Commands.OrderBy(command => command.Tick).ThenBy(command => command.Sequence).ToArray();
        var supply = scenario.Supply is { } logistics ? new SupplyProgress(logistics, poses, poseIndices) : null;
        var guards = scenario.Guards is { } line ? new GuardProgress(line, poses, poseIndices) : null;
        var players = new PlayerPose[world.PlayerCount];
        var movingTypesByCell = new Dictionary<int, int>();
        var forecast = forecastMinGroup > 0 ? new LocalNavigationForecast(forecastMinGroup, ticks, poseIndices) : null;
        if (forecast is not null) world.NavigationMovementDiagnostics.ObserveNavigationForecast = forecast.Observe;

        var conflicts = new Dictionary<(string Actor, string Other), Conflict>();
        int waypointWaits = 0, terrainBlocks = 0;
        world.NavigationMovementDiagnostics.ObserveLocalNavigation = entry =>
        {
            switch (entry.Kind)
            {
                case LocalNavigationEventKind.WaypointWait: waypointWaits++; return;
                case LocalNavigationEventKind.TerrainBlocked: terrainBlocks++; return;
            }
            var key = (typesByEntity[entry.Actor], typesByEntity.GetValueOrDefault(entry.Other, "unknown"));
            if (!conflicts.TryGetValue(key, out var conflict)) conflicts.Add(key, conflict = new());
            if (entry.Kind == LocalNavigationEventKind.YieldStarted)
            {
                conflict.Yields++;
                if (entry.OtherMoving) conflict.MovingYields++;
            }
            else
            {
                conflict.Blocks++;
                forecast?.Blocked(entry.Actor);
                conflict.FirstBlockTick ??= world.Tick;
                if (entry.OtherMoving) conflict.MovingBlocks++;
            }
        };

        long[] durations = new long[ticks];
        int cursor = 0, noRoute = 0, adjusted = 0, sharedCellTicks = 0;
        long searches = 0, yields = 0, queueWaits = 0, waiting = 0, exchanges = 0;
        long admissionWaits = 0, exitWaits = 0;
        int lastPassageDirection = 0, turns = 0;
        for (int tick = 1; tick <= ticks; tick++)
        {
            foreach (var leg in legs)
                if (leg.Leg.Tick == tick) leg.Start(poses, scenario.Passage);

            int first = cursor;
            while (cursor < journal.Length && journal[cursor].Tick == tick) cursor++;
            var commands = journal.AsSpan(first, cursor - first);
            long before = Stopwatch.GetTimestamp();
            world.Step(commands);
            durations[tick - 1] = Stopwatch.GetTimestamp() - before;

            foreach (var entry in world.Events)
            {
                if (entry.Kind == WorldEventKind.InvalidOrder)
                    throw new InvalidOperationException($"Invalid fixture order for {entry.Entity} at tick {tick}.");
                if (entry.Kind == WorldEventKind.NoRoute) noRoute++;
                if (entry.Kind == WorldEventKind.DestinationAdjusted) adjusted++;
            }
            searches += world.NavigationLocalSearches;
            yields += world.NavigationYields;
            queueWaits += world.NavigationQueueWaitingCount;
            waiting += world.NavigationWaitingCount;
            exchanges += world.NavigationGoalExchanges;
            if (gate is not null)
            {
                admissionWaits += gate.Waits;
                exitWaits += gate.ExitWaits;
                if (gate.ActiveDirection != 0 && gate.ActiveDirection != lastPassageDirection)
                {
                    if (lastPassageDirection != 0) turns++;
                    lastPassageDirection = gate.ActiveDirection;
                }
            }

            world.CopyPoses(poses);
            forecast?.ObserveResult(tick, world.NavigationMovementDiagnostics.NavigationForecastTicks, poses);
            CheckSweeps(world, scenario.Types, poses);
            if (exitBlocker >= 0) CheckBlockedExit(scenario, poses, exitBlocker);
            if (ShareCellWhileMoving(world.NavigationGrid!, poses, movingTypesByCell)) sharedCellTicks++;
            foreach (var leg in legs)
                if (tick >= leg.Leg.Tick && tick <= leg.Leg.Until) leg.Read(world, poses, scenario.Passage, tick);
            guards?.Read(poses);
            if (supply is not null)
            {
                world.CopyPlayers(players);
                supply.Read(poses, scenario.Passage, players.Single(p => p.Id == 1).Credits, tick);
            }
        }
        if (conflicts.Values.Sum(c => c.Yields) != yields)
            throw new InvalidOperationException("Observed yields differ from the simulation counter.");

        var ordered = durations.Order().ToArray();
        var result = new
        {
            Case = name, Ticks = ticks, Workers = workers, ReverseJobs = reverseJobs, world.TickRate,
            CellSize = world.NavigationGrid!.CellSize, Actors = poses.Length,
            Groups = legs.Select(leg => leg.Result(ticks)),
            Guards = guards?.Result(world.NavigationGrid.CellSize),
            Supply = supply?.Result(poses),
            Forecast = forecast?.Result(),
            PassageAdmission = gate is null ? null : new { WaitTicks = admissionWaits, ExitWaitTicks = exitWaits, DirectionChanges = turns },
            Navigation = new
            {
                NoRoute = noRoute, Adjusted = adjusted, WaypointWaits = waypointWaits, TerrainBlocks = terrainBlocks,
                Searches = searches, Yields = yields, QueueWaitTicks = queueWaits, WaitTicks = waiting,
                GoalExchanges = exchanges, CrossTypeSharedCellTicks = sharedCellTicks, world.MovingCount,
                Conflicts = conflicts.OrderBy(entry => entry.Key.Actor, StringComparer.Ordinal)
                    .ThenBy(entry => entry.Key.Other, StringComparer.Ordinal)
                    .Select(entry => new
                    {
                        entry.Key.Actor, entry.Key.Other, entry.Value.Blocks, entry.Value.MovingBlocks, entry.Value.FirstBlockTick,
                        entry.Value.Yields, entry.Value.MovingYields
                    })
            },
            StepMilliseconds = new
            {
                First = Milliseconds(durations[0]), P50 = Milliseconds(Percentile(ordered, 50)),
                P95 = Milliseconds(Percentile(ordered, 95)), Max = Milliseconds(ordered[^1])
            },
            world.Report().StateHash
        };
        Console.WriteLine($"OPENRTS_NAVIGATION_LOCAL {JsonSerializer.Serialize(result, Json)}");
    }

    private static double Milliseconds(long duration) => duration * 1000.0 / Stopwatch.Frequency;
    private static long Percentile(long[] ordered, int percent) => ordered[(int)(((long)ordered.Length * percent + 99) / 100 - 1)];

    private static bool ShareCellWhileMoving(NavigationGrid grid, EntityPose[] poses, Dictionary<int, int> typesByCell)
    {
        typesByCell.Clear();
        foreach (var pose in poses)
        {
            if (pose.Previous == pose.Current) continue;
            int cell = grid.CellAt(pose.Current);
            if (!typesByCell.TryAdd(cell, pose.UnitType) && typesByCell[cell] != pose.UnitType) return true;
        }
        return false;
    }

    // Each fixture is a flat ground test. Stamped stations participate through terrain geometry.
    private static void CheckSweeps(SimulationWorld world, UnitDefinition[] types, EntityPose[] poses)
    {
        var grid = world.NavigationGrid!;
        for (int i = 0; i < poses.Length; i++)
        {
            ref readonly var a = ref poses[i];
            var type = types[a.UnitType];
            if (!type.Movable) continue;
            bool moved = a.Previous != a.Current;
            if (moved && (a.TerrainStranded || !TerrainGeometry.Clear(grid, a.Previous, a.Current, type.Body, type.Locomotor)))
                throw new InvalidOperationException($"Illegal terrain sweep for {a.Id} at tick {world.Tick}.");
            for (int j = 0; j < i; j++)
            {
                ref readonly var b = ref poses[j];
                var other = types[b.UnitType];
                if (!other.Movable || !moved && b.Previous == b.Current) continue;
                if (BodyGeometry.Overlap(a.Previous, a.Current, type.Body, b.Previous, b.Current, other.Body))
                    throw new InvalidOperationException($"Bodies {a.Id} and {b.Id} intersect at tick {world.Tick}.");
            }
        }
    }

    // The blocker must clear the outlet with its entire body before incoming bodies cross the mouth.
    private static void CheckBlockedExit(Scenario scenario, EntityPose[] poses, int blockerIndex)
    {
        var passage = scenario.Passage;
        var blocker = poses[blockerIndex];
        var body = scenario.Types[blocker.UnitType].Body;
        var previous = blocker.Previous;
        int outlet = passage.Right + scenario.World.NavigationGrid!.CellSize / 2;
        if (previous.X + body.HalfWidth <= passage.X || previous.X - body.HalfWidth >= outlet ||
            previous.Y + body.HalfHeight <= passage.MainMinY || previous.Y - body.HalfHeight >= passage.MainMaxY)
            return;

        foreach (var pose in poses)
        {
            if (pose.Id == blocker.Id) continue;
            int halfWidth = scenario.Types[pose.UnitType].Body.HalfWidth;
            if (pose.Previous.X + halfWidth <= passage.Left && pose.Current.X + halfWidth > passage.Left)
                throw new InvalidOperationException($"Body {pose.Id} entered before the outlet cleared at tick {scenario.World.Tick}.");
        }
    }

    private sealed class Conflict
    {
        public long Blocks, MovingBlocks, Yields, MovingYields;
        public long? FirstBlockTick;
    }

    // The centerline identifies the chosen passage even when the unit later turns back.
    private static bool TryCross(EntityPose pose, Passage passage, out bool eastbound, out bool main)
    {
        var from = pose.Previous;
        var to = pose.Current;
        eastbound = to.X >= passage.X;
        main = false;
        if ((from.X >= passage.X) == eastbound) return false;
        long dx = Math.Abs(to.X - from.X);
        long y = from.Y * dx + (long)(to.Y - from.Y) * Math.Abs(passage.X - from.X);
        main = y >= passage.MainMinY * dx && y < passage.MainMaxY * dx;
        return true;
    }

    private sealed class LegProgress(Leg leg, Dictionary<EntityId, int> indices)
    {
        private const int Main = 1, Detour = 2, Entered = 4, Exited = 8;
        private readonly int[] _indices = leg.Members.Select(id => indices[id]).ToArray();
        private readonly int[] _firstStep = new int[leg.Members.Length], _arrivals = new int[leg.Members.Length];
        private readonly int[] _lastProgress = new int[leg.Members.Length], _passages = new int[leg.Members.Length];
        private readonly int[] _firstCrossing = new int[leg.Members.Length];
        private int _maxStall, _alreadyOnDestinationSide;
        public Leg Leg { get; } = leg;

        public void Start(EntityPose[] poses, Passage passage)
        {
            bool eastbound = Leg.Goal.X >= passage.X;
            _alreadyOnDestinationSide = _indices.Count(index => (poses[index].Current.X >= passage.X) == eastbound);
        }

        public void Read(SimulationWorld world, EntityPose[] poses, Passage passage, int tick)
        {
            bool eastbound = Leg.Goal.X >= passage.X;
            int entry = eastbound ? passage.Left : passage.Right;
            int exit = eastbound ? passage.Right : passage.Left;
            int elapsed = tick - Leg.Tick + 1;
            for (int i = 0; i < _indices.Length; i++)
            {
                var pose = poses[_indices[i]];
                bool arrived = (pose.Current.X >= passage.X) == eastbound &&
                    world.TryReadNavigationProgress(pose.Id, out var position, out var target, out bool moving) &&
                    position == target && !moving && (target.X >= passage.X) == eastbound;
                if (pose.Previous != pose.Current)
                {
                    if (_firstStep[i] == 0) _firstStep[i] = elapsed;
                    _lastProgress[i] = elapsed;
                }
                if (TryCross(pose, passage, out bool direction, out bool main) && direction == eastbound)
                {
                    if (_firstCrossing[i] == 0) _firstCrossing[i] = elapsed;
                    _passages[i] |= main ? Main : Detour;
                }
                if ((pose.Previous.X >= entry) != eastbound && (pose.Current.X >= entry) == eastbound) _passages[i] |= Entered;
                if ((pose.Previous.X >= exit) != eastbound && (pose.Current.X >= exit) == eastbound) _passages[i] |= Exited;
                if (arrived)
                {
                    if (_arrivals[i] == 0) _arrivals[i] = elapsed;
                    _lastProgress[i] = elapsed;
                }
                else
                {
                    _arrivals[i] = 0;
                    _maxStall = Math.Max(_maxStall, elapsed - _lastProgress[i]);
                }
            }
        }

        public object Result(int ticks)
        {
            var arrivals = _arrivals.Where(t => t > 0).Order().ToArray();
            var steps = _firstStep.Where(t => t > 0).Order().ToArray();
            var crossings = _firstCrossing.Where(t => t > 0).Order().ToArray();
            return new
            {
                Leg.Name, IssuedAt = Leg.Tick, ObservedUntil = Math.Min(ticks, Leg.Until), Members = _indices.Length,
                AlreadyOnDestinationSide = _alreadyOnDestinationSide, Moved = steps.Length, Arrived = arrivals.Length,
                FirstStepT10 = AtShare(steps, 10), FirstStepT50 = AtShare(steps, 50),
                ArrivalT10 = AtShare(arrivals, 10), ArrivalT50 = AtShare(arrivals, 50),
                ArrivalT90 = AtShare(arrivals, 90), ArrivalT100 = AtShare(arrivals, 100),
                Entered = _passages.Count(p => (p & Entered) != 0), Exited = _passages.Count(p => (p & Exited) != 0),
                Crossed = crossings.Length, MainCrossers = _passages.Count(p => (p & Main) != 0),
                CrossingT10 = AtShare(crossings, 10), CrossingT50 = AtShare(crossings, 50), CrossingT90 = AtShare(crossings, 90),
                DetourCrossers = _passages.Count(p => (p & Detour) != 0),
                ArrivedAfterCrossing = _arrivals.Where((tick, i) => tick != 0 &&
                    (_passages[i] & (Entered | Exited)) == (Entered | Exited)).Count(),
                MaxStallTicks = _maxStall
            };
        }

        private int? AtShare(int[] ordered, int percent)
        {
            int index = (_indices.Length * percent + 99) / 100 - 1;
            return ordered.Length > index ? ordered[index] : null;
        }
    }

    private sealed class GuardProgress(GuardLine line, EntityPose[] initial, Dictionary<EntityId, int> indices)
    {
        private readonly int[] _indices = line.Members.Select(id => indices[id]).ToArray();
        private readonly WorldPosition[] _starts = line.Members.Select(id => initial[indices[id]].Current).ToArray();
        private readonly double[] _displacements = new double[line.Members.Length];
        private readonly bool[] _cleared = new bool[line.Members.Length];

        public void Read(EntityPose[] poses)
        {
            for (int i = 0; i < _indices.Length; i++)
            {
                var point = poses[_indices[i]].Current;
                _displacements[i] = Math.Max(_displacements[i], Math.Sqrt(
                    Math.Pow(point.X - _starts[i].X, 2) + Math.Pow(point.Y - _starts[i].Y, 2)));
                _cleared[i] |= point.X < line.Left || point.X >= line.Right;
            }
        }

        public object Result(int cellSize) => new
        {
            Count = _indices.Length, Moved = _displacements.Count(distance => distance > 0),
            ClearedAlley = _cleared.Count(clear => clear),
            MinDistanceToYardCells = _starts.Length == 0 ? (double?)null :
                _starts.Min(p => Math.Min(p.X - line.Left, line.Right - p.X)) / (double)cellSize,
            MaxDisplacementCells = _displacements.DefaultIfEmpty().Max() / cellSize
        };
    }
}
