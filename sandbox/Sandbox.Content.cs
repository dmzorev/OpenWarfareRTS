using System;
using System.Linq;
using DeclarativeContent;
using OpenWarfareRTS.Godot;
using OpenWarfareRTS.Content;

public partial class Sandbox
{
    internal const string ContentRoot = "res://content/";

    private GameManifest _manifest = null!;
    private UnitCatalog _installedCatalog = null!;

    private static readonly GodotContent Content = new(ContentRoot);

    private static string ResolveManifestPath(ContentFiles files, string? mod)
    {
        if (mod is not null && GameContent.LooksLikePath(mod))
            return mod.StartsWith("res://", StringComparison.Ordinal) ? mod
                : mod.StartsWith("content/", StringComparison.Ordinal) ? "res://" + mod : mod;
        string manifest = GameContent.ResolveManifest(files, mod);
        return ContentRoot + manifest;
    }

    private static GameManifest LoadManifest(string path)
    {
        if (path.StartsWith(ContentRoot, StringComparison.Ordinal))
            return Content.LoadManifest(path);
        if (path.StartsWith("res://", StringComparison.Ordinal))
        {
            string root = path[..(path.LastIndexOf('/') + 1)];
            return new GodotContent(root).LoadManifest(path);
        }
        return GameManifest.Load(path);
    }

    private ContentSource ReadMapSource(string path)
    {
        if (!System.IO.Path.IsPathRooted(path) && !path.StartsWith("res://", StringComparison.Ordinal))
            return _manifest.Files.Read(path);
        return ReadFile(path);
    }

    private static ContentSource ReadFile(string path) => GodotContent.Read(path);
}
