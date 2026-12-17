using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    internal static VictorySetup Objective(int typeCount, params int[] types) => new(
        new("objective", types, static check => check.Count == 0 ? VictoryDecision.Defeat : VictoryDecision.Continue),
        [new(1, 0), new(2, 0)], typeCount);

    private const string HeadquartersYaml = "duel: {LastHeadquarters: {Types: [supply-center]}}";

    private static MatchRequest Duel(MatchInputs inputs) => new()
    {
        Seed = 1, Fog = FogMode.Hidden,
        Seats = [Seat.Human(1, inputs.Map.Slots[0]), Seat.Human(2, inputs.Map.Slots[1])]
    };

    private static WorldCommand Lose(PreparedMatch match, uint player, long sequence = 1, long tick = 1,
        string type = "supply-center") => new(tick, 0, sequence, CommandKind.Destroy,
            match.Placement.InitialActors.Single(a => a.Owner == player &&
                match.Placement.Map.Catalog.Units[a.Type].Id == type).Actor);

    private static void VictoryDraw()
    {
        var game = Builder().Build(WithYaml(HeadquartersYaml));
        var inputs = game.LoadDefaultMatch();
        var match = game.Prepare(inputs, Duel(inputs)).Require();
        WorldCommand[] orders = [Lose(match, 1), Lose(match, 2, 2)];
        var seen = new List<long>();
        using var session = new SimulationSession(() => match.CreateWorld(), orders, endTick: 10, realtime: false,
            observeTick: w => seen.Add(w.Tick));
        var report = session.Completion.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        NavigationChecks.Check(seen.SequenceEqual([0L, 1L]), "Final observer called twice.");
        var bound = game.Bind(inputs, MatchRecipe.Read(match.Recipe.Write())).Require();
        NavigationChecks.Check(report.Outcome is { Tick: 1, IsDraw: true, Reason: "last-headquarters" } &&
            bound.RunHeadless(20, session.GetCommandLog(), 4) == report, "Draw changed on replay.");
        using var world = match.CreateWorld();
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var initial = frames.AcquireLatest(1)!;
        world.Step(orders);
        var events = world.Events.ToArray();
        NavigationChecks.Check(world.IsFinished && world.Report() == report && events.Count(e => e.Kind == WorldEventKind.PlayerEliminated) == 2 &&
            events.Single(e => e.Kind == WorldEventKind.MatchEnded).ForViewer(2) is { } ended && ended.Entity == default && ended.Position == default &&
            ended.Outcome == report.Outcome, "Final public event missing.");
        NavigationChecks.Reject<InvalidOperationException>(() => world.Step());
        NavigationChecks.Check(frames.TryPublish(world) && initial.Match!.Outcome == null && initial.Match.IsActive(1), "Mutated an old frame.");
        foreach (uint viewer in new uint[] { 0, 1, 2 })
        {
            using var final = frames.AcquireLatest(viewer)!;
            NavigationChecks.Check(final.Match!.Outcome == report.Outcome && final.Match.Players.All(p => p.EliminatedAt == 1), "POV lost the outcome.");
        }
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => bound.CreateWorld());
        NavigationChecks.Check(restored.Report() == report && restored.Events.IsEmpty && restored.IsFinished, "Restore repeated or lost the outcome.");
        NavigationChecks.Reject<InvalidOperationException>(() => restored.Step());
    }

    private static void VictorySurrender()
    {
        var game = Builder().Build(Manifest());
        var inputs = game.LoadDefaultMatch();
        var match = game.Prepare(inputs, Duel(inputs) with { Headquarters = "supply-center" }).Require();
        var surrender = WorldCommand.Surrender().WithStamp(1, 2, 1);
        using var world = match.CreateWorld();
        NavigationChecks.Check(world.Match is { CanSurrender: true, Statistics: null }, "Invalid starting state.");
        world.Step([surrender]);
        var report = world.Report();
        NavigationChecks.Check(report.Outcome is { WinningPlayer: 1, Tick: 1, Reason: "surrender" } &&
            report.Statistics!.Players[1] is { Surrendered: true, EliminatedAt: 1, Lost: 0, Commands: 0 } &&
            NavigationChecks.Poses(world).All(p => p.Presentation.Owner != 2), "Surrender did not neutralize player two.");
        using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => match.CreateWorld());
        NavigationChecks.Check(copy.Report() == report && game.Bind(inputs, MatchRecipe.Read(match.Recipe.Write())).Require()
            .RunHeadless(20, [surrender], 4) == report, "Surrender lost in snapshot or replay.");
        using var session = match.StartLocal(new(StartPaused: true));
        session.SubmitForPlayer(2, WorldCommand.Surrender());
        session.StepOnce();
        NavigationChecks.Check(session.Completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() == report,
            "Live surrender changed the match result.");
        var recording = session.RecordCompletedMatch();
        using var playback = new SimulationSession(() => match.CreateWorld(), playback: recording, realtime: false);
        NavigationChecks.Reject<InvalidOperationException>(() => playback.Submit(WorldCommand.Surrender()));
        NavigationChecks.Check(playback.Completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() == report,
            "Local playback did not preserve player-issued surrender.");
        using var fresh = match.CreateWorld();
        NavigationChecks.Check(fresh.Match!.IsActive(2) && fresh.Tick == 0, "Rematch inherited a result.");
        fresh.Step([WorldCommand.Surrender().WithStamp(1, 1, 1), surrender]);
        NavigationChecks.Check(fresh.Report().Outcome is { IsDraw: true }, "Simultaneous surrender must draw.");
        using var rejected = match.CreateWorld();
        NavigationChecks.Reject<ArgumentException>(() => rejected.Step([WorldCommand.Surrender().WithStamp(1, 0, 1)]));
        NavigationChecks.Reject<ArgumentException>(() => rejected.Step([surrender with { Owner = 1 }]));
        NavigationChecks.Check(rejected.Tick == 0, "Invalid surrender advanced time.");
        var lost = match.RunHeadless(5, [Lose(match, 1)]);
        NavigationChecks.Check(lost.Statistics!.Players[0] is { Lost: 1, Surrendered: false }, "Incorrect loss count.");
    }

    private static void VictoryTeams()
    {
        var game = Builder().Build(WithYaml(HeadquartersYaml));
        var inputs = game.LoadMatch("test/maps/crossroads.yaml");
        var slots = inputs.Map.Slots;
        var request = Duel(inputs) with { Seats = [Seat.Human(8, slots[3], 1), Seat.Human(1, slots[0], 2),
            Seat.Human(4, slots[1], 2), Seat.Human(7, slots[2], 1)] };
        var match = game.Prepare(inputs, request).Require();
        using var world = match.CreateWorld();
        world.Step([Lose(match, 4)]);
        NavigationChecks.Check(!world.IsFinished && !world.Match!.IsActive(4) && world.Match.IsActive(1), "Ally defeated the whole team.");
        using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => match.CreateWorld(4));
        foreach (var w in new[] { world, copy })
        {
            w.Step([Lose(match, 1, tick: 2)]);
            NavigationChecks.Check(w.Match!.Outcome is { Tick: 2, WinningTeam: 1, WinningPlayer: 0 } &&
                w.Events.ToArray().Single(e => e.Kind == WorldEventKind.PlayerEliminated).Owner == 1, "Team lost or repeated a transition.");
        }
        NavigationChecks.Check(world.Report() == copy.Report(), "Different result after intermediate restore.");
        var sparse = game.Prepare(inputs, request with { Seats = [Seat.Human(8, slots[2]), Seat.Closed(2),
            Seat.Human(4, slots[1]), Seat.Human(1, slots[0])] }).Require();
        using var free = sparse.CreateWorld();
        free.Step([Lose(sparse, 4)]);
        NavigationChecks.Check(!free.IsFinished && free.Match!.Players.Select(p => p.PlayerId).SequenceEqual([1u, 4u, 8u]), "Invalid active seats.");
        free.Step([Lose(sparse, 1, tick: 2)]);
        NavigationChecks.Check(free.Match!.Outcome is { WinningPlayer: 8, WinningTeam: 0 }, "Team zero is not free-for-all.");
    }

    private static void VictoryValidation()
    {
        var game = Builder().Build(WithYaml(HeadquartersYaml));
        var inputs = game.LoadDefaultMatch();
        var request = Duel(inputs);
        var match = game.Prepare(inputs, request).Require();
        NavigationChecks.Check(game.Prepare(inputs, request with { Seats = [Seat.Human(1, inputs.Map.Slots[0], 3),
            Seat.Human(2, inputs.Map.Slots[1], 3)] }).Diagnostics.Single().Code == "victory.invalid", "One side accepted.");
        foreach (string yaml in new[] { HeadquartersYaml.Replace("supply-center", "unknown"),
            HeadquartersYaml + "\nextra: {LastHeadquarters: {Types: [supply-truck]}}" })
        {
            var invalid = Builder().Build(WithYaml(yaml));
            NavigationChecks.Check(invalid.Prepare(invalid.LoadDefaultMatch(), request).Diagnostics.Single().Code == "victory.invalid",
                "Bad victory condition accepted.");
        }
        var missing = Builder().Build(WithYaml(HeadquartersYaml.Replace("supply-center", "courier"),
            "courier: {Inherits: supply-truck}"));
        NavigationChecks.Check(missing.Prepare(missing.LoadDefaultMatch(), request).Diagnostics.Single().Message.Contains("player 1"),
            "Missing initial objective not explained.");
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(match.Recipe.Write())!.AsObject();
        legacy["rules"]!.AsArray().RemoveAt(0);
        var original = game.Bind(inputs, MatchRecipe.Read(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(legacy))).Require();
        using var oldWorld = original.CreateWorld();
        oldWorld.Step([Lose(original, 1)]);
        NavigationChecks.Check(oldWorld.Match is { CanSurrender: false, Statistics: null, Outcome.WinningPlayer: 2 } &&
            NavigationChecks.Poses(oldWorld).Any(p => p.Presentation.Owner == 1), "Legacy rules neutralized the original army.");
        var changed = Builder().Build(WithYaml(HeadquartersYaml.Replace("supply-center", "supply-center, supply-truck")));
        var modified = changed.LoadDefaultMatch();
        var two = changed.Prepare(modified, request).Require();
        NavigationChecks.Check(changed.Bind(modified, match.Recipe).Diagnostics.Single().Code == "rules.mismatch" &&
            two.Recipe.Digest != match.Recipe.Digest, "Headquarters identity not checked.");
        using var world = two.CreateWorld();
        world.Step([Lose(two, 1)]);
        NavigationChecks.Check(!world.IsFinished, "Second objective ignored.");
        world.Step([Lose(two, 1, tick: 2, type: "supply-truck")]);
        NavigationChecks.Check(world.Match!.Outcome?.WinningPlayer == 2, "Last objective ignored.");
        var plain = Builder().Build(Manifest());
        var endless = plain.Prepare(plain.LoadDefaultMatch(), request).Require();
        NavigationChecks.Check(endless.RunHeadless(3, [Lose(endless, 1)]) is { Tick: 3, Outcome: null }, "Legacy match ended.");
    }

    private static void VictoryExtension()
    {
        using var stop = new CancellationTokenSource();
        GameDefinition Build(bool cancel) => Builder().AddModule(new Module("race", r =>
        {
            r.AddMechanic<PulseOptions>("Spawn", (context, _) => new PhaseProbe(
                context.Placement.InitialActors.First(a => a.Owner == 1).Actor, context.UnitType("supply-truck"), true, []));
            r.AddVictoryCondition<PulseOptions>("Race", (context, options) =>
                new VictoryCondition("truck-race", [context.UnitType("supply-truck")], check =>
                {
                    if (cancel) stop.Cancel();
                    return check.Count >= options.Step ? VictoryDecision.Victory : VictoryDecision.Continue;
                }));
        })).Build(WithYaml("test: {Spawn: {Step: 1}, Race: {Step: 2}}"));
        var game = Build(false);
        var inputs = game.LoadDefaultMatch();
        var match = game.Prepare(inputs, Duel(inputs)).Require();
        using var session = match.StartLocal(new(StartPaused: true));
        for (int i = 0; i < 5; i++) session.StepOnce();
        var result = session.Completion.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        NavigationChecks.Check(result.Outcome is { WinningPlayer: 1, Tick: 1, Reason: "truck-race" }, "Last phase ignored or extra step.");
        NavigationChecks.Reject<InvalidOperationException>(() => session.Submit(default(WorldCommand)));
        var replaced = Builder().AddModule(new Module("replacement", r =>
            r.AddMechanic<PulseOptions>("Replace", (context, _) => new PhaseProbe(
                context.Placement.InitialActors.First(a => a.Owner == 1).Actor, context.UnitType("supply-truck"), true, []))))
            .Build(WithYaml("test: {Replace: {Step: 1}, LastHeadquarters: {Types: [supply-truck]}}"));
        var replacement = replaced.Prepare(replaced.LoadDefaultMatch(), Duel(inputs)).Require();
        using var live = replacement.CreateWorld();
        live.Step([Lose(replacement, 1, type: "supply-truck")]);
        NavigationChecks.Check(!live.IsFinished && live.Match!.IsActive(1),
            "An objective replaced in the last phase triggered premature elimination.");
        var cancelled = Build(true);
        using var world = cancelled.Prepare(cancelled.LoadDefaultMatch(), Duel(inputs)).Require().CreateWorld();
        NavigationChecks.Reject<OperationCanceledException>(() => world.Step(cancellationToken: stop.Token));
        NavigationChecks.Check(!world.IsFinished && world.Events.ToArray().All(e => e.Kind != WorldEventKind.MatchEnded), "Cancelled result published.");
        NavigationChecks.Reject<InvalidOperationException>(() => new FrameExchange().TryPublish(world));
    }
}
