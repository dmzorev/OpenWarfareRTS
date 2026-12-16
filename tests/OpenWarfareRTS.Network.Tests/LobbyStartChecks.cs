using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Network;
using OpenWarfareRTS.Game;

internal static class LobbyStartChecks
{
    public static void Run()
    {
        var manifest = TestContent.Manifest("isometric/game.yaml");
        var map = GameMap.Load(manifest.Files.Read(manifest.Settings.Match.DefaultMap), manifest.LoadUnits());
        var set = StartingSet.Load(manifest.Files.Read(manifest.Settings.Match.DefaultStartSet));
        var setup = new MatchSetupOptions(map.Id, set.Id, 0, 2, 25,
            [new(SlotController.Human, 1), new(SlotController.Ai, 0), new(SlotController.None, 2), new(SlotController.None, 3)]).Bind(map, set);
        var options = MatchSetupOptions.Parse(setup.Serialize());
        var match = options.Prepare(map, set);
        using var lobby = options.CreateWorld(match, 1, restrict: true);
        using var reference = map.Prepare(new Dictionary<string, PlayerDefinition>
        {
            ["red"] = new(1, "Синий"), ["blue"] = new(2, "Красный")
        }, set).CreateWorld(new GameplayMechanics { FogMode = FogMode.Hidden, FogCellSize = 1024 },
            workers: 4, restrictPlayerCommands: true);

        // Historic records run the recorded orders, even if the original bot profile is no longer installed.
        var game = GameBuilder.Standard("isometric").Build(manifest);
        var inputs = game.LoadDefaultMatch();
        var state = new MatchState(Guid.NewGuid(), 1, 0, MatchPhase.Playing,
            setup.Seats.Select((seat, i) => new MatchSlot((uint)i + 1, seat.Controller,
                seat.Controller == SlotController.Human, seat.Controller == SlotController.Human)), "start");
        var initial = lobby.Report();
        foreach (var version in new[] { "openrts-lobby-v2", "openrts-lobby-v3", "openrts-lobby-v4", "openrts-lobby-v5" })
        {
            string json = version is "openrts-lobby-v2" or "openrts-lobby-v3"
                ? System.Text.Json.JsonSerializer.Serialize(new { setup.Map, setup.Mode, setup.Fog, setup.Delay, setup.TickRate, setup.Seats })
                : setup.Serialize();
            var descriptor = setup.Describe(game.ContentFingerprint, match.Seed) with { Rules = version };
            using var history = new MemoryStream();
            using (var journal = new StarJournal(history, descriptor, initial.StateHash, StarProtocol.WriteState(state), json))
            {
                journal.Write(StarProtocol.Check(StarProtocol.Finish, 0, initial.StateHash));
                journal.Complete();
            }
            history.Position = 0;
            var result = StarJournal.Replay(history, info => MatchDocument.ReadReplay(info, game.ContentFingerprint)
                .Bind(game, inputs).CreateWorld());
            if (result != initial) throw new Exception($"Changed legacy start for {version}.");
        }
        var recipe = game.Prepare(inputs.WithDefaultBotProfile(), MatchDocument.Request(options, inputs.Map)).Require().Recipe;
        var current = MatchDocument.Read(new MatchDocument(options, recipe).Write());
        using var bound = current.Bind(game, inputs).CreateWorld();
        if (!bound.PlayerCommandsRestricted) throw new Exception("Unrestricted network world.");

        var poses = new EntityPose[lobby.Count];
        lobby.CopyPoses(poses);
        if (!poses.Take(6).Select(p => (p.Id.Value, p.Presentation.Owner, map.Catalog.Units[p.UnitType].Id))
            .SequenceEqual(new (uint, uint, string)[] {
                (1, 2, "supply-center"), (2, 2, "construction-engineer"), (3, 2, "supply-truck"),
                (4, 1, "supply-center"), (5, 1, "construction-engineer"), (6, 1, "supply-truck") }))
            throw new Exception("Swapping starts changed spawn order, types or ownership.");

        using var free = options.CreateWorld(match, 1, restrict: false);
        if (free.Report() != lobby.Report() || free.PlayerCommandsRestricted || !lobby.PlayerCommandsRestricted)
            throw new Exception("Check authority separately from the initial state hash.");
        WorldCommand[] foreign = [new(1, 1, 1, CommandKind.Move, new(2), new(lobby.Width / 2, lobby.Depth / 2))];
        free.Step(foreign);
        for (int tick = 0; tick <= 8; tick++)
        {
            if (tick != 0)
            {
                WorldCommand[] commands = tick == 1 ? foreign : [];
                lobby.Step(commands);
                reference.Step(commands);
                bound.Step(commands);
            }
            if (lobby.Report() != bound.Report() || !lobby.Events.SequenceEqual(bound.Events) ||
                lobby.Report() != reference.Report() || !lobby.Events.SequenceEqual(reference.Events))
                throw new Exception($"Lobby and explicit map start differ on tick {tick}.");
            if (tick == 1 && (lobby.Events is not [{ Kind: WorldEventKind.CommandDenied }] ||
                free.Events.Length != 0 || free.Report() == lobby.Report()))
                throw new Exception("Only the restricted world should deny the foreign order.");
        }
    }
}
