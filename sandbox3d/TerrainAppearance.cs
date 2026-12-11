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

    internal ShaderMaterial Bind(GameMap map)
    {
        var material = (ShaderMaterial)(Material ?? throw new InvalidDataException("Terrain appearance needs a material.")).Duplicate();
        var grid = map.Grid;
        var rock = Rock.ToHashSet(StringComparer.Ordinal);
        var scree = Scree.ToHashSet(StringComparer.Ordinal);
        var compacted = CompactedGround.ToHashSet(StringComparer.Ordinal);
        var control = new byte[grid.CellCount * 4];
        for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
            {
                string visual = map.VisualAt(x, y);
                int offset = (y * grid.Width + x) * 4;
                control[offset] = rock.Contains(visual) ? (byte)255 : (byte)0;
                control[offset + 1] = scree.Contains(visual) ? (byte)255 : (byte)0;
                control[offset + 2] = compacted.Contains(visual) ? (byte)255 : (byte)0;
                control[offset + 3] = 255;
            }
        using var image = Image.CreateFromData(grid.Width, grid.Height, false, Image.Format.Rgba8, control);
        material.SetShaderParameter("paint", ImageTexture.CreateFromImage(image));
        float cellSize = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        material.SetShaderParameter("map_size", new Vector2(grid.Width, grid.Height) * cellSize);
        return material;
    }
}
