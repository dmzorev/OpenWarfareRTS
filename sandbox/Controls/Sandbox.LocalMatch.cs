using OpenWarfareRTS.Godot.Controls;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Network;

public partial class Sandbox
{
    private PreparedMatch PrepareDirectMatch(string path, string? startSetPath)
    {
        MatchInputs inputs;
        if (SceneMapBundle.IsPath(path))
        {
            // Validate Godot dependencies and retain the scene for presentation.
            var projection = LoadSceneProjection(path, _game.Catalog);
            inputs = _game.LoadCompiledMatch(projection, path, startSetPath, ReadMapSource);
        }
        else inputs = _game.LoadMatch(path, startSetPath, ReadMapSource);

        return _game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, seed: 1) with
        {
            Authority = CommandAuthority.LocalSandbox, Fog = _matchFogMode,
            Vision = new(FogVisibilityHoldTicks: _fogHoldTicks)
        }).Require();
    }

    // All profile I/O and catalog binding happens on the menu thread, once per selection.
    private MatchInputs BotInputs(GameMap map, StartingSet set)
    {
        if (_botInputs is { } cached && cached.Map == map && cached.StartSet == set) return cached;
        var (projection, path) = _setupMaps[map.Id];
        var inputs = _game.FromCompiled(projection, set, path);
        return _botInputs = _aiProfileId is null ? inputs.WithDefaultBotProfile()
            : inputs.WithBotProfile(ReadMapSource(_manifest.Settings.Match.AiConfig), _aiProfileId);
    }

    private string? LocalAiUnavailable(GameMap map, StartingSet set, MatchSeat human, MatchSeat bot)
    {
        if (map.Slots.Count < 2) return Loc.Text("lobby.ai-requires-at-least-two-starting");
        try
        {
            // Probe this pair of starts. Preparation checks the full list and alliances at launch.
            var result = _game.Prepare(BotInputs(map, set), new()
            {
                Seed = 1, Seats = [Seat.Human(1, map.Slots[human.Start]) with { FactionId = human.FactionId },
                    Seat.Bot(2, map.Slots[bot.Start]) with { FactionId = bot.FactionId }]
            });
            return result.Value is null ? ExplainLocalError(result.Diagnostics[0]) : null;
        }
        catch (Exception error) when (error is ContentException or IOException or ArgumentException or InvalidDataException)
        {
            return Loc.Format("lobby.could-not-load-ai-profile", error.Message);
        }
    }

    private static string ExplainLocalError(MatchDiagnostic error) => error.Code switch
    {
        "ai.engineer.missing" => Loc.Format("lobby.the-starting-set-lacks-a-unit", error.UnitId),
        "ai.producer.missing" => Loc.Format("lobby.ai-producer", error.UnitId),
        "ai.route.invalid" => Loc.Text("lobby.the-naval-ai-profile-requires-open"),
        _ => error.Message
    };

    private MatchRequest SkirmishRules(MatchInputs inputs, MatchRequest request) =>
        !_game.Declarations.HasVictory && request.HasOpponents && inputs.StartSet?.Headquarters is { } type
            ? request with { Headquarters = type } : request;

    private PreparedMatch PrepareLocal(MatchSetupOptions options)
    {
        var (projection, path) = _setupMaps[options.Map];
        var set = _setupSets[options.Mode];
        bool hasBots = options.Seats.Any(s => s.Controller == SlotController.Ai);
        var inputs = hasBots ? BotInputs(projection.Map, set) : _game.FromCompiled(projection, set, path);
        var request = MatchDocument.Request(options, inputs.Map,
            authority: hasBots ? CommandAuthority.Players : CommandAuthority.LocalSandbox);
        var result = _game.Prepare(inputs, SkirmishRules(inputs, request));
        return result.Value ?? throw new InvalidDataException(ExplainLocalError(result.Diagnostics[0]));
    }
}
