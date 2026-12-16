using ResourceFile = Godot.FileAccess;
using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Godot;

/// <summary>Godot resource provider. Resolve files and markers on the scene thread before starting a session.</summary>
public sealed class GodotContent
{
    private readonly string _root;
    public ContentFiles Files { get; }

    public GodotContent(string root = "res://content/")
    {
        _root = root.EndsWith("/", StringComparison.Ordinal) ? root : root + "/";
        if (!SceneMapBundle.ResourcePath(_root + "game.yaml", ".yaml"))
            throw new ArgumentException("Expected a project resource directory.", nameof(root));
        Files = new(path => Read(_root + path).Text, directory =>
        {
            using var dir = DirAccess.Open(_root + directory);
            return dir?.GetDirectories().Concat(dir.GetFiles()).Where(entry => !dir.IsLink(entry))
                .Select(entry => directory.Length == 0 ? entry : directory + "/" + entry).ToArray();
        });
    }

    public static ContentSource Read(string path)
    {
        using var file = ResourceFile.Open(path, ResourceFile.ModeFlags.Read)
            ?? throw new IOException($"Cannot open {path} ({ResourceFile.GetOpenError()}).");
        return new(path, file.GetAsText());
    }

    public GameManifest LoadManifest(string path = "game.yaml")
    {
        string resource = path.StartsWith("res://", StringComparison.Ordinal) ? path : _root + path;
        if (!resource.StartsWith(_root, StringComparison.Ordinal) || !(SceneMapBundle.ResourcePath(resource, ".yaml") || SceneMapBundle.ResourcePath(resource, ".yml")))
            throw new ArgumentException($"Expected a manifest under {_root}: {path}.", nameof(path));
        return GameManifest.Load(Files, resource[_root.Length..]);
    }

    /// <summary>Keep paths under the manifest root relative, even when a scene uses res:// paths.</summary>
    public MatchInputs LoadMatch(GameDefinition game, CompiledMap projection, string mapPath, string? startSetPath = null)
    {
        var path = mapPath.StartsWith(_root, StringComparison.Ordinal) ? mapPath[_root.Length..]
            : mapPath.StartsWith("res://", StringComparison.Ordinal) ? mapPath[6..] : mapPath;
        return game.LoadCompiledMatch(projection, path, startSetPath);
    }
}
