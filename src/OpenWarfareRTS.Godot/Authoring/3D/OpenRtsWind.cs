using Godot;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Godot.Authoring;

/// <summary>One wind field for a map's vegetation, ground cover and decorative perimeter.</summary>
[Tool, GlobalClass]
public partial class OpenRtsWind : Resource
{
    /// <summary>Direction of travel in map X and Z. A zero vector gives calm weather.</summary>
    [Export] public Vector2 Direction { get; set; } = new(1, .35f);
    [Export(PropertyHint.Range, "0,2,0.05")] public float Strength { get; set; } = 1;
    /// <summary>Speed of gust fronts in map cells per second.</summary>
    [Export(PropertyHint.Range, "0,12,0.1")] public float GustSpeed { get; set; } = 5;
    [Export(PropertyHint.Range, "0,2,0.05")] public float GrassSway { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float ShrubSway { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float CrownSway { get; set; } = 1;

    internal void Bind(ShaderMaterial material, int cellSize)
    {
        var axis = Direction.Normalized();
        var field = new Vector4(axis.X, axis.Y, WorldPosition.UnitsPerCell / (float)cellSize,
            axis.IsZeroApprox() ? 0 : Strength);
        material.SetShaderParameter("wind_field", field);
        material.SetShaderParameter("wind_speed", GustSpeed);
        material.SetShaderParameter("wind_sway", new Vector3(GrassSway, ShrubSway, CrownSway));
    }
}
