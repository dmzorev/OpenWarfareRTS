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
            if (!projection.Map.IsSkirmish && startSetPath is not null)
                throw new ArgumentException($"Map '{projection.Map.Id}' has fixed placements and does not accept a starting set.");
            var set = projection.Map.IsSkirmish
                ? StartingSet.Load(ReadMapSource(startSetPath ?? _manifest.Settings.Match.DefaultStartSet)) : null;
            inputs = _game.FromCompiled(projection, set, path);
        }
        else inputs = _game.LoadMatch(path, startSetPath, ReadMapSource);

        return _game.Prepare(inputs, new()
        {
            Seed = 1, Authority = CommandAuthority.LocalSandbox, Fog = _matchFogMode,
            Vision = new(FogVisibilityHoldTicks: _fogHoldTicks),
            Seats = inputs.Map.Slots.Select((start, index) => Seat.Human((uint)index + 1, start)).ToArray()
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

    private string? LocalAiUnavailable(GameMap map, StartingSet set)
    {
        if (map.Slots.Count < 2) return "Для ИИ нужны хотя бы два старта.";
        try
        {
            // Skirmish grants every side the same set. Recheck the actual seats and alliances on launch.
            var result = _game.Prepare(BotInputs(map, set), new()
            {
                Seed = 1, Seats = [Seat.Human(1, map.Slots[0]), Seat.Bot(2, map.Slots[1])]
            });
            return result.Value is null ? ExplainLocalError(result.Diagnostics[0]) : null;
        }
        catch (Exception error) when (error is ContentException or IOException or ArgumentException or InvalidDataException)
        {
            return $"Не удалось загрузить профиль ИИ. {error.Message}";
        }
    }

    private static string ExplainLocalError(MatchDiagnostic error) => error.Code switch
    {
        "ai.engineer.missing" => $"В стартовом наборе нет нужного ИИ юнита «{error.UnitId}».",
        "ai.producer.missing" => $"Из этого набора ИИ не может получить производителя «{error.UnitId}».",
        "ai.route.invalid" => "Для морского профиля ИИ требуется открытая вода.",
        _ => error.Message
    };

    private PreparedMatch PrepareLocal(MatchSetupOptions options)
    {
        var (projection, path) = _setupMaps[options.Map];
        var set = _setupSets[options.Mode];
        bool hasBots = options.Seats.Any(s => s.Controller == SlotController.Ai);
        var inputs = hasBots ? BotInputs(projection.Map, set) : _game.FromCompiled(projection, set, path);
        var seats = options.Seats.Select((seat, index) =>
        {
            uint player = (uint)index + 1;
            if (seat.Controller == SlotController.None) return Seat.Closed(player);
            string start = inputs.Map.Slots[seat.Start];
            return seat.Controller == SlotController.Ai ? Seat.Bot(player, start, seat.Team) : Seat.Human(player, start, seat.Team);
        }).ToArray();
        var result = _game.Prepare(inputs, new()
        {
            Seed = 1, Seats = seats, TickRate = options.TickRate, SpeedPerTick = options.SpeedPerTick,
            Authority = hasBots ? CommandAuthority.Players : CommandAuthority.LocalSandbox,
            Fog = (FogMode)options.Fog, Vision = new(FogVisibilityHoldTicks: options.FogHoldTicks,
                ColoredRadar: options.ColoredRadar, RadarStyle: options.RadarStyle ?? ContactDisplayStyle.BuildingModels)
        });
        return result.Value ?? throw new InvalidDataException(ExplainLocalError(result.Diagnostics[0]));
    }
}
