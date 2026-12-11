using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Authoring;

internal static class SceneMapFiles
{
    internal static void CheckSceneMapDependencies(SceneMapBundle bundle)
    {
        // The export command checks source hashes before Godot remaps the resources.
        bool packed = OS.HasFeature("template") || OS.HasFeature("openrts_scene_map_pack");
        foreach (var (path, sha) in bundle.Dependencies)
        {
            bool exists = global::Godot.FileAccess.FileExists(path);
            if (!exists && !(packed && ResourceLoader.Exists(path)))
                throw new IOException($"Scene-map {bundle.Scene} is missing dependency {path}.");
            if (!packed && !string.Equals(global::Godot.FileAccess.GetSha256(path), sha, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Scene-map is stale. Rebuild {bundle.Scene}. Changed: {path}.");
        }
    }

#if TOOLS
    internal static SortedDictionary<string, string> SceneDependencies(string scene)
    {
        var dependencies = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Visit(string path)
        {
            if (dependencies.ContainsKey(path)) return;
            if (dependencies.Count >= 4096 || !SceneMapBundle.ResourcePath(path, "") || !File.Exists(ProjectSettings.GlobalizePath(path)))
                throw new IOException($"Could not resolve scene dependency {path}.");
            dependencies.Add(path, global::Godot.FileAccess.GetSha256(path).ToUpperInvariant());
            foreach (string dep in ResourceLoader.GetDependencies(path))
            {
                var fields = dep.Split("::", StringSplitOptions.None);
                var uid = fields[0].StartsWith("uid://", StringComparison.Ordinal) ? ResourceUid.TextToId(fields[0]) : -1;
                Visit(uid >= 0 && ResourceUid.HasId(uid) ? ResourceUid.GetIdPath(uid) : fields[^1]);
            }
        }
        Visit(scene);
        return dependencies;
    }

    internal static void PublishBundle(OpenRtsMap root, string output, CompiledMap map,
        SortedDictionary<string, string> dependencies, CancellationToken stop)
    {
        var sourceScene = ResourceLoader.Load<PackedScene>(root.SceneFilePath, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
            ?? throw new IOException($"Cannot read saved scene {root.SceneFilePath}.");
        var instance = sourceScene.Instantiate();
        try
        {
            if (instance is not OpenRtsMap saved || saved.ContentManifest != root.ContentManifest ||
                MapSceneExtractor.Extract(saved).Write() != MapSceneExtractor.Extract(root).Write())
                throw new IOException("Saved scene differs from the edited map. Save its dependencies and build again.");
        }
        finally { instance.Free(); }

        var data = SceneMapBundle.DataName(map.DataFingerprint, map.ContentFingerprint);
        var bundle = new SceneMapBundle(1, root.SceneFilePath, root.ContentManifest, data, map.DataFingerprint, map.ContentFingerprint, dependencies);
        MapCompiler.Save(map, Path.Combine(Path.GetDirectoryName(output)!, data), stop);
        CheckSceneMapDependencies(bundle);
        SaveTextAtomically(bundle.Write(), output, stop);
    }

    internal static void SaveTextAtomically(string text, string path, CancellationToken stop)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text, new System.Text.UTF8Encoding(false));
            stop.ThrowIfCancellationRequested(); File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
#endif
}
