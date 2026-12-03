using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Godot.Authoring;

public partial class Sandbox
{
    private string _activeManifestPath = "";
    private readonly Dictionary<GameMap, SceneMapBundle> _sceneMaps = new();

    private GameMap LoadSceneMap(string path, UnitCatalog catalog, LocalMapPlaytest? playtest = null)
    {
        var bundle = SceneMapBundle.Read(ReadMapSource(path));
        if (_activeManifestPath != bundle.Mod &&
            Path.GetFullPath(ProjectSettings.GlobalizePath(_activeManifestPath)) != Path.GetFullPath(ProjectSettings.GlobalizePath(bundle.Mod)))
            throw new InvalidDataException($"Scene-map requires mod {bundle.Mod}: {path}.");
        CheckSceneMapDependencies(bundle);
        var compiled = bundle.LoadMap(path, ReadMapSource, catalog);
        playtest?.CheckMap(compiled);
        var map = compiled.Map;
        _sceneMaps.Add(map, bundle);
        return map;
    }

    private void CheckInstalledSceneMaps(UnitCatalog catalog)
    {
        var settings = _manifest.Settings.Match;
        foreach (string path in settings.Maps.Select(choice => choice.Path).Append(settings.DefaultMap).Distinct(StringComparer.Ordinal))
        {
            bool bundle = SceneMapBundle.IsPath(path);
            string suffix = bundle ? SceneMapBundle.Suffix : ".ortmap.json";
            if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            string resource = path.StartsWith("res://", StringComparison.Ordinal) ? path : ContentRoot + path;
            if (!resource.StartsWith("res://content/", StringComparison.Ordinal) || !SceneMapBundle.ResourcePath(resource, suffix))
                throw new InvalidDataException($"Install the map under res://content/ before export: {path}.");
            var map = bundle ? LoadSceneMap(path, catalog) : MapCompiler.Read(ReadMapSource(path), catalog).Map;
            if (!map.IsSkirmish) throw new InvalidDataException($"Match.Maps accepts skirmish maps. Launch the fixed fixture directly: {path}.");
            if (bundle)
            {
                InstantiateMapScene(map)!.Free();
                GD.Print("OPENRTS_SCENEMAP_CHECK:" + path);
            }
            else
            {
                CheckMapTerrainTextures(map);
                GD.Print("OPENRTS_COMPILED_MAP_CHECK:" + path);
            }
        }
    }

    internal static void CheckSceneMapDependencies(SceneMapBundle bundle)
    {
        // The export command checks source hashes before Godot remaps the resources.
        bool packed = OS.HasFeature("template") || OS.HasFeature("openrts_scene_map_pack");
        foreach (var (path, sha) in bundle.Dependencies)
        {
            bool exists = Godot.FileAccess.FileExists(path);
            if (!exists && !(packed && ResourceLoader.Exists(path)))
                throw new IOException($"Scene-map {bundle.Scene} is missing dependency {path}.");
            if (!packed && !string.Equals(Godot.FileAccess.GetSha256(path), sha, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Scene-map is stale. Rebuild {bundle.Scene}. Changed: {path}.");
        }
    }

    private void CheckMapTerrainTextures(GameMap map, OpenRtsMap? root = null)
    {
        foreach (string variant in map.Decorations.Select(item => item.Variant).Distinct(StringComparer.Ordinal))
            TerrainDecorationView.CheckArtwork(variant, _manifest.Settings.Presentation.Camera);
        if (root?.DrawCompiledTerrain == false && !map.Grid.HasSurface) return;
        foreach (string id in map.VisualIds)
            if ((root is null || !root.VisualTextures.TryGetValue(id, out var texture) || texture is null) &&
                !ResourceLoader.Exists("res://resources/terrain/" + id + ".tres", "Texture2D"))
                throw new IOException($"Map {map.Id} is missing terrain texture {id}.");
    }

    private OpenRtsMap? InstantiateMapScene(GameMap? map)
    {
        if (map is null || !_sceneMaps.TryGetValue(map, out var bundle)) return null;
        CheckSceneMapDependencies(bundle);
        var packed = ResourceLoader.Load<PackedScene>(bundle.Scene, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
            ?? throw new IOException($"Scene-map entry is missing: {bundle.Scene}.");
        var entry = packed.Instantiate();
        try
        {
            if (entry is not OpenRtsMap root || root.MapId != map.Id || root.ContentManifest != bundle.Mod)
                throw new IOException($"Scene-map entry does not match {map.Id}: {bundle.Scene}.");
            CheckMapTerrainTextures(map, root);
            return root;
        }
        catch { entry.Free(); throw; }
    }
}
