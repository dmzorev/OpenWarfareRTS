using Godot;

/// <summary>Reusable presentation defaults. Spatial data belongs to the map.</summary>
[Tool, GlobalClass]
public partial class ClimateProfile : Resource
{
    [Export] public TerrainAppearance? Appearance { get; set; }
    [Export] public TerrainNature? Nature { get; set; }
    [Export(PropertyHint.Range, "0,1,0.01")] public float BaseMoisture { get; set; } = .52f;
    [Export] public int MoistureSeed { get; set; } = 1;
    [Export(PropertyHint.Range, "0,1,0.05")] public float ErosionStrength { get; set; }
    [Export(PropertyHint.Range, "0,1,0.05")] public float TerrainOcclusion { get; set; }
    /// <summary>DirectionalLight3D with a WorldEnvironment child, instantiated per preview or match.</summary>
    [Export] public PackedScene? Lighting { get; set; }
    [Export] public bool ShadowsInCompatibility { get; set; }
}
