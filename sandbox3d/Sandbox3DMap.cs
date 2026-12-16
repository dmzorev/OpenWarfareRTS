using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Godot.Authoring;
using OpenWarfareRTS.Godot.Rendering;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Godot;

internal static class Sandbox3DMap
{
    public const string ManifestPath = "res://game.yaml";

    private static readonly GodotContent Content = new("res://");
    public static ContentSource Read(string path) => GodotContent.Read(path);
    public static GameManifest LoadManifest(string path) => Content.LoadManifest(path);

    public static GameDefinition BuildGame(GameManifest manifest) => GameBuilder.Standard("sandbox3d").Build(manifest);

    public static BaseMatchScenario LoadScenario(GameDefinition game, CompiledMap projection,
        string path, OpenRtsMap root, bool withBot)
    {
        var inputs = Content.LoadMatch(game, projection, path);
        if (withBot)
        {
            var scene = root as Sandbox3DMapRoot;
            inputs = inputs.WithOpponent(scene?.OpponentStart?.StartId, scene?.OpponentRally);
        }
        return new(game, inputs, withBot);
    }

    public static TerrainSurface CreateTerrain(GameMap map, OpenRtsMap root, MeshInstance3D ground,
        out ShaderMaterial? grass, out Vector3[] perimeter, TerrainClearings? clearings = null)
    {
        grass = null;
        perimeter = [];
        if (root is Sandbox3DMapRoot { SurfaceStyle: { } appearance } scene)
        {
            var sun = scene.CreateLight(ground);
            float occlusion = scene.Occlusion;
            var contact = new TerrainRockContact(map.Grid, occlusion);
            // The deck is a separate mesh. Build the continuous riverbed and its rock faces below it.
            var floor = map.WaterBridgeFloor ?? map.Grid;
            bool cliffs = root.DrawCompiledTerrain && appearance.RockyCliffs;
            var horizon = cliffs && occlusion > 0 ? new TerrainHorizon(floor) : null;
            var rocks = new TerrainRocks(floor, appearance, contact, horizon);
            var terrain = new TerrainSurface(floor, closeHeightGaps: root.DrawCompiledTerrain,
                buildCliff: cliffs ? rocks.BuildCliff : null);
            var material = appearance.Bind(map);
            if (cliffs) rocks.BindRelief(material, sun?.Transform.Basis.Z ?? Vector3.Up);
            for (int i = 0; i < terrain.Mesh.GetSurfaceCount(); i++)
                terrain.Mesh.SurfaceSetMaterial(i, material);
            var roads = root.DrawCompiledTerrain ? scene.Roads?.Bake(map.Grid) : null;
            roads?.Bind(material);
            var erosion = root.DrawCompiledTerrain && scene.Erosion > 0
                ? new TerrainErosion(map, appearance.RockSeed, scene.Erosion) : null;
            erosion?.Bind(material);
            var moisture = root.DrawCompiledTerrain && scene.HasMoisture
                ? TerrainRegions.Bake(floor, erosion, sun, scene.Moisture, scene.MoistureSeed, scene.Regions) : null;
            moisture?.Bind(material, scene.Regions?.PreviewMoisture == true);
            if (root.DrawCompiledTerrain) rocks.AddScree(map, material, ground, roads);
            var backdrop = root.DrawCompiledTerrain && appearance.RockyCliffs && scene.BackdropWidth > 0
                ? new TerrainBackdrop(map.Grid, rocks, appearance.RockSeed, scene.BackdropWidth,
                    map.Catalog.Locomotion!.Terrains.ToList().IndexOf("water")) : null;
            backdrop?.Build(ground, material, scene.Vegetation, moisture);
            if (backdrop != null) perimeter = backdrop.Perimeter();
            if (root.DrawCompiledTerrain && scene.Vegetation is { } nature)
                grass = nature.Build(map, appearance, scene.NatureExclusions, scene.Groves, ground, material, contact,
                    roads, clearings, backdrop, erosion, moisture);
            contact.Bind(material);
            if (horizon != null)
            {
                bool fallback = sun != null && (!sun.ShadowEnabled || scene.DisableSunShadows);
                var strength = new Vector2(occlusion, fallback ? 1 : 0);
                material.SetShaderParameter("terrain_occlusion", strength);
                grass?.SetShaderParameter("terrain_occlusion", strength);
                grass?.SetShaderParameter("rock_heights", material.GetShaderParameter("rock_heights"));
            }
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
        {
            if (root is Sandbox3DMapRoot scene) scene.Sun ??= scene.CreateLight(scene);
            return root;
        }
        instance.Free();
        throw new InvalidDataException($"Map scene {bundle.Scene} does not match {map.Id}.");
    }
}
