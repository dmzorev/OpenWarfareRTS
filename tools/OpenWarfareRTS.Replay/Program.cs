using System.Text.Json;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Network;

try
{
    string? journal = null, mod = null, mapPath = null, setPath = null;
    foreach (string arg in args)
    {
        if (arg.StartsWith("--mod=", StringComparison.Ordinal) && mod is null) mod = arg[6..];
        else if (arg.StartsWith("--map=", StringComparison.Ordinal) && mapPath is null) mapPath = arg[6..];
        else if (arg.StartsWith("--start-set=", StringComparison.Ordinal) && setPath is null) setPath = arg[12..];
        else if (!arg.StartsWith("--", StringComparison.Ordinal) && journal is null) journal = arg;
        else throw new ArgumentException("Usage: tools/dev.sh replay journal [--mod=id|path] [--map=path] [--start-set=path]");
    }
    if (journal is null) throw new ArgumentException("Specify a .journal file to verify.");
    if (mod is not null && mod.StartsWith("res://", StringComparison.Ordinal))
        mod = Path.Combine("sandbox", mod[6..]);
    var manifest = GameContent.LoadManifest("sandbox/content", mod);
    var relative = mod != null && GameContent.LooksLikePath(mod)
        ? Path.GetRelativePath("sandbox/content", mod).Replace(Path.DirectorySeparatorChar, '/')
        : GameContent.ResolveManifest(ContentFiles.FromDirectory("sandbox/content"), mod);
    var game = GameBuilder.Standard(MatchDocument.GameId(relative, mod)).Build(manifest);
    var catalog = game.Catalog;
    ContentSource Read(string file) => Path.IsPathRooted(file)
        ? new(file, File.ReadAllText(file))
        : manifest.Files.Read(file.StartsWith("res://", StringComparison.Ordinal) ? file[6..] : file);
    CompiledMap LoadMap(string file)
    {
        var input = Read(file);
        return SceneMapBundle.IsPath(file) ? SceneMapBundle.Read(input).LoadMap(file, Read, catalog) : MapCompiler.Load(input, catalog);
    }
    using var history = File.OpenRead(journal);
    var report = StarJournal.Replay(history, info =>
    {
        var document = MatchDocument.ReadReplay(info, game.ContentFingerprint);
        var options = document.Options;
        var settings = manifest.Settings.Match;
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
        StartingSet? set = setPath is not null ? StartingSet.Load(Read(setPath)) : null;
        if (set is null && options.Mode.Length != 0)
        {
            set = settings.StartingSets.Select(m => m.Path).Prepend(settings.DefaultStartSet).Distinct(StringComparer.Ordinal)
                .Select(path => StartingSet.Load(Read(path)))
                .FirstOrDefault(candidate => candidate.Id == options.Mode &&
                    (options.StartingSetFingerprint is null || candidate.Fingerprint == options.StartingSetFingerprint));
            if (set is null) throw new InvalidDataException($"Starting set '{options.Mode}' with fingerprint {options.StartingSetFingerprint} is unavailable. Supply --start-set.");
        }
        return document.Bind(game, game.FromCompiled(map, set)).CreateWorld();
    });
    Console.WriteLine("OPENRTS_REPLAY:" + JsonSerializer.Serialize(report));
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or ContentException or JsonException or OpenWarfareRTS.Network.DesyncException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
