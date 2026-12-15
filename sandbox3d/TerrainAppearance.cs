using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

[Tool, GlobalClass]
public partial class TerrainAppearance : Resource
{
    [Export] public ShaderMaterial? Material { get; set; }
    [Export] public string[] Rock { get; set; } = [];
    [Export] public string[] Scree { get; set; } = [];
    [Export] public string[] CompactedGround { get; set; } = [];
    [Export] public string[] WornGround { get; set; } = [];

    [Export] public bool RockyCliffs { get; set; }
    [Export] public int RockSeed { get; set; }
    [Export(PropertyHint.Range, "0,1,0.01")] public float Weathering { get; set; }
    [Export(PropertyHint.Range, "0,32")] public int ScreeDensity { get; set; }
    [Export(PropertyHint.Range, "0.5,1.5,0.05")] public float ScreeScale { get; set; } = 1;

    internal ShaderMaterial Bind(GameMap map)
    {
        var material = (ShaderMaterial)(Material ?? throw new InvalidDataException("Terrain appearance needs a material.")).Duplicate();
        if (RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility") BindLayers(material);
        var grid = map.Grid;
        var rock = Rock.ToHashSet(StringComparer.Ordinal);
        var scree = Scree.ToHashSet(StringComparer.Ordinal);
        var compacted = CompactedGround.ToHashSet(StringComparer.Ordinal);
        var worn = WornGround.ToHashSet(StringComparer.Ordinal);
        var control = new byte[grid.CellCount * 4];
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                string visual = map.VisualAt(x, y);
                int offset = (y * grid.Width + x) * 4;
                control[offset] = rock.Contains(visual) ? (byte)255 : (byte)0;
                control[offset + 1] = scree.Contains(visual) ? (byte)255 : (byte)0;
                control[offset + 2] = compacted.Contains(visual) ? (byte)255 : worn.Contains(visual) ? (byte)76 : (byte)0;
                control[offset + 3] = RockyCliffs && grid.IsCliff(y * grid.Width + x) ? (byte)255 : (byte)0;
            }
        using var image = Image.CreateFromData(grid.Width, grid.Height, false, Image.Format.Rgba8, control);
        material.SetShaderParameter("paint", ImageTexture.CreateFromImage(image));
        float cellSize = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        material.SetShaderParameter("map_size", new Vector2(grid.Width, grid.Height) * cellSize);
        if (map.TerrainIds.Contains("water")) BindWater(map, material);
        return material;
    }

    private static void BindLayers(ShaderMaterial material)
    {
        Image Layer(string name) =>
            (material.GetShaderParameter(name).AsGodotObject() as Texture2D)?.GetImage()
            ?? throw new InvalidDataException($"Missing terrain layer {name}.");
        using var soil = Layer("soil");
        using var stone = Layer("stone");
        using var cap = Layer("rock_cap");
        using var gravel = Layer("gravel");
        var layers = new Texture2DArray();
        if (layers.CreateFromImages([soil, stone, cap, gravel]) != Error.Ok)
        {
            layers.Dispose();
            throw new InvalidDataException("Terrain layers need matching dimensions, format and mipmaps.");
        }
        material.SetShaderParameter("surface_layers", layers);
    }

    private static void BindWater(GameMap map, ShaderMaterial material)
    {
        // Distance in cells, capped at six. Keep open map edges deep so the
        // channel continues into the non-playable scenery at both ends.
        int width = map.Grid.Width, height = map.Grid.Height;
        var depth = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (map.TerrainAt(x, y) == "water") depth[y * width + x] = 255;
        for (int i = 0; i < depth.Length; i++)
        {
            if (i >= width) Relax(i, i - width);
            if (i % width > 0) Relax(i, i - 1);
        }
        for (int i = depth.Length - 1; i >= 0; i--)
        {
            if (i + width < depth.Length) Relax(i, i + width);
            if (i % width < width - 1) Relax(i, i + 1);
        }
        using var image = Image.CreateFromData(width, height, false, Image.Format.R8, depth);
        material.SetShaderParameter("river_depth", ImageTexture.CreateFromImage(image));
        material.SetShaderParameter("has_water", true);

        void Relax(int i, int neighbor) => depth[i] = (byte)Math.Min(depth[i], depth[neighbor] + 43);
    }
}
