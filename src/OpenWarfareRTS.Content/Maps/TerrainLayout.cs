using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Content;

/// <summary>A cell in a static brush. Null fields retain the previous value.</summary>
public readonly record struct TerrainBrushCell(int X, int Y, byte? Terrain = null, string? Visual = null);

/// <summary>Builds one static terrain layer in placement order, before the world is created.</summary>
public sealed class TerrainLayout
{
    private readonly byte[] _terrain;
    private readonly string[] _visual;
    public int Width { get; }
    public int Height { get; }

    public TerrainLayout(int width, int height, IEnumerable<byte> terrain, IEnumerable<string> visual)
    {
        if (width < 1 || height < 1 || (long)width * height > NavigationGrid.MaximumCells)
            throw new ArgumentOutOfRangeException(nameof(width));
        Width = width;
        Height = height;
        _terrain = terrain.ToArray();
        _visual = visual.ToArray();
        if (_terrain.Length != width * height || _visual.Length != _terrain.Length ||
            _visual.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Terrain and visual layers must cover the map.");
    }

    /// <summary>Applies a rectangular brush atomically. Rotation is clockwise in quarter turns.</summary>
    public void Apply(int x, int y, int width, int height, IEnumerable<TerrainBrushCell> cells, int quarterTurns = 0)
    {
        if (width < 1 || height < 1 || width > Width || height > Height || quarterTurns is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(width));
        var values = cells.ToArray();
        if (values.Any(c => c.X < 0 || c.X >= width || c.Y < 0 || c.Y >= height ||
                            c.Visual is not null && string.IsNullOrWhiteSpace(c.Visual)) ||
            values.Select(c => (c.X, c.Y)).Distinct().Count() != values.Length)
            throw new ArgumentException("Brush cells must be unique and lie inside its dimensions.");
        int resultWidth = quarterTurns % 2 == 0 ? width : height;
        int resultHeight = quarterTurns % 2 == 0 ? height : width;
        if (x < 0 || y < 0 || (long)x + resultWidth > Width || (long)y + resultHeight > Height)
            throw new ArgumentOutOfRangeException(nameof(x), "The brush must fit entirely on the map.");
        foreach (var cell in values)
        {
            var (dx, dy) = RotateBrushCell(cell.X, cell.Y, width, height, quarterTurns);
            int index = (y + dy) * Width + x + dx;
            if (cell.Terrain is { } type) _terrain[index] = type;
            if (cell.Visual is { } visual) _visual[index] = visual;
        }
    }

    public static (int X, int Y) RotateBrushCell(int x, int y, int width, int height, int quarterTurns) =>
        quarterTurns switch
        {
            1 => (height - 1 - y, x),
            2 => (width - 1 - x, height - 1 - y),
            3 => (y, width - 1 - x),
            0 => (x, y),
            _ => throw new ArgumentOutOfRangeException(nameof(quarterTurns))
        };

    internal static bool HasRelief(IReadOnlyList<MapSurfaceCell>? surface) =>
        surface?.Any(cell => cell.Elevation != 0 || cell.Rise != default) == true;

    public NavigationGrid CreateGrid() => CreateGrid(null, null);
    internal NavigationGrid CreateGrid(IReadOnlyList<MapSurfaceCell>? surface, LocomotionCatalog? locomotion, IEnumerable<GridCell>? blocked = null)
    {
        // An authored relief cliff uses its absolute crest. Flat mountains use the terrain's obstacle offset.
        int mountain = locomotion?.Terrains.IndexOf("mountains") ?? -1;
        if (mountain >= 0 && !HasRelief(surface)) mountain = -1;
        var cliffs = mountain < 0 ? null : Enumerable.Range(0, _terrain.Length)
            .Where(index => _terrain[index] == mountain).Select(index => new GridCell(index % Width, index / Width));
        return new(Width, Height, blocked, terrain: _terrain, surface: surface?.Select(cell => cell.Sample), rises: surface?.Select(cell => cell.Rise),
            cuts: surface?.Select((cell, index) => (cell, index)).Where(pair => pair.cell.Cut != default)
                .ToDictionary(pair => pair.index, pair => pair.cell.Cut with
                    { UpperTerrain = pair.cell.UpperTerrainId is { } id ? locomotion!.TerrainIndex(id) : null }),
            cliffs: cliffs, flightObstacleHeights: locomotion?.FlightObstacleHeights);
    }

    public byte TerrainAt(int x, int y) => _terrain[Index(x, y)];
    public string VisualAt(int x, int y) => _visual[Index(x, y)];
    public string[] VisualIds() => _visual.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private int Index(int x, int y) =>
        (uint)x < Width && (uint)y < Height ? y * Width + x : throw new ArgumentOutOfRangeException(nameof(x));
}
