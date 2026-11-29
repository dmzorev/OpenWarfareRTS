using System;
using System.Linq;
using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Content;

public partial class Sandbox
{
    internal const string ContentRoot = "res://content/";

    private GameManifest _manifest = null!;
    private UnitCatalog _installedCatalog = null!;

    private static ContentFiles ContentFilesAt(string root)
    {
        if (!root.EndsWith("/", StringComparison.Ordinal)) root += "/";
        return new ContentFiles(file =>
        {
            using var resource = Godot.FileAccess.Open(root + file, Godot.FileAccess.ModeFlags.Read)
                ?? throw new System.IO.IOException($"Не удалось открыть {root + file}: {Godot.FileAccess.GetOpenError()}.");
            return resource.GetAsText();
        }, directory =>
        {
            using var dir = DirAccess.Open(root + directory);
            return dir is null ? null : dir.GetDirectories().Concat(dir.GetFiles())
                .Where(entry => !dir.IsLink(entry))
                .Select(entry => directory.Length == 0 ? entry : directory + "/" + entry).ToArray();
        });
    }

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
            return GameManifest.Load(ContentFilesAt(ContentRoot), path[ContentRoot.Length..]);
        if (path.StartsWith("res://", StringComparison.Ordinal))
        {
            string root = path[..(path.LastIndexOf('/') + 1)];
            return GameManifest.Load(ContentFilesAt(root), path[(path.LastIndexOf('/') + 1)..]);
        }
        return GameManifest.Load(path);
    }

    private ContentSource ReadMapSource(string path)
    {
        if (!System.IO.Path.IsPathRooted(path) && !path.StartsWith("res://", StringComparison.Ordinal))
            return _manifest.Files.Read(path);
        return ReadFile(path);
    }

    private static ContentSource ReadFile(string path)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read)
            ?? throw new System.IO.IOException($"Не удалось открыть {path}: {Godot.FileAccess.GetOpenError()}.");
        return new(path, file.GetAsText());
    }
}
