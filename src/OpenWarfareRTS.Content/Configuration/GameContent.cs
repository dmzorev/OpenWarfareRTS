namespace OpenWarfareRTS.Content;

/// <summary>Shared filesystem-host resolution for <c>--mod</c> IDs, defaults and explicit manifest paths.</summary>
public static class GameContent
{
    public const string ModsFileName = ModCatalog.FileName;

    /// <summary>IDs are bare names; explicit manifests carry a separator or a YAML extension.</summary>
    public static bool LooksLikePath(string value) =>
        value.Contains('/') || value.Contains('\\') ||
        value.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
        value.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Resolves an optional mod ID to a manifest relative to the content root.</summary>
    public static string ResolveManifest(ContentFiles files, string? mod)
    {
        if (mod is not null && LooksLikePath(mod)) return mod;
        var catalog = ModCatalog.Load(files);
        return catalog.Require(mod ?? catalog.Default).Manifest;
    }

    /// <summary>Loads a mod ID or an explicit manifest path from a filesystem content root.</summary>
    public static GameManifest LoadManifest(string contentRoot, string? mod)
    {
        var files = ContentFiles.FromDirectory(contentRoot);
        if (mod is not null && LooksLikePath(mod))
        {
            string root = Path.GetFullPath(contentRoot);
            string full = Path.GetFullPath(mod);
            string relative = Path.GetRelativePath(root, full);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return GameManifest.Load(files, relative.Replace('\\', '/'));
            return GameManifest.Load(full);
        }
        return GameManifest.Load(files, ResolveManifest(files, mod));
    }
}
