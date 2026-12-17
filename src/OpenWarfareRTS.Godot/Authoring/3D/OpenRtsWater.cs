using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Rendering;

namespace OpenWarfareRTS.Godot.Authoring;

/// <summary>Visual style for a water surface painted on the terrain. All widths are in cells.</summary>
[Tool, GlobalClass]
public partial class OpenRtsWater : Resource
{
    [Export] public Color Deep { get; set; } = new("20516a");
    [Export] public Color Shallow { get; set; } = new("559280");
    [Export] public Color Sand { get; set; } = new("bd9f77");
    [Export(PropertyHint.Range, "1,11,0.1")] public float ShallowWidth { get; set; } = 6;
    [Export(PropertyHint.Range, "0,3,0.05")] public float BeachWidth { get; set; } = 1.7f;
    /// <summary>Current in cells per second along X and Z. Zero gives still water.</summary>
    [Export] public Vector2 Current { get; set; } = new(0, .35f);
    [Export(PropertyHint.Range, "0,2,0.05")] public float RippleStrength { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float FoamStrength { get; set; } = 1;
    [Export(PropertyHint.Range, "0,1,0.05")] public float ReflectionStrength { get; set; }
    [Export(PropertyHint.Range, "0,1,0.01")] public float ReflectionDistortion { get; set; } = .35f;
    [Export] public float WaterLevel { get; set; }
    [Export] public bool PreviewShore { get; set; }

    [ExportGroup("Riverbed")]
    [Export(PropertyHint.Range, "0,1,0.05")] public float BedVisibility { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float SandbarStrength { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float SiltStrength { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float BedStoneDensity { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float BedPlantDensity { get; set; } = 1;
    [Export] public Color Silt { get; set; } = new("746348");
    [Export] public Color Pondweed { get; set; } = new("557b36");
    [Export] public int BedSeed { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float CausticStrength { get; set; }
    [Export(PropertyHint.Range, "0.3,3,0.05")] public float CausticSpacing { get; set; } = 1;
    [Export(PropertyHint.Range, "0,2,0.05")] public float CausticSpeed { get; set; } = 1;

    [ExportGroup("Shore Plants")]
    [Export(PropertyHint.Range, "0,2,0.05")] public float ReedSway { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float LilyMotion { get; set; }
    [Export(PropertyHint.Range, "0,2,0.05")] public float WakeResponse { get; set; }

    internal static ShoreField? Bind(GameMap map, ShaderMaterial material, OpenRtsWater? style)
    {
        if (!map.TerrainIds.Contains("water")) return null;
        if (style != null) return style.Apply(map, material);
        using var defaults = new OpenRtsWater();
        return defaults.Apply(map, material);
    }

    private ShoreField Apply(GameMap map, ShaderMaterial material)
    {
        var floor = map.WaterBridgeFloor ?? map.Grid;
        int water = map.Catalog.Locomotion!.Terrains.IndexOf("water");
        var shore = new ShoreField(floor, water, new(Current.X, Current.Y), WaterLevel);
        using var field = Image.CreateFromData(floor.Width, floor.Height, false, Image.Format.Rgba8, shore.Pixels);
        material.SetShaderParameter("shore_field", ImageTexture.CreateFromImage(field));
        material.SetShaderParameter("has_water", true);
        material.SetShaderParameter("water_deep", Deep);
        material.SetShaderParameter("water_shallow", Shallow);
        material.SetShaderParameter("bank_sand", Sand);
        material.SetShaderParameter("water_widths", new Vector2(ShallowWidth, BeachWidth));
        material.SetShaderParameter("water_motion", new Vector3(Current.Length(), RippleStrength, FoamStrength));
        material.SetShaderParameter("water_level", WaterLevel);
        material.SetShaderParameter("water_cell", floor.CellSize / (float)WorldPosition.UnitsPerCell);
        material.SetShaderParameter("preview_shore", Engine.IsEditorHint() && PreviewShore);
        material.SetShaderParameter("bed_visibility", BedVisibility);
        material.SetShaderParameter("bed_caustics", new Vector3(CausticStrength, CausticSpacing, CausticSpeed));
        if (BedVisibility > 0)
        {
            using var pattern = Image.CreateFromData(RiverbedPattern.Size, RiverbedPattern.Size, false,
                Image.Format.Rgba8, RiverbedPattern.Bake(BedSeed));
            pattern.GenerateMipmaps();
            material.SetShaderParameter("bed_pattern", ImageTexture.CreateFromImage(pattern));
            material.SetShaderParameter("bed_scale", 1f / RiverbedPattern.Cells);
            material.SetShaderParameter("bed_layers", new Vector4(SandbarStrength, SiltStrength, BedStoneDensity, BedPlantDensity));
            material.SetShaderParameter("bed_silt", Silt);
            material.SetShaderParameter("bed_weed", Pondweed);
            var axis = Current.IsZeroApprox() ? Vector2.Down : Current.Normalized();
            material.SetShaderParameter("bed_axis", axis);
        }
        return shore;
    }
}
