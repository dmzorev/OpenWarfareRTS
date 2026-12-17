using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;

internal static partial class LocalMatchChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Local save: capture and custom traits", GameModuleChecks.SaveDuringCapture);
        test("Local save: pending input, active AI, 500 ticks and replay", ContinueLocal);
        test("Local save: corruption, incompatible planners and atomic slots", SaveFailures);
        test("Local match: custom set, profile binding, restart and command playback", Restart);
        test("Local match: check actual starting units only for bot seats", Compatibility);
        test("Local match: map profile, allied bots, gaps and 4/8 player maps", Maps);
    }

    private static readonly MatchRequest Duel = new() { Seed = 1, Seats = [Seat.Human(1, "red"), Seat.Bot(2, "blue")] };

    private static void Restart()
    {
        var manifest = TestContent.Manifest("isometric/game.yaml");
        var game = GameBuilder.Standard("iso").Build(manifest);
        var settings = manifest.Settings.Match;
        var set = manifest.Files.Read(settings.DefaultStartSet);
        var map = MapCompiler.Load(manifest.Files.Read(settings.DefaultMap), game.Catalog);
        var bare = game.FromCompiled(map, StartingSet.Load(set with { Text = set.Text.Replace("id: supply", "id: custom") }));
        var inputs = bare.WithDefaultBotProfile();
        var match = game.Prepare(inputs, Duel).Require();
        var bot = match.Recipe.Seats[1].Bot!;
        NavigationChecks.Check(match.Recipe.StartSetId == "custom" && bot.Start.Center == inputs.Map.StartPosition("blue") &&
            bot.ProfileId == settings.AiProfile && bot.PolicyVersion == SkirmishAi.PolicyVersion,
            "The recipe lost the custom set, swapped start or map profile.");
        const int ticks = 100;
        using var session = match.StartLocal(new(Workers: 4, Realtime: false, EndTick: ticks), out var bots);
        var report = session.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        var log = session.GetCommandLog();
        NavigationChecks.Check(bots is [{ PlayerId: 2 }] && log.Length > 0 && log.All(c => c.Issuer == 2), "Missing bot orders.");
        var ai = manifest.Files.Read(settings.AiConfig);
        var named = bare.WithBotProfile(ai, "infantry-skirmish").WithDefaultBotProfile();
        var explicitBot = game.Prepare(named, Duel with
        {
            Seats = [Seat.Human(1, "red"), Seat.Bot(2, "blue", profileId: "infantry-skirmish")]
        }).Require();
        NavigationChecks.Check(named.DefaultProfileId == settings.AiProfile &&
            explicitBot.Recipe.Seats[1].Bot!.ProfileId == "infantry-skirmish", "Lost the explicit seat override.");
        var profile = SkirmishAiCatalog.Load(ai, inputs.Map.Catalog, settings.AiProfile);
        using var legacy = MapScenario.Prepare(inputs.Map, inputs.StartSet, ["red", "blue"], [true, true])
            .CreateWorld(1, restrictPlayerCommands: true);
        var planner = SkirmishAiScenario.Create(game.Catalog, profile, inputs.Map, 2, ["red", "blue"]);
        NavigationChecks.Check(SkirmishAiScenario.Run(legacy, planner, ticks) == report, "Local session diverged from the legacy planner.");
        using var restart = match.StartLocal(new(Realtime: false, EndTick: ticks));
        NavigationChecks.Check(restart.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult() == report &&
            restart.GetCommandLog().SequenceEqual(log), "Local restart reused bot state or changed the command stream.");

        var playback = game.Bind(bare, match.Recipe).Require();
        using var replay = playback.CreateWorld();
        NavigationChecks.Check(DiagnosticScenario.Run(replay, ticks, log) == report, "Playback generated extra commands.");
        NavigationChecks.Reject<InvalidDataException>(() => playback.StartLocal());
        var changed = bare.WithBotProfile(ai with { Text = ai.Text.Replace("CreditReserve: 300", "CreditReserve: 301") }, bot.ProfileId);
        NavigationChecks.Reject<InvalidDataException>(() => game.Bind(changed, match.Recipe).Require().StartLocal());
    }

    private static void Compatibility()
    {
        var manifest = TestContent.Manifest("isometric/game.yaml");
        var game = GameBuilder.Standard("iso").Build(manifest);
        var settings = manifest.Settings.Match;
        var set = manifest.Files.Read(settings.DefaultStartSet);
        var map = MapCompiler.Load(manifest.Files.Read(settings.DefaultMap), game.Catalog);
        var bare = game.FromCompiled(map, StartingSet.Load(set));
        var humans = game.Prepare(bare, Duel with { Seats = [Seat.Human(1, "red"), Seat.Human(2, "blue")] }).Require();
        using var session = humans.StartLocal(new(Realtime: false, EndTick: 2), out var bots);
        session.Completion.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        NavigationChecks.Check(bots.Count == 0 && session.GetCommandLog().Length == 0, "Humans should not require any AI profile.");
        NavigationChecks.Check(game.Prepare(bare, Duel).Diagnostics.Single().Code == "ai.profile.missing", "Missing AI profile accepted.");
        var inputs = bare.WithDefaultBotProfile();
        NavigationChecks.Check(game.Prepare(inputs, Duel with { Seats = [Seat.Bot(1, "blue"), Seat.Human(2, "red")] })
            .Diagnostics.Single().Code == "ai.seat.invalid", "Issuer 1 is reserved for local commands.");
        var allied = game.Prepare(inputs, Duel with { Seats = [Seat.Human(1, "blue", 1), Seat.Bot(2, "red", 1)] })
            .Require().Recipe.Seats[1].Bot!.Start;
        NavigationChecks.Check(allied.Objective == allied.Center, "With only allies the planner must stay at its own base.");
        Missing("construction-engineer", "ai.engineer.missing");
        Missing("supply-center", "ai.producer.missing");
        void Missing(string type, string code)
        {
            var damaged = StartingSet.Load(set with { Text = set.Text.Replace(type, "rifleman") });
            var error = game.Prepare(game.FromCompiled(map, damaged).WithDefaultBotProfile(), Duel).Diagnostics.Single();
            NavigationChecks.Check(error.Code == code && error.UnitId == type && error.Field == "Seats[1].Bot", error.Message);
        }
    }

    private static void Maps()
    {
        var game = GameBuilder.Standard("iso").Build(LiveContent.Manifest("isometric/game.yaml"));
        foreach (var (name, count) in new[] { ("crossroads", 4), ("stone-crown", 8) })
        {
            var inputs = game.LoadMatch($"isometric/maps/{name}.mapsource.json").WithDefaultBotProfile();
            var starts = inputs.Map.Slots;
            NavigationChecks.Check(starts.Count == count, "Unexpected map capacity.");
            var seats = starts.Select((start, i) => i switch
            {
                0 => Seat.Human(1, start),
                1 => Seat.Closed(2),
                _ => Seat.Bot((uint)i + 1, start, 2)
            }).Reverse().ToArray();
            var match = game.Prepare(inputs, new() { Seed = 1, Seats = seats, TickRate = 30 }).Require();
            var profile = SkirmishAiCatalog.Load(LiveContent.Read("isometric/ai/skirmish-ai.yaml"), inputs.Map.Catalog, inputs.DefaultProfileId);
            NavigationChecks.Check(match.Recipe.Seats[1].StartId is null && match.Recipe.Seats.Skip(2).All(s =>
                s.Bot?.Start == SkirmishStart.Resolve(inputs.Map, profile, s.StartId!, [starts[0]])), "Ally or closed start targeted.");
            using var session = match.StartLocal(new(Realtime: false, EndTick: 5), out var bots);
            session.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            var issuers = session.GetCommandLog().Select(c => c.Issuer).Distinct();
            NavigationChecks.Check(bots.Count == count - 2 && bots.Select(b => b.PlayerId).SequenceEqual(issuers), "Bot issuers lost their seat IDs.");
        }
        var sea = game.LoadMatch("isometric/maps/open-sea.mapsource.json").WithDefaultBotProfile();
        var naval = game.Prepare(sea, new() { Seed = 1, Seats = [Seat.Human(1, sea.Map.Slots[0]), Seat.Bot(2, sea.Map.Slots[1])] }).Require();
        var rebound = game.Bind(sea, MatchRecipe.Read(naval.Recipe.Write())).Require();
        NavigationChecks.Check(rebound.Recipe.Seats.SequenceEqual(naval.Recipe.Seats), "Naval route changed in transit.");
        NavigationChecks.Check(naval.Recipe.Seats[1].Bot is { ProfileId: "naval-skirmish", Start.NavalRoute: not null },
            "Naval match retained the previous land profile.");
    }
}
