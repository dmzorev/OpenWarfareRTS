using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using OpenWarfareRTS.Core;
using RecoveryMode = OpenWarfareRTS.Core.Navigation.GroundMovement.RecoveryMode;

internal static partial class LocalNavigationBenchmark
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private const int SupplyBatchSize = 16;
    private static readonly string[] AdmissionCases =
        ["bridge-one-way", "bridge-head-on", "bridge-late-wave", "bridge-repeated-waves", "exit-spillback", "supply-only", "supply-traffic",
            "base-clear", "base-blocked", "base-bypass", "base-detour", "base-hold"];
    private static readonly string[] MapBridgeCases =
        ["bridge-one-way", "bridge-head-on", "bridge-late-wave", "bridge-repeated-waves", "exit-spillback"];

    private const int StoneCheckpoint = 3000;
    private const int ChainCheckpoint = 4000;
    private const int StableBlockTicks = 128;
    private const int RecoveryWindow = 512;
    private static readonly Dictionary<string, RecoveryMode> StoneModes = new()
    {
        ["stone-game"] = RecoveryMode.Automatic,
        ["stone-sweep"] = RecoveryMode.Normal,
        ["stone-immediate"] = RecoveryMode.ImmediateExchange,
        ["stone-retreat"] = RecoveryMode.Retreat,
        ["stone-refill"] = RecoveryMode.Refill,
        ["stone-recovery"] = RecoveryMode.Fine,
        ["stone-chain"] = RecoveryMode.Chain,
        ["stone-local"] = RecoveryMode.LocalChain,
        ["stone-repeat"] = RecoveryMode.RepeatChain,
        ["stone-row"] = RecoveryMode.RowChain
    };

    public static void Run(string selected, int? ticks, int workers, bool reverseJobs, int forecastMinGroup, int? passageBatch)
    {
        bool admission = passageBatch.HasValue;
        if (!admission && selected.StartsWith("stone-", StringComparison.Ordinal))
        {
            if (selected is "stone-irregular" or "stone-reactive" or "stone-stress" or "stone-stress-reactive")
            {
                foreach (var pattern in TrafficPattern.Cases(selected.StartsWith("stone-stress", StringComparison.Ordinal)))
                    RunCase(InterruptionCase, ticks ?? 7200, workers, reverseJobs, forecastMinGroup, null, RecoveryMode.RowChain,
                        probe: Interruption.Crossing, waves: WaveTrial.Triple, pattern: pattern with { Predict = selected is "stone-irregular" or "stone-stress" });
                return;
            }
            if (selected is "stone-waves" or "stone-window")
            {
                foreach (var waves in Enum.GetValues<WaveTrial>())
                {
                    if (selected == "stone-waves" && waves is WaveTrial.Divert or WaveTrial.LateDivert) continue;
                    RunCase(InterruptionCase, ticks ?? 6800, workers, reverseJobs, forecastMinGroup, null, RecoveryMode.RowChain,
                        probe: waves == WaveTrial.Parked ? Interruption.Occupied : Interruption.Crossing, waves: waves);
                }
                return;
            }
            if (selected == "stone-resume")
            {
                foreach (var trial in Enum.GetValues<TrafficTrial>())
                    RunCase(InterruptionCase, ticks, workers, reverseJobs, forecastMinGroup, null, RecoveryMode.RowChain,
                        probe: trial switch
                        {
                            TrafficTrial.Occupied => Interruption.Occupied,
                            TrafficTrial.Alongside => Interruption.Alongside,
                            _ => Interruption.Crossing
                        }, trial: trial);
                return;
            }
            if (selected == "stone-cancel")
            {
                foreach (var probe in Enum.GetValues<Interruption>())
                    RunCase(InterruptionCase, ticks, workers, reverseJobs, forecastMinGroup, null, RecoveryMode.RowChain, probe: probe);
                return;
            }
            if (selected == "stone-local-side")
            {
                const string fixture = "stone-west-24-far-center";
                var side = new SideTraffic();
                RunCase(fixture, ticks, workers, reverseJobs, forecastMinGroup, null, RecoveryMode.Fine, side);
                RunCase(fixture, ticks, workers, reverseJobs, forecastMinGroup, null, RecoveryMode.LocalChain, side);
                return;
            }
            foreach (var (prefix, mode) in StoneModes)
            {
                if (selected == prefix)
                {
                    foreach (var run in ReliefNavigationScenario.StoneRuns)
                        RunCase(run.Name, ticks, workers, reverseJobs, forecastMinGroup, null, mode);
                    return;
                }
                if (selected.StartsWith(prefix + "-", StringComparison.Ordinal) &&
                    StoneCases.TryGetValue("stone" + selected[prefix.Length..], out var single))
                {
                    RunCase(single.Name, ticks, workers, reverseJobs, forecastMinGroup, null, mode);
                    return;
                }
            }
        }
        if (forecastMinGroup > 0 && (selected == "relief" || selected.StartsWith("river-", StringComparison.Ordinal)))
            throw new ArgumentException("The forecast observer supports a single surface. Run the river cases without --navigation-local-forecast.");
        if (selected == "relief" && !admission)
        {
            foreach (var name in ReliefCases) RunCase(name, ticks, workers, reverseJobs, forecastMinGroup, null);
            return;
        }
        if (!admission && LayoutModes.ContainsKey(selected))
        {
            foreach (var layout in SupplyLayout.Cases(selected))
                RunCase(layout.Name, ticks ?? 7200, workers, reverseJobs, forecastMinGroup, null, layout: layout);
            return;
        }
        if (selected == "supply-shifts" && !admission)
        {
            foreach (var name in DetourShifts.Keys)
                RunCase(name, ticks, workers, reverseJobs, forecastMinGroup, null);
            return;
        }
        if (selected == "map-bridges" && !admission)
        {
            foreach (var name in MapBridgeCases) RunCase("map-" + name, ticks, workers, reverseJobs, forecastMinGroup, null);
            return;
        }
        if (admission && selected.Length != 0 && !AdmissionCases.Contains(selected))
            throw new ArgumentException($"Passage admission is available for {string.Join(", ", AdmissionCases)}.");
        foreach (string name in selected.Length == 0 ? (admission ? AdmissionCases : Cases) : [selected])
            RunCase(name, ticks, workers, reverseJobs, forecastMinGroup, passageBatch);
    }

    private static void RunCase(string name, int? tickLimit, int workers, bool reverseJobs, int forecastMinGroup, int? requestedBatch,
        RecoveryMode mode = RecoveryMode.Automatic, SideTraffic? side = null, Interruption? probe = null, TrafficTrial? trial = null, WaveTrial? waves = null, TrafficPattern? pattern = null,
        SupplyLayout? layout = null)
    {
        bool mapBridge = name.StartsWith("map-", StringComparison.Ordinal) && MapBridgeCases.Contains(name[4..]);
        var scenario = layout is not null ? Supply("supply-detour", workers, reverseJobs, layout.Shift, layout)
            : pattern?.Scenario(workers, reverseJobs) ?? Create(mapBridge ? name[4..] : name, workers, reverseJobs, mapBridge);
        using var world = scenario.World;
        var passage = scenario.Passage;
        if (scenario.Bridge != default)
        {
            if (name == "river-head-on-unmanaged")
                world.NavigationMovementDiagnostics.SetBridgePassageOpen(scenario.Bridge, false);
            else mapBridge = true;
        }
        world.NavigationMovementDiagnostics.AssignByRow = name.EndsWith("-rows", StringComparison.Ordinal);
        bool clearApproaches = scenario.Supply is not null;
        int passageBatch = requestedBatch is > 0 ? requestedBatch.Value :
            clearApproaches ? SupplyBatchSize : PassageAdmission.DefaultBatchSize;
        var passageBounds = new WorldBox(passage.Left, passage.MainMinY, passage.Right, passage.MainMaxY);
        var alley = requestedBatch.HasValue && scenario.Guards is not null
            ? new AlleyRecovery(passageBounds, scenario.Bypass, world.NavigationGrid!.CellSize) : null;
        var gate = requestedBatch.HasValue && alley is null
            ? new PassageAdmission(passageBounds, world.NavigationGrid!.CellSize, passageBatch, clearApproaches) : null;
        world.NavigationMovementDiagnostics.PassageGate = gate;
        world.NavigationMovementDiagnostics.BaseAlley = alley;
        if (mapBridge) gate = world.NavigationMovementDiagnostics.BridgePassages.Single();
        int ticks = tickLimit ?? scenario.Ticks;
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        var poseIndices = poses.Select((pose, i) => (pose.Id, i)).ToDictionary(p => p.Id, p => p.i);
        int exitBlocker = gate is not null ? poseIndices.GetValueOrDefault(scenario.ExitBlocker, -1) : -1;
        var typesByEntity = poses.ToDictionary(p => p.Id, p => scenario.Types[p.UnitType].Id);
        var legs = scenario.Legs.Where(leg => leg.Tick <= ticks).Select(leg => new LegProgress(leg, poseIndices)).ToArray();
        HashSet<EntityId> mainFlow = scenario.LateWaveCount == 0 ? [] :
            scenario.Legs.SkipLast(scenario.LateWaveCount).SelectMany(leg => leg.Members).ToHashSet();
        var lateWaves = scenario.Legs.TakeLast(scenario.LateWaveCount).Select(leg => new LateWaveProgress(leg, mainFlow)).ToArray();
        var lateWave = lateWaves.FirstOrDefault();
        if (gate is not null && lateWave is not null)
            gate.ObserveEntry = (actor, entered) =>
            {
                foreach (var wave in lateWaves) wave.Observe(actor, entered, (int)world.Tick);
            };
        var journal = scenario.Commands.OrderBy(command => command.Tick).ThenBy(command => command.Sequence).ToArray();
        if (side is not null) journal = [.. journal, side.Command(world.NavigationGrid!)];
        var supply = scenario.Supply is { } logistics ? new SupplyProgress(logistics, poses, poseIndices) : null;
        var guards = scenario.Guards is { } line ? new GuardProgress(line, poses, poseIndices) : null;
        var players = new PlayerPose[world.PlayerCount];
        var movingTypesByCell = new Dictionary<int, int>();
        var forecast = forecastMinGroup > 0 ? new LocalNavigationForecast(forecastMinGroup, ticks, poseIndices) : null;
        if (forecast is not null) world.NavigationMovementDiagnostics.ObserveNavigationForecast = forecast.Observe;

        bool stone = StoneCases.ContainsKey(name);
        var movement = world.NavigationMovementDiagnostics;
        var yards = layout is null ? null : legs.Select(l => new YardProgress(l.Leg, poseIndices, world.NavigationGrid!.CellSize)).ToArray();
        if (layout is not null) movement.TurnClearing = LayoutModes[layout.Mode];
        if (stone) movement.Recovery = mode is RecoveryMode.Automatic or RecoveryMode.ImmediateExchange ? mode : RecoveryMode.Normal;
        var zone = stone && side is null ? new ArrivalZone(scenario.Legs[0].Goal, world.NavigationGrid!.CellSize, poses.Length) : null;
        if (zone is not null) movement.LocalSearchDiagnostics.MeasureSearch = true;
        long allocated = 0, searchNodes = 0;
        int initialRequests = 0;
        double initialRoutes = 0, laterRoutes = 0;
        HashSet<WorldPosition>? slots = null;
        object? checkpoint = null;
        ChainPlan? chain = null, firstPlan = null;
        TrafficRetry? traffic = null;
        int retryTick = 0;
        bool useChain = mode is RecoveryMode.Chain or RecoveryMode.LocalChain or RecoveryMode.RepeatChain or RecoveryMode.RowChain;
        long planningTicks = 0, peakPlanning = 0, peakCombined = 0;
        long retryPlanning = 0, peakRetry = 0;
        using var trace = ReliefCases.Contains(name) || stone ? new ReliefTrace(poses.Length) : null;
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
                trace?.Blocked(poseIndices[entry.Actor], entry.Other, (int)world.Tick);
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
        bool checkBridgeDirection = gate is not null && (mapBridge || name.StartsWith("bridge-", StringComparison.Ordinal) || scenario.Supply is not null);
        for (int tick = 1; tick <= ticks; tick++)
        {
            foreach (var wave in lateWaves)
                if (tick == wave.IssuedAt) wave.ObserveLaunch(poses, passage, gate, wave == lateWave);
            foreach (var leg in legs)
                if (leg.Leg.Tick == tick) leg.Start(poses, scenario.Passage);

            int first = cursor;
            while (cursor < journal.Length && journal[cursor].Tick == tick) cursor++;
            var commands = journal.AsSpan(first, cursor - first);
            int previousDirection = gate?.ActiveDirection ?? 0;
            // Give stranded vehicles one intervention window. Let normal motion finish
            // the manoeuvre and expose any new deadlock or repeated exchange.
            if (stone && mode is not (RecoveryMode.Automatic or RecoveryMode.ImmediateExchange))
            {
                if (tick == StoneCheckpoint + 1) movement.Recovery = useChain ? RecoveryMode.Fine : mode;
                if (tick == StoneCheckpoint + RecoveryWindow + 1) movement.Recovery = RecoveryMode.Normal;
            }
            long slice = 0;
            bool scheduled = (tick == ChainCheckpoint + 1 || tick == retryTick) && world.MovingCount > 0;
            if (useChain && (scheduled || chain is { Planning: true }))
            {
                long start = Stopwatch.GetTimestamp();
                // Wait for the released convoy to settle before sampling fresh
                // dependencies. Only a completed first plan can arm a retry.
                int readyAt = tick == retryTick ? trace!.LastMovement + StableBlockTicks + 1 : 0;
                if (readyAt > tick) retryTick = readyAt;
                else if (scheduled)
                {
                    chain = new ChainPlan(world.NavigationGrid!, mode != RecoveryMode.Chain,
                        tick == retryTick ? scenario.Ticks : null, tick == retryTick && mode == RecoveryMode.RowChain);
                    firstPlan ??= chain;
                    chain.Start(world, scenario.Types, poses, trace!.BlockedEdges(tick - 1, poseIndices));
                }
                if (chain is { Planning: true }) chain.PlanTick(world, poses);
                slice = Stopwatch.GetTimestamp() - start;
                planningTicks += slice;
                if (retryTick != 0)
                {
                    retryPlanning += slice;
                    peakRetry = Math.Max(peakRetry, slice);
                }
                peakPlanning = Math.Max(peakPlanning, slice);
            }
            if (side is not null && tick == ChainCheckpoint)
                side.ReplaceSlot(world, slots!, commands[0].Position);
            bool reserved = chain is { Executing: true };
            if (probe is { } test && reserved && chain != firstPlan)
            {
                movement.ObserveLocalNavigation = null;
                CheckInterruption(test, scenario, chain!, ticks, workers, reverseJobs, trial, waves, pattern, zone!);
                return;
            }
            chain?.Issue(world);
            traffic?.Issue(world, scenario.Types, poses, ticks);
            long bytes = zone is null && supply is null ? 0 : GC.GetAllocatedBytesForCurrentThread();
            long before = Stopwatch.GetTimestamp();
            world.Step(commands);
            durations[tick - 1] = Stopwatch.GetTimestamp() - before;
            if (zone is not null || supply is not null) allocated += GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (zone is not null)
            {
                searchNodes += movement.LocalSearchDiagnostics.ExpandedNodes;
                if (tick == 1)
                {
                    initialRequests = movement.WeightedGroupRequests;
                    initialRoutes = world.GroupRouteBuildMilliseconds;
                }
                else laterRoutes += world.GroupRouteBuildMilliseconds;
            }
            if (chain is not null)
            {
                peakCombined = Math.Max(peakCombined, slice + durations[tick - 1]);
                chain.CheckStep(world);
                if (reserved && mode == RecoveryMode.RowChain && chain.Cancellation is not null)
                    traffic = TrafficRetry.AfterCancellation(movement, chain);

                if (mode is RecoveryMode.RepeatChain or RecoveryMode.RowChain && reserved && !chain.Executing && chain.Cancellation is null && chain == firstPlan && world.MovingCount > 0)
                    retryTick = tick + StableBlockTicks + 1;
            }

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
            trace?.Read(world, poses);
            traffic?.Read(world, poses);
            if (side is not null && tick >= ChainCheckpoint)
                side.Observe(poses[poseIndices[side.Actor]], tick, mode, reserved, chain);
            if (stone)
            {
                zone?.Read(poses, tick);
                if (tick == 1) slots = poses.Select(p => p.Order.Destination).ToHashSet();
                if (tick == StoneCheckpoint)
                    checkpoint = new { Tick = tick, world.Report().StateHash, world.MovingCount, Pairs = trace!.Pairs(tick, poseIndices) };
                if (tick == ticks)
                    foreach (var pose in poses)
                        if (!world.TryReadNavigationProgress(pose.Id, out var position, out var goal, out var moving) ||
                            !slots!.Remove(goal) || !moving && position != goal)
                            throw new InvalidOperationException($"Invalid final slot for {pose.Id} in {name}.");
            }
            if (exitBlocker >= 0) CheckBlockedExit(scenario, poses, exitBlocker);
            if (checkBridgeDirection) CheckBridgeDirection(scenario, poses, previousDirection, gate!.ActiveDirection);
            if (alley is not null) guards!.CheckAlleyEntry(world, scenario.Types, poses, passage);
            if (ShareCellWhileMoving(world.NavigationGrid!, poses, movingTypesByCell)) sharedCellTicks++;
            foreach (var leg in legs)
                if (tick >= leg.Leg.Tick && tick <= leg.Leg.Until) leg.Read(world, poses, scenario.Passage, tick);
            if (yards is not null && tick <= StandardSupplyTicks)
                foreach (var yard in yards) yard.Read(poses, tick);
            guards?.Read(poses);
            if (name == "base-hold" && tick <= 160 && guards!.Moved)
                throw new InvalidOperationException($"HoldPosition guard moved at tick {tick}.");
            if (supply is not null)
            {
                world.CopyPlayers(players);
                supply.Read(poses, scenario.Passage, players.Single(p => p.Id == 1).Credits, tick);
            }
        }
        if (probe is not null) throw new InvalidOperationException("The joint manoeuvre did not start.");
        if (conflicts.Values.Sum(c => c.Yields) != yields)
            throw new InvalidOperationException("Observed yields differ from the simulation counter.");

        var ordered = durations.Order().ToArray();
        var times = new Dictionary<string, double>
        {
            ["first"] = Milliseconds(durations[0]),
            ["p50"] = Milliseconds(Percentile(ordered, 50)),
            ["p95"] = Milliseconds(Percentile(ordered, 95)),
            ["max"] = Milliseconds(ordered[^1])
        };
        if (zone is not null || supply is not null) times["total"] = Milliseconds(durations.Sum());
        if (zone is not null)
        {
            times["initialRoutes"] = initialRoutes;
            times["laterRoutes"] = laterRoutes;
            times["localSearch"] = Milliseconds(movement.LocalSearchDiagnostics.SearchTicks);
        }
        if (side is not null && mode == RecoveryMode.LocalChain && ticks >= ChainCheckpoint + 1600)
            side.Verify();
        traffic?.Dispose();
        chain?.Dispose();
        if (chain is not null)
        {
            times["chainPlanning"] = Milliseconds(planningTicks);
            if (retryTick != 0)
            {
                times["retryPlanning"] = Milliseconds(retryPlanning);
                times["peakRetry"] = Milliseconds(peakRetry);
            }
            times["peakPlanning"] = Milliseconds(peakPlanning);
            times["peakWithStep"] = Milliseconds(peakCombined);
        }
        var retry = chain is not null && chain != firstPlan
            ? new { Start = retryTick, chain.BudgetExhausted, chain.TooLate, Plan = chain.Result() } : null;
        var result = new
        {
            Case = name, Ticks = ticks, Workers = workers, ReverseJobs = reverseJobs, world.TickRate,
            CellSize = world.NavigationGrid!.CellSize, Actors = poses.Length,
            Groups = legs.Select(leg => leg.Result(ticks)),
            Relief = trace?.Result(world, poses, stone ? new
            {
                Mode = mode.ToString(), Checkpoint = checkpoint, Pairs = trace!.Pairs(ticks, poseIndices),
                movement.Retreats, movement.Refills, movement.RouteRefreshes, movement.QueueSteps,
                InitialRequests = initialRequests, LaterRequests = movement.WeightedGroupRequests - initialRequests,
                SearchNodes = searchNodes, Zone = zone?.Result()
            } : null, firstPlan?.Result(), retry),
            Guards = guards?.Result(world.NavigationGrid.CellSize),
            Supply = supply?.Result(poses, ticks, world.TickRate, world),
            Forecast = forecast?.Result(),
            PassageAdmission = gate is null ? null : new { BatchSize = passageBatch, WaitTicks = admissionWaits, ExitWaitTicks = exitWaits, DirectionChanges = turns },
            LateWave = lateWave?.Result(ticks, gate is not null),
            LaterWaves = lateWaves.Length > 1 ? lateWaves.Skip(1).Select(wave => wave.Result(ticks, gate is not null)) : null,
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
            AllocatedStepBytesOnThread = allocated, StepMilliseconds = times,
            world.Report().StateHash
        };
        if (layout is not null)
        {
            var row = JsonSerializer.SerializeToNode(result, Json)!.AsObject();
            row["layout"] = JsonSerializer.SerializeToNode(layout, Json);
            row["yards"] = JsonSerializer.SerializeToNode(yards!.Select(y => y.Result()), Json);
            Console.WriteLine($"OPENRTS_NAVIGATION_LOCAL {row.ToJsonString()}");
        }
        else Console.WriteLine($"OPENRTS_NAVIGATION_LOCAL {JsonSerializer.Serialize(result, Json)}");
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

    // Only the upper surface carries traffic in these fixtures. Stamped stations participate through terrain geometry.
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

    private static void CheckBridgeDirection(Scenario scenario, EntityPose[] poses, int before, int active)
    {
        var passage = scenario.Passage;
        foreach (var pose in poses)
        {
            var body = scenario.Types[pose.UnitType].Body;
            var from = pose.Previous;
            var to = pose.Current;
            if (Math.Max(from.Y, to.Y) + body.HalfHeight <= passage.MainMinY ||
                Math.Min(from.Y, to.Y) - body.HalfHeight >= passage.MainMaxY) continue;

            if (before != active && from.Y + body.HalfHeight > passage.MainMinY && from.Y - body.HalfHeight < passage.MainMaxY &&
                from.X + body.HalfWidth > passage.Left && from.X - body.HalfWidth < passage.Right)
                throw new InvalidOperationException($"Bridge switched direction while occupied by {pose.Id} at tick {scenario.World.Tick}.");
            bool enteringEast = from.X + body.HalfWidth <= passage.Left && to.X + body.HalfWidth > passage.Left;
            bool enteringWest = from.X - body.HalfWidth >= passage.Right && to.X - body.HalfWidth < passage.Right;
            if (enteringEast && active != 1 || enteringWest && active != -1)
                throw new InvalidOperationException($"Body {pose.Id} entered against the selected direction at tick {scenario.World.Tick}.");
        }
    }

    private sealed class LateWaveProgress(Leg late, HashSet<EntityId> mainFlow)
    {
        private readonly HashSet<EntityId> _late = late.Members.ToHashSet(), _mainAdmitted = [];
        private readonly Dictionary<EntityId, int> _waitStarts = [], _admissions = [];
        private int? _mainAdmittedBeforeLate, _mainOnBridgeAtLaunch;
        public int IssuedAt => late.Tick;

        public void ObserveLaunch(EntityPose[] poses, Passage passage, PassageAdmission? gate, bool requireEastbound)
        {
            _mainOnBridgeAtLaunch = poses.Count(p => mainFlow.Contains(p.Id) && p.Current.X >= passage.Left &&
                p.Current.X < passage.Right && p.Current.Y >= passage.MainMinY && p.Current.Y < passage.MainMaxY);
            if (requireEastbound && (_mainOnBridgeAtLaunch == 0 || gate is not null && gate.ActiveDirection != 1))
                throw new InvalidOperationException("The late wave must start during an eastbound crossing.");
        }

        public void Observe(EntityId actor, bool entered, int tick)
        {
            if (!_late.Contains(actor))
            {
                if (entered && mainFlow.Contains(actor)) _mainAdmitted.Add(actor);
                return;
            }
            if (entered)
            {
                _admissions.TryAdd(actor, tick);
                _mainAdmittedBeforeLate ??= _mainAdmitted.Count;
            }
            else if (!_admissions.ContainsKey(actor)) _waitStarts.TryAdd(actor, tick);
        }

        public object Result(int ticks, bool admission) => new
        {
            IssuedAt, MainOnBridgeAtLaunch = _mainOnBridgeAtLaunch,
            Admission = admission ? new
            {
                FirstDenialTick = _waitStarts.Count == 0 ? (int?)null : _waitStarts.Values.Min(),
                FirstAdmissionTick = _admissions.Count == 0 ? (int?)null : _admissions.Values.Min(),
                LastAdmissionTick = _admissions.Count == 0 ? (int?)null : _admissions.Values.Max(),
                Admitted = _admissions.Count,
                StillWaiting = _waitStarts.Keys.Count(actor => !_admissions.ContainsKey(actor)),
                MaxObservedWaitTicks = _waitStarts.Count == 0 ? (int?)null :
                    _waitStarts.Max(wait => _admissions.GetValueOrDefault(wait.Key, ticks + 1) - wait.Value),
                MainAdmittedBeforeLate = _mainAdmittedBeforeLate
            } : null
        };
    }

    private sealed class Conflict
    {
        public long Blocks, MovingBlocks, Yields, MovingYields;
        public long? FirstBlockTick;
    }

    // The centerline identifies the chosen passage even when the unit later turns back.
    private static bool TryCross(EntityPose pose, Passage passage, out bool eastbound, out bool main)
    {
        var from = passage.Project(pose.Previous);
        var to = passage.Project(pose.Current);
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
        private int? _firstExitTick, _lastExitTick;
        public Leg Leg { get; } = leg;

        public void Start(EntityPose[] poses, Passage passage)
        {
            bool eastbound = passage.Project(Leg.Goal).X >= passage.X;
            _alreadyOnDestinationSide = _indices.Count(index => (passage.Project(poses[index].Current).X >= passage.X) == eastbound);
        }

        public void Read(SimulationWorld world, EntityPose[] poses, Passage passage, int tick)
        {
            bool eastbound = passage.Project(Leg.Goal).X >= passage.X;
            int entry = eastbound ? passage.Left : passage.Right;
            int exit = eastbound ? passage.Right : passage.Left;
            int elapsed = tick - Leg.Tick + 1;
            for (int i = 0; i < _indices.Length; i++)
            {
                var pose = poses[_indices[i]];
                int previous = passage.Project(pose.Previous).X, current = passage.Project(pose.Current).X;
                bool arrived = (current >= passage.X) == eastbound &&
                    world.TryReadNavigationProgress(pose.Id, out var position, out var target, out bool moving) &&
                    position == target && !moving && (passage.Project(target).X >= passage.X) == eastbound;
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
                if ((previous >= entry) != eastbound && (current >= entry) == eastbound) _passages[i] |= Entered;
                if ((_passages[i] & Exited) == 0 && (previous >= exit) != eastbound && (current >= exit) == eastbound)
                {
                    _passages[i] |= Exited;
                    _firstExitTick ??= tick;
                    _lastExitTick = tick;
                }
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
                FirstExitTick = _firstExitTick, LastExitTick = _lastExitTick,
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

    // Compare the complete planar trajectory across different surfaces. The world hash includes the map.
    private sealed class ReliefTrace(int count) : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _frame = new byte[count * 12];
        private readonly int[] _lastStep = new int[count], _lastBlock = new int[count];
        private readonly int[] _sameBlocker = new int[count];
        private readonly EntityId[] _blocker = new EntityId[count];

        public int LastMovement => _lastStep.Max();

        public void Blocked(int index, EntityId other, int tick)
        {
            _sameBlocker[index] = _lastBlock[index] == tick - 1 && _blocker[index] == other ? _sameBlocker[index] + 1 : 1;
            _blocker[index] = other;
            _lastBlock[index] = tick;
        }

        public Dictionary<EntityId, EntityId> BlockedEdges(int tick, Dictionary<EntityId, int> indices)
        {
            var edges = new Dictionary<EntityId, EntityId>();
            foreach (var (id, i) in indices)
                if (_lastBlock[i] == tick && _sameBlocker[i] >= StableBlockTicks && tick - _lastStep[i] >= StableBlockTicks)
                    edges.Add(id, _blocker[i]);
            return edges;
        }

        // Count only concurrent, uninterrupted reciprocal body conflicts, once per pair.
        public object[] Pairs(int tick, Dictionary<EntityId, int> indices)
        {
            var pairs = new List<object>();
            foreach (var (id, i) in indices.OrderBy(p => p.Key.Value))
            {
                var other = _blocker[i];
                if (id.Value >= other.Value || _lastBlock[i] != tick || !indices.TryGetValue(other, out int j) ||
                    _lastBlock[j] != tick || _blocker[j] != id) continue;
                int duration = Math.Min(Math.Min(_sameBlocker[i], _sameBlocker[j]), tick - Math.Max(_lastStep[i], _lastStep[j]));
                if (duration >= StableBlockTicks) pairs.Add(new { First = id.Value, Second = other.Value, Ticks = duration });
            }
            return pairs.ToArray();
        }

        public void Read(SimulationWorld world, EntityPose[] poses)
        {
            var grid = world.NavigationGrid!;
            for (int i = 0; i < poses.Length; i++)
            {
                ref readonly var pose = ref poses[i];
                var point = pose.Current;
                if (point.Elevation != grid.SurfaceElevationAt(point))
                    throw new InvalidOperationException($"Actor {pose.Id} left the surface at tick {world.Tick}.");
                if (point != pose.Previous) _lastStep[i] = (int)world.Tick;
                var bytes = _frame.AsSpan(i * 12);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, pose.Id.Value);
                BinaryPrimitives.WriteInt32LittleEndian(bytes[4..], point.X);
                BinaryPrimitives.WriteInt32LittleEndian(bytes[8..], point.Y);
            }
            _hash.AppendData(_frame);
        }

        public object Result(SimulationWorld world, EntityPose[] poses, object? stone, object? chain, object? retry)
        {
            var stalls = new List<object>();
            for (int i = 0; i < poses.Length; i++)
            {
                var id = poses[i].Id;
                if (world.Tick - _lastStep[i] < 32 ||
                    !world.TryReadNavigationProgress(id, out var position, out var target, out bool moving) || !moving) continue;
                stalls.Add(new { Actor = id.Value, Position = position, Target = target, StationaryTicks = world.Tick - _lastStep[i],
                    LastBodyBlocker = _lastBlock[i] > _lastStep[i] ? _blocker[i].Value : (uint?)null,
                    LastBlockTick = _lastBlock[i] > _lastStep[i] ? _lastBlock[i] : (int?)null });
            }
            var planarHash = Convert.ToHexString(_hash.GetHashAndReset());
            if (retry is not null) return new { PlanarHash = planarHash, Stalls = stalls, Stone = stone, Chain = chain, Retry = retry };
            if (chain is not null) return new { PlanarHash = planarHash, Stalls = stalls, Stone = stone, Chain = chain };
            if (stone is not null) return new { PlanarHash = planarHash, Stalls = stalls, Stone = stone };
            return new { PlanarHash = planarHash, Stalls = stalls };
        }

        public void Dispose() => _hash.Dispose();
    }

    private sealed class GuardProgress(GuardLine line, EntityPose[] initial, Dictionary<EntityId, int> indices)
    {
        private readonly int[] _indices = line.Members.Select(id => indices[id]).ToArray();
        private readonly WorldPosition[] _starts = line.Members.Select(id => initial[indices[id]].Current).ToArray();
        private readonly double[] _displacements = new double[line.Members.Length];
        private readonly bool[] _cleared = new bool[line.Members.Length];
        private readonly bool[] _atPost = new bool[line.Members.Length];

        public bool Moved => _displacements.Any(distance => distance > 0);

        public void Read(EntityPose[] poses)
        {
            for (int i = 0; i < _indices.Length; i++)
            {
                var point = poses[_indices[i]].Current;
                _displacements[i] = Math.Max(_displacements[i], Math.Sqrt(
                    Math.Pow(point.X - _starts[i].X, 2) + Math.Pow(point.Y - _starts[i].Y, 2)));
                _cleared[i] |= point.X < line.Left || point.X >= line.Right;
                _atPost[i] = point == _starts[i];
            }
        }

        public void CheckAlleyEntry(SimulationWorld world, UnitDefinition[] types, EntityPose[] poses, Passage passage)
        {
            bool blocked = false;
            for (int i = 0; i < _indices.Length; i++)
            {
                var guard = poses[_indices[i]];
                if (!world.TryReadNavigationProgress(guard.Id, out _, out var goal, out _) || goal != _starts[i])
                    throw new InvalidOperationException($"Guard {guard.Id} lost its original post at tick {world.Tick}.");
                var body = types[guard.UnitType].Body;
                var from = guard.Previous;
                if (from.X + body.HalfWidth > passage.Left && from.X - body.HalfWidth < passage.Right &&
                    from.Y + body.HalfHeight > passage.MainMinY && from.Y - body.HalfHeight < passage.MainMaxY)
                    blocked = true;
            }
            if (!blocked) return;
            foreach (var actor in poses)
            {
                var body = types[actor.UnitType].Body;
                if (actor.Previous.X + body.HalfWidth <= passage.Left && actor.Current.X + body.HalfWidth > passage.Left &&
                    Math.Max(actor.Previous.Y, actor.Current.Y) + body.HalfHeight > passage.MainMinY &&
                    Math.Min(actor.Previous.Y, actor.Current.Y) - body.HalfHeight < passage.MainMaxY)
                    throw new InvalidOperationException($"Body {actor.Id} entered the blocked alley at tick {world.Tick}.");
            }
        }

        public object Result(int cellSize) => new
        {
            Count = _indices.Length, Moved = _displacements.Count(distance => distance > 0),
            ClearedAlley = _cleared.Count(clear => clear),
            ReturnedToPost = _cleared.Where((cleared, i) => cleared && _atPost[i]).Count(),
            MinDistanceToYardCells = _starts.Length == 0 ? (double?)null :
                _starts.Min(p => Math.Min(p.X - line.Left, line.Right - p.X)) / (double)cellSize,
            MaxDisplacementCells = _displacements.DefaultIfEmpty().Max() / cellSize
        };
    }
}
