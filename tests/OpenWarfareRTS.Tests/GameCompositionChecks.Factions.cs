using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

internal static partial class GameCompositionChecks
{
    private static void FactionStarts()
    {
        var game = GameBuilder.Standard("iso").Build(LiveContent.Manifest("isometric/game.yaml"));
        var bare = game.LoadDefaultMatch();
        var inputs = bare.WithDefaultBotProfile();
        var seats = new[] { Seat.Human(1, inputs.Map.Slots[0]) with { FactionId = "standard" },
            Seat.Bot(2, inputs.Map.Slots[1]) with { FactionId = "classic" }, Seat.Closed(3) };
        var match = game.Prepare(inputs, new() { Seed = 41, Seats = seats }).Require();
        var recipe = MatchRecipe.Read(match.Recipe.Write());
        NavigationChecks.Check(recipe.Version == 4 && recipe.Seats[1].Faction?.StartSetId == "classic-supply" &&
            recipe.Seats[1].Bot?.ProfileId == "classic-skirmish" && recipe.Seats[2].Faction == null,
            "The resolved faction set or bot profile is missing.");
        var playback = game.Bind(bare, recipe).Require();
        using var world = playback.CreateWorld();
        var players = new PlayerPose[world.PlayerCount];
        world.CopyPlayers(players);
        NavigationChecks.Check(players.Single(p => p.Id == 1).Credits == 5000 && players.Single(p => p.Id == 2).Credits == 4900 &&
            playback.Placement.InitialUnitTypes(2).Any(t => inputs.Map.Catalog.Units[t].Id == "classic-rifleman") &&
            !playback.Placement.InitialUnitTypes(3).Any(), "Mixed starting sets leaked across seats.");
        var random = seats.Take(2).Select(s => s with { FactionId = LobbySettings.RandomFaction }).ToArray();
        var choices = new HashSet<string>();
        for (ulong seed = 1; seed <= 8; seed++)
        {
            var request = new MatchRequest { Seed = seed, Seats = random };
            var resolved = game.Prepare(inputs, request).Require().Recipe;
            var reversed = game.Prepare(inputs, request with { Seats = random.Reverse().ToArray() }).Require().Recipe;
            choices.Add(resolved.Seats[1].Faction!.Id);
            NavigationChecks.Check(resolved.Digest == reversed.Digest && resolved.Seats[1].Faction!.Id == game.Lobby.RollFaction(seed, 2) &&
                game.Bind(bare, MatchRecipe.Read(resolved.Write())).Require().Recipe.Digest == resolved.Digest,
                "Random selection depends on request order or replayed defaults.");
        }
        NavigationChecks.Check(choices.Count == 2, "Seed never changes the random side.");
        var water = game.LoadMatch(game.Match.Maps.First(m => m.AiProfile == "naval-skirmish").Path).WithDefaultBotProfile();
        NavigationChecks.Check(water.ProfileFor("classic") == "naval-skirmish" && inputs.ProfileFor("classic") == "classic-skirmish",
            "A land profile escaped into a naval match.");
    }

    private static void FactionFiles()
    {
        const string manifest = "isometric/game.yaml";
        var game = GameBuilder.Standard("iso").Build(LiveContent.Manifest(manifest));
        var input = game.LoadDefaultMatch().WithDefaultBotProfile();
        var recipe = game.Prepare(input, new()
        {
            Seed = 41, Seats = [Seat.Human(1, input.Map.Slots[0]), Seat.Bot(2, input.Map.Slots[1]) with { FactionId = "classic" }]
        }).Require().Recipe;

        // A replay installation can omit the AI file. Change only the alternative set to test its identity.
        bool changed = false;
        var files = new ContentFiles(path =>
        {
            if (path == game.Match.AiConfig) throw new FileNotFoundException(path);
            string text = LiveContent.Read(path).Text;
            return changed && path.EndsWith("/classic-supply.yaml", StringComparison.Ordinal)
                ? text.Replace("credits: 4900", "credits: 4000") : text;
        }, path => Directory.Exists(Path.Combine("sandbox", "content", path))
            ? LiveContent.Files.Expand([path]).Select(f => f.Name).ToArray() : null);
        GameDefinition Load() => GameBuilder.Standard("iso").Build(GameManifest.Load(files, manifest));
        var offline = Load();
        using var replay = offline.Bind(offline.LoadDefaultMatch(), MatchRecipe.Read(recipe.Write())).Require().CreateWorld();
        foreach (var choice in offline.Match.Maps)
        {
            var map = offline.LoadMatch(choice.Path);
            if (!map.Map.IsSkirmish) continue;
            var sides = map.Map.Slots.Select((slot, i) => Seat.Human((uint)i + 1, slot) with { FactionId = "classic" }).ToArray();
            offline.Prepare(map, new() { Seed = 3, Seats = sides }).Require();
        }
        changed = true;
        var modified = Load();
        NavigationChecks.Check(modified.Bind(modified.LoadDefaultMatch(), recipe).Diagnostics.Single().Code == "faction.mismatch",
            "The changed player start was silently accepted.");
    }

