using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Godot.Authoring;
using OpenWarfareRTS.Godot.Rendering;
using OpenWarfareRTS.Samples;

internal static class Sandbox3DMap
{
    public const string ManifestPath = "res://game.yaml";

    public static ContentSource Read(string path)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        if (file is null) throw new IOException($"Cannot open {path}: {Godot.FileAccess.GetOpenError()}");
        return new(path, file.GetAsText());
    }

    public static GameManifest LoadManifest(string path)
    {
        if (!SceneMapBundle.ResourcePath(path, ".yaml"))
            throw new ArgumentException($"Expected a project game manifest: {path}.");
        var files = new ContentFiles(name => Read("res://" + name).Text, name =>
        {
            string directory = "res://" + name;
            if (!DirAccess.DirExistsAbsolute(directory)) return null;
            return DirAccess.GetFilesAt(directory).Concat(DirAccess.GetDirectoriesAt(directory))
                .Select(entry => name + "/" + entry).ToArray();
        });
        return GameManifest.Load(files, path[6..]);
    }

    public static MapMatch Prepare(GameMap map, GameManifest manifest) =>
        MapScenario.PrepareDefault(map, manifest.Files.Read, null, manifest.Settings.Match.DefaultStartSet);

    public static TerrainSurface CreateTerrain(GameMap map, OpenRtsMap root, MeshInstance3D ground,
        out ShaderMaterial? grass)
    {
        grass = null;
        if (root is Sandbox3DMapRoot { Appearance: { } appearance } scene)
        {
            var contact = new TerrainRockContact(map.Grid);
            var rocks = new TerrainRocks(map.Grid, appearance, contact);
            var terrain = new TerrainSurface(map.Grid, closeHeightGaps: root.DrawCompiledTerrain,
                buildCliff: root.DrawCompiledTerrain && appearance.RockyCliffs ? rocks.BuildCliff : null);
            var material = appearance.Bind(map);
            if (root.DrawCompiledTerrain && appearance.RockyCliffs) rocks.BindRelief(material);
            for (int i = 0; i < terrain.Mesh.GetSurfaceCount(); i++)
                terrain.Mesh.SurfaceSetMaterial(i, material);
            if (root.DrawCompiledTerrain) rocks.AddScree(map, material, ground);
            if (root.DrawCompiledTerrain && scene.Nature is { } nature)
                grass = nature.Build(map, appearance, scene.NatureExclusions, ground, material, contact);
            contact.Bind(material);
            return terrain;
        }

        Texture2D? Texture(string? id) => id is not null && root.VisualTextures.TryGetValue(id, out var texture) ? texture : null;
        var surface = new TerrainSurface(map.Grid, (x, y) => Texture(map.VisualAt(x, y)), Texture("cliff"),
            (x, y) => Texture(map.UpperVisualAt(x, y)));
        for (int i = 0; i < surface.Mesh.GetSurfaceCount(); i++)
            surface.Mesh.SurfaceSetMaterial(i, new StandardMaterial3D
            {
                AlbedoTexture = (surface.Mesh.SurfaceGetMaterial(i) as StandardMaterial3D)?.AlbedoTexture,
                VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled, Roughness = 1
            });
        return surface;
    }

    public static OpenRtsMap Instantiate(SceneMapBundle bundle, GameMap map)
    {
        SceneMapFiles.CheckSceneMapDependencies(bundle);
        var packed = ResourceLoader.Load<PackedScene>(bundle.Scene, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
            ?? throw new IOException($"Cannot load map scene {bundle.Scene}.");
        var instance = packed.Instantiate();
        if (instance is OpenRtsMap root && root.MapId == map.Id && root.ContentManifest == bundle.Mod)
            return root;
        instance.Free();
        throw new InvalidDataException($"Map scene {bundle.Scene} does not match {map.Id}.");
    }
}
