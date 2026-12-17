using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

internal static partial class LocalMatchChecks
{
    internal static void Advance(LocalMatchSession session, int ticks)
    {
        session.Ready.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        long target;
        using (var frame = session.Frames.AcquireLatest()!) target = frame.Tick + ticks;
        for (int i = 0; i < ticks; i++) session.StepOnce();
        NavigationChecks.Check(SpinWait.SpinUntil(() =>
        {
            if (session.Completion.IsFaulted) session.Completion.GetAwaiter().GetResult();
            using var frame = session.Frames.AcquireLatest();
            return frame?.Tick == target;
        }, TimeSpan.FromSeconds(30)), $"Timed out waiting for {target}.");
    }

    private static void ContinueLocal()
    {
        var game = GameBuilder.Standard("iso").Build(TestContent.Manifest("isometric/game.yaml"));
        var inputs = game.LoadDefaultMatch().WithDefaultBotProfile();
        var match = game.Prepare(inputs, Duel with { Headquarters = "supply-center" }).Require();
        var hashes = new List<string>();
        bool building = false, executing = false;
        void Observe(SimulationWorld world)
        {
            hashes.Add(world.Report().StateHash);
            if (world.Tick == 75) building = world.ConstructionProjectCount > 0;
            if (world.Tick == 76) executing = NavigationChecks.Poses(world).Any(p => p.Order.QueuedCount > 0);
        }
        using var live = match.StartLocal(new(StartPaused: true, ObserveTick: Observe));
        var truck = match.Placement.InitialActors.Single(a => a.Owner == 1 &&
            match.Placement.Map.Catalog.Units[a.Type].Id == "supply-truck").Actor;
        live.Submit(new WorldCommand(0, 0, 0, CommandKind.Stop, truck));
        Advance(live, 75);
        var order = new WorldCommand(0, 0, 0, CommandKind.MoveSelected, Position: new(8192, 8192),
            Recipients: new([truck]), Queued: true);
        NavigationChecks.Check(live.Submit(order) == 2, "Unexpected input sequence.");
        var saved = live.CaptureAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var bytes = saved.Write();
        var copy = LocalMatchSave.Read(bytes);
        NavigationChecks.Check(building && copy.Tick == 75 && copy.PendingCount == 1 && bytes.SequenceEqual(copy.Write()), "Noncanonical save.");
        var rebound = game.Bind(inputs, copy.Recipe).Require();
        var resumedHashes = new List<string>();
        using var resumed = rebound.ResumeLocal(copy, new(StartPaused: true, Workers: 4,
            ObserveTick: w => resumedHashes.Add(w.Report().StateHash)));
        resumed.Ready.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        NavigationChecks.Check(resumed.Bots.Single().Diagnostics == live.Bots.Single().Diagnostics, "Lost bot memory.");
        NavigationChecks.Check(bytes.SequenceEqual(resumed.CaptureAsync().GetAwaiter().GetResult().Write()), "Round-trip changed the save.");
        LocalMatchSave? queued = null;
        foreach (var session in new[] { live, resumed })
        {
            NavigationChecks.Check(session.Submit(order with { Position = new(20480, 20480) }) == 3, "Input sequence did not resume.");
            Advance(session, 1);
            if (session == live) queued = LocalMatchSave.Read(live.CaptureAsync().GetAwaiter().GetResult().Write());
            Advance(session, 500);
            session.Submit(WorldCommand.Surrender());
            Advance(session, 1);
        }
        var report = live.Completion.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        NavigationChecks.Check(report.Outcome is { Tick: 577, WinningPlayer: 2 } &&
            resumed.Completion.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() == report &&
            hashes.Skip(75).SequenceEqual(resumedHashes), "Resumed tick hashes diverged.");
        NavigationChecks.Check(executing && queued?.PendingCount == 0, "Expected an executing movement queue.");
        var queueHashes = new List<string>();
        using var middle = rebound.ResumeLocal(queued!, new(Realtime: false, EndTick: 576,
            ObserveTick: w => queueHashes.Add(w.Report().StateHash)));
        middle.Completion.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        NavigationChecks.Check(hashes.Skip(76).Take(501).SequenceEqual(queueHashes), "Unit queue diverged after loading.");
        var original = live.GetCommandLog();
        var restored = resumed.GetCommandLog();
        NavigationChecks.Check(original.Any(c => c.Issuer == 2 && c.Tick > saved.Tick) && original.Length == restored.Length &&
            original.Zip(restored).All(pair => pair.First with { Recipients = null } == pair.Second with { Recipients = null } &&
                (pair.First.Recipients?.Ids.ToArray() ?? []).SequenceEqual(pair.Second.Recipients?.Ids.ToArray() ?? [])),
            "Human or AI command history changed.");
        NavigationChecks.Check(rebound.RunHeadless(600, restored) == report, "Replay lost orders before the save.");
    }

    private static void SaveFailures()
    {
        var game = GameBuilder.Standard("iso").Build(TestContent.Manifest("isometric/game.yaml"));
        var bare = game.LoadDefaultMatch();
        var inputs = bare.WithDefaultBotProfile();
        var match = game.Prepare(inputs, Duel).Require();
        using var live = match.StartLocal(new(StartPaused: true));
        var path = Path.GetTempFileName();
        try
        {
            live.SaveAsync(path).GetAwaiter().GetResult();
            var first = LocalMatchSave.ReadFile(path);
            NavigationChecks.Check(first.Tick == 0, "Saving on pause advanced the clock.");
            Advance(live, 8);
            NavigationChecks.Check(live.TryAutosaveAsync(path, 8, 8).GetAwaiter().GetResult() &&
                !live.TryAutosaveAsync(path, 8, 8).GetAwaiter().GetResult(), "Autosave repeated at the same tick.");
            byte[] data = File.ReadAllBytes(path);
            var save = LocalMatchSave.Read(data);
            NavigationChecks.Check(save.Tick == 8, "Stale file.");
            NavigationChecks.Reject<InvalidDataException>(() => LocalMatchSave.Read(data[..^1]));
            data[^2] ^= 1;
            NavigationChecks.Reject<InvalidDataException>(() => LocalMatchSave.Read(data));
            NavigationChecks.Reject<InvalidDataException>(() => game.Bind(bare, save.Recipe).Require().ResumeLocal(save));
            NavigationChecks.Reject<InvalidDataException>(() => game.Prepare(inputs, Duel with { Seed = 123 }).Require().ResumeLocal(save));
            NavigationChecks.Reject<OperationCanceledException>(() => live.SaveAsync(path, new CancellationToken(true)).GetAwaiter().GetResult());
            NavigationChecks.Check(LocalMatchSave.ReadFile(path).Tick == 8, "Last successful save was replaced.");
            Advance(live, 1);
        }
        finally { File.Delete(path); }
    }
}