    private static void FactionProduction()
    {
        var game = GameBuilder.Standard("iso").Build(LiveContent.Manifest("isometric/game.yaml"));
        var layer = new MapLayer(["grass"], new int[48 * 32]);
        var map = MapCompiler.Compile(new("duel", true, 48, 32, layer, layer,
            [new("west", new(8704, 8192)), new("east", new(39424, 22528), true)], []), game.Catalog);
        var set = StartingSet.Load(new("training.yaml", """
            version: 1
            id: training
            credits: 5000
            units:
              - { type: barracks, offset: [0, 0] }
              - { type: factory, offset: [8192, 0] }
            """));
        var match = game.Prepare(game.FromCompiled(map, set), new()
        {
            Seed = 1, Headquarters = "barracks", Seats = [Seat.Human(1, "west") with { FactionId = "classic" }, Seat.Human(2, "east")]
        }).Require();
        using var world = match.CreateWorld();
        int Type(string name) => game.Catalog.Units.IndexOf(game.Catalog.Units.Single(u => u.Id == name));
        var barracks = match.Placement.InitialActors.Single(a => a.Type == Type("classic-barracks")).Actor;
        var factory = match.Placement.InitialActors.Single(a => a.Type == Type("classic-factory")).Actor;
        var frames = new FrameExchange();
        int? Missing(SimulationWorld current)
        {
            frames.TryPublish(current);
            using var frame = frames.AcquireLatest()!;
            var players = frame.Players.ToArray();
            NavigationChecks.Check(players.Single(p => p.Id == 2).Production.MissingBuilding(Type("heavy-gunner")) == null, "Gate leaked across players.");
            return players.Single(p => p.Id == 1).Production.MissingBuilding(Type("heavy-gunner"));
        }
        NavigationChecks.Check(Missing(world) == null, "Completed factory did not unlock production.");
        world.Step([new(1, 1, 1, CommandKind.EnqueueTask, barracks, Action: "rifleman")]);
        var tasks = new TaskPose[1];
        world.CopyTaskPoses(tasks);
        NavigationChecks.Check(tasks[0].UnitType == Type("classic-rifleman"), "Queue reports the wrong product.");
        for (int i = 0; i < 400 && world.TaskCount > 0; i++) world.Step();
        NavigationChecks.Check(NavigationChecks.Poses(world).Any(p => p.UnitType == tasks[0].UnitType && p.Presentation.Owner == 1), "Produced the base unit.");
        world.Step([new(world.Tick + 1, 1, 1, CommandKind.EnqueueTask, barracks, Action: "heavy-gunner", Repeat: true)]);
        NavigationChecks.Check(world.TaskCount == 1, "The completed factory did not permit the initial order.");
        using (var paid = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => match.CreateWorld()))
        {
            NavigationChecks.Check(Missing(paid) == null, "Snapshot lost the completed building.");
            paid.Step([new(paid.Tick + 1, 0, 1, CommandKind.Destroy, factory)]);
            for (int i = 0; i < 400 && paid.TaskCount > 0; i++) paid.Step();
            NavigationChecks.Check(paid.TaskCount == 0 && NavigationChecks.Poses(paid).Count(p => p.UnitType == Type("heavy-gunner")) == 1,
                "The paid order should complete once without repeating.");
        }
        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, factory)]);
        NavigationChecks.Check(Missing(world) == Type("classic-factory"), "Lost factory did not lock production.");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => match.CreateWorld());
        NavigationChecks.Check(Missing(restored) == Type("classic-factory"), "Restored gate is stale.");
        int queued = restored.TaskCount;
        restored.Step([new(restored.Tick + 1, 1, 1, CommandKind.EnqueueTask, barracks, Action: "heavy-gunner")]);
        NavigationChecks.Check(restored.TaskCount == queued, "A direct command bypassed the missing requirement.");
    }
}
