using System.Text.Json;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Network;

namespace OpenWarfareRTS.Game.Networking;

/// <summary>Replay using the installed game and its explicitly registered modules. No code is loaded from a journal.</summary>
public static class MatchReplay
{
    /// <summary>Record commands stamped for player one on a local map with 2, 4 or 8 seats.</summary>
    public static SimulationReport Record(string path, PreparedMatch match, long ticks, IEnumerable<WorldCommand> commands,
        Action<SimulationWorld>? observeTick = null, CancellationToken stop = default)
    {
        var recipe = match.Recipe;
        var map = match.Placement.Map;
        var starts = map.Slots.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        var seats = recipe.Seats.Select(s => new MatchSeat(MatchDocument.Controller(s),
            s.StartId is { } start ? starts[start] : 0, s.Team, FactionId: s.Faction?.Id)).ToArray();
        var options = new MatchSetupOptions(recipe.MapId, recipe.StartSetId ?? "", (int)recipe.Fog,
            1, recipe.TickRate, seats, Local: true);
        var document = new MatchDocument(options, recipe);
        using var recorder = new LocalReplayRecorder(path, document.Describe(), document.Write(),
            seats.Select(s => s.Controller).ToArray());
        match.RunHeadless(ticks, commands, observeTick: world =>
        {
            recorder.ObserveTick(world);
            observeTick?.Invoke(world);
        }, validateTurn: recorder.ValidateTurn, stop: stop);
        return recorder.Complete();
    }

    /// <summary>Resolve explicit files or find installed content by recorded identity, including legacy lobby journals.</summary>
    public static SimulationReport Replay(Stream history, GameDefinition game, Func<string, ContentSource> read,
        string? mapPath = null, string? setPath = null, CancellationToken stop = default)
    {
        CompiledMap LoadMap(string file)
        {
            var input = read(file);
            return SceneMapBundle.IsPath(file) ? SceneMapBundle.Read(input).LoadMap(file, read, game.Catalog) : MapCompiler.Load(input, game.Catalog);
        }
        return StarJournal.Replay(history, info =>
        {
            var document = MatchDocument.ReadReplay(info, game.ContentFingerprint);
            var options = document.Options;
            var settings = game.Match;
            CompiledMap? map = mapPath is null ? null : LoadMap(mapPath);
            if (map is null)
            {
                foreach (string candidate in settings.Maps.Select(m => m.Path).Prepend(settings.DefaultMap).Distinct(StringComparer.Ordinal))
                {
                    CompiledMap installed;
                    try { installed = LoadMap(candidate); }
                    catch (Exception e) when (e is IOException or InvalidDataException or ContentException or JsonException) { continue; }
                    if (installed.Map.Id != options.Map || options.MapFingerprint is not null && installed.GameplayFingerprint != options.MapFingerprint) continue;
                    map = installed;
                    break;
                }
            }
            if (map is null) throw new InvalidDataException($"Map '{options.Map}' with gameplay fingerprint {options.MapFingerprint} is unavailable. Supply --map.");
            StartingSet? set = setPath is not null ? StartingSet.Load(read(setPath)) : null;
            if (set is null && options.Mode.Length != 0)
            {
                set = settings.StartingSets.Select(m => m.Path).Prepend(settings.DefaultStartSet).Distinct(StringComparer.Ordinal)
                    .Select(path => StartingSet.Load(read(path)))
                    .FirstOrDefault(candidate => candidate.Id == options.Mode &&
                        (options.StartingSetFingerprint is null || candidate.Fingerprint == options.StartingSetFingerprint));
                if (set is null) throw new InvalidDataException($"Starting set '{options.Mode}' with fingerprint {options.StartingSetFingerprint} is unavailable. Supply --start-set.");
            }
            return document.Bind(game, game.FromCompiled(map, set)).CreateWorld();
        }, stop);
    }
}
