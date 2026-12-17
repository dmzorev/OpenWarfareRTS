using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Samples;

internal static class CampaignChecks
{
    internal static void Run(Action<string, Action> test)
    {
        test("Campaign: validated options, mission order and independent outcomes", Flow);
        test("Campaign: both maps can be won through combat", Assault);
        test("Campaign: conditional reinforcements, local save and deterministic restore", Save);
    }

    private static PreparedMatch Prepare(CampaignRun run, GameManifest manifest) =>
        run.Prepare(GameBuilder.Standard("iso").AddModule(new CampaignScenario()), manifest);

    private static void Flow()
    {
        var manifest = GameManifest.Load(TestContent.Files, "isometric/game.yaml");
        var source = manifest.Files.Read(manifest.Settings.Match.Campaigns.First());
        var campaign = Campaign.Load(source);
        foreach (var invalid in new[] { source.Text.Replace("Id: pass", "Id: ford"),
            source.Text.Replace("Default: normal", "Default: unknown"), source.Text.Replace("difficulty: hard", "typo: hard"),
            source.Text.Replace("Map: isometric", "Map: ../isometric") })
            NavigationChecks.Reject<ContentException>(() => Campaign.Load(source with { Text = invalid }));
        NavigationChecks.Reject<ArgumentException>(() => new CampaignRun(campaign, 0, new Dictionary<string, string> { ["support"] = "invalid" }));
        var first = new CampaignRun(campaign, 0);
        NavigationChecks.Check(first.Variables["difficulty"] == "normal" && first.Mission.Id == "ford", "Incorrect defaults.");
        var match = Prepare(first, manifest);
        using var world = match.CreateWorld();
        world.Step([WorldCommand.Surrender().WithStamp(1, 2, 1)]);
        NavigationChecks.Check(CampaignRun.Won(world.Match!), "Enemy surrender did not end the mission.");
        var second = first.Next!;
        NavigationChecks.Check(second.Mission.Id == "pass" && second.Next == null, "Incorrect campaign order.");
        var final = Prepare(second, manifest);
        using var fresh = final.CreateWorld();
        NavigationChecks.Check(fresh.Tick == 0 && fresh.Match!.IsActive(2) && final.Recipe.MapId != match.Recipe.MapId, "Leaked world state.");
        fresh.Step([WorldCommand.Surrender().WithStamp(1, 1, 1)]);
        NavigationChecks.Check(!CampaignRun.Won(fresh.Match!) && fresh.IsFinished, "Defeat counted as victory.");
        using var retry = final.CreateWorld();
        retry.Step([WorldCommand.Surrender().WithStamp(1, 1, 1), WorldCommand.Surrender().WithStamp(1, 2, 1)]);
        NavigationChecks.Check(!CampaignRun.Won(retry.Match!) && retry.Match!.Outcome!.IsDraw, "Draw counted as victory.");
    }

    private static void Assault()
    {
        var manifest = GameManifest.Load(TestContent.Files, "isometric/game.yaml");
        var campaign = Campaign.Load(manifest.Files.Read(manifest.Settings.Match.Campaigns.First()));
        for (var run = new CampaignRun(campaign, 0); run != null; run = run.Next)
        {
            var match = Prepare(run, manifest);
            var orders = match.Placement.InitialActors.Where(actor => actor.Owner == 1)
                .Select((actor, index) => new WorldCommand(1, 1, index + 1, CommandKind.AttackMove,
                    actor.Actor, new(29 * 1024, 12 * 1024)));
            var report = match.RunHeadless(1800, orders);
            NavigationChecks.Check(report.Outcome?.WinningPlayer == 1, $"Assault failed on {run.Mission.Id}: {report}");
        }
    }

    private static void Save()
    {
        var manifest = GameManifest.Load(TestContent.Files, "isometric/game.yaml");
        var campaign = Campaign.Load(manifest.Files.Read(manifest.Settings.Match.Campaigns.First()));
        var choices = new Dictionary<string, string> { ["difficulty"] = "hard", ["support"] = "infantry" };
        var first = new CampaignRun(campaign, 0, choices);
        choices.Clear();
        var run = first.Next!;
        var match = Prepare(run, manifest);
        var standard = Prepare(new CampaignRun(campaign, 1), manifest);
        NavigationChecks.Check(match.Recipe.Digest != standard.Recipe.Digest && run.Variables["support"] == "infantry", "Lost campaign settings.");
        using var live = match.StartLocal(new(StartPaused: true));
        LocalMatchChecks.Advance(live, 80);
        var save = LocalMatchSave.Read(live.CaptureAsync().GetAwaiter().GetResult().Write());
        NavigationChecks.Reject<InvalidDataException>(() => standard.ResumeLocal(save));
        using var resumed = match.ResumeLocal(save, new(StartPaused: true, Workers: 4));
        foreach (var session in new[] { live, resumed })
        {
            LocalMatchChecks.Advance(session, 30);
            using var frame = session.Frames.AcquireLatest()!;
            NavigationChecks.Check(frame.Poses.Length == match.Placement.UnitCount + 4, "Missing or duplicated wave.");
        }
        NavigationChecks.Check(live.CaptureAsync().Result.Write().SequenceEqual(resumed.CaptureAsync().Result.Write()), "Restored mission diverged.");
        NavigationChecks.Check(standard.RunHeadless(110, []).EntityCount == standard.Placement.UnitCount + 1, "Default script selection failed.");
    }
}
