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
    ContentSource Read(string file) => Path.IsPathRooted(file)
        ? new(file, File.ReadAllText(file))
        : manifest.Files.Read(file.StartsWith("res://", StringComparison.Ordinal) ? file[6..] : file);
    using var history = File.OpenRead(journal);
    var report = MatchReplay.Replay(history, game, Read, mapPath, setPath);
    Console.WriteLine("OPENRTS_REPLAY:" + JsonSerializer.Serialize(report));
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or ContentException or JsonException or OpenWarfareRTS.Network.DesyncException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
