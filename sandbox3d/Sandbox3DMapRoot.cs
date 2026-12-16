using Godot;
using OpenWarfareRTS.Godot.Authoring;

[Tool, GlobalClass]
public partial class Sandbox3DMapRoot : OpenRtsMap
{
    [Export] public ClimateProfile? Climate { get; set; }
    [Export] public TerrainRoads? Roads { get; set; }
    [Export] public TerrainRegions? Regions { get; set; }
    /// <summary>Width of the detailed non-playable scenery, in cells. Zero disables it.</summary>
    [Export(PropertyHint.Range, "0,24,1")] public int BackdropWidth { get; set; }
    [Export] public Godot.Collections.Array<Rect2> Groves { get; set; } = [];
    [Export] public Godot.Collections.Array<Rect2I> NatureExclusions { get; set; } = [];
    [Export] public Marker3D? OpeningFocus { get; set; }
    [Export] public bool ShowMatchSetup { get; set; }
    [Export] public OpenRtsMapStart? OpponentStart { get; set; }
    [Export] public Marker3D? OpponentRally { get; set; }

    [ExportGroup("Climate Overrides")]
    [Export] public TerrainAppearance? Appearance { get; set; }
    [Export] public TerrainNature? Nature { get; set; }
    [Export] public bool DisableNature { get; set; }
    [Export] public bool DisableMoisture { get; set; }
    /// <summary>Negative inherits the profile. Zero explicitly disables erosion.</summary>
    [Export(PropertyHint.Range, "-1,1,0.05")] public float ErosionStrength { get; set; } = -1;
    /// <summary>Negative inherits the profile. Zero keeps only basic contact shadows.</summary>
    [Export(PropertyHint.Range, "-1,1,0.05")] public float TerrainOcclusion { get; set; } = -1;
    [Export] public PackedScene? Lighting { get; set; }
    [ExportGroup("Custom Scene Light")]
    [Export] public DirectionalLight3D? Sun { get; set; }
    [Export] public bool ShadowsInCompatibility { get; set; } = true;

    internal TerrainAppearance? SurfaceStyle => Appearance ?? Climate?.Appearance;
    internal TerrainNature? Vegetation => DisableNature ? null : Nature ?? Climate?.Nature;
    internal float Erosion => Math.Clamp(ErosionStrength < 0 ? Climate?.ErosionStrength ?? 0 : ErosionStrength, 0, 1);
    internal float Occlusion => Math.Clamp(TerrainOcclusion < 0 ? Climate?.TerrainOcclusion ?? 0 : TerrainOcclusion, 0, 1);
    internal bool HasMoisture => !DisableMoisture && (Regions != null || Climate != null);
    internal int MoistureSeed => Regions is { Seed: >= 0 } local ? local.Seed : Climate?.MoistureSeed ?? 1;
    internal float Moisture => Regions is { BaseMoisture: >= 0 } local ? local.BaseMoisture : Climate?.BaseMoisture ?? .52f;

    // The preview owns its lights, so refreshing or closing it also removes them.
    // At runtime install them on the map before the host checks for default lights.
    internal DirectionalLight3D? CreateLight(Node parent)
    {
        if (Sun != null || (Lighting ?? Climate?.Lighting) is not { } lighting) return Sun;
        var instance = lighting.Instantiate();
        if (instance is not DirectionalLight3D light || !light.GetChildren().OfType<WorldEnvironment>().Any(e => e.Environment != null))
        {
            instance.Free();
            throw new InvalidDataException("Climate lighting needs a DirectionalLight3D root with a WorldEnvironment child.");
        }
        parent.AddChild(light);
        return light;
    }

    internal bool DisableSunShadows => !Engine.IsEditorHint() &&
        !(Climate?.ShadowsInCompatibility ?? ShadowsInCompatibility) &&
        RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility";

    public override void _Ready()
    {
        base._Ready();
        if (Sun is { } sun && DisableSunShadows) sun.ShadowEnabled = false;
    }
}
