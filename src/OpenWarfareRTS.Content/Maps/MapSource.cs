using System.Collections.ObjectModel;
using DeclarativeContent;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Content;

/// <summary>Independent, immutable palette and row-major cell indices.</summary>
public sealed class MapLayer
{
    public ReadOnlyCollection<string> Palette { get; }
    public ReadOnlyCollection<int> Cells { get; }

    public MapLayer(IReadOnlyList<string> palette, IReadOnlyList<int> cells)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(cells);
        if (palette.Count is < 1 or > MapCompiler.MaximumPaletteEntries || cells.Count > NavigationGrid.MaximumCells)
            throw new ArgumentException("Map layer exceeds its palette or cell budget.");
        Palette = Array.AsReadOnly(palette.ToArray());
        Cells = Array.AsReadOnly(cells.ToArray());
    }
}

public sealed record MapSlotSource(string Id, WorldPosition? Position = null, bool Reverse = false);
public sealed record MapHealthVariant(string Id, int MaxHealth);
public readonly record struct MapDecoration(GridCell Cell, string Variant, double Scale = 1, int Direction = 0);

public readonly record struct MapBridgeDeck(int X, int Y, int Length, int Width, bool AlongY = false, bool Suspension = false)
{
    public int Columns => AlongY ? Width : Length;
    public int Rows => AlongY ? Length : Width;
    public bool Contains(int x, int y) => x >= X && x < X + Columns && y >= Y && y < Y + Rows;

    public IEnumerable<GridCell> Cells()
    {
        for (int y = Y; y < Y + Rows; y++)
            for (int x = X; x < X + Columns; x++)
                yield return new(x, y);
    }
}

/// <summary>Height at the center and signed height change across each cell axis.</summary>
public readonly record struct MapSurfaceCell(int Elevation, int RiseX = 0, int RiseY = 0, SurfaceCut Cut = default,
    string? UpperTerrainId = null, string? UpperVisualId = null)
{
    internal SurfaceSample Sample => new(Elevation);
    internal SurfaceRise Rise => new(RiseX, RiseY);
}

public sealed record MapObjectSource(string Id, string Type, WorldPosition Position, string Owner, Source? Origin = null,
    int QuarterTurns = 0, int? InitialHealth = null, MapHealthVariant? HealthVariant = null, MapBridgeDeck? Bridge = null, string? TransitNetwork = null,
    double Scale = 1)
{
    internal bool HasInitialProperties => QuarterTurns != 0 || InitialHealth.HasValue || HealthVariant is not null;
}

/// <summary>Numeric map input shared by M1 and future scene extraction; not a running world or a Godot scene.</summary>
public sealed partial class MapSource
{
    public string Id { get; }
    public bool IsSkirmish { get; }
    public int Width { get; }
    public int Height { get; }
    public int CellSize { get; }
    public MapLayer Terrain { get; }
    public MapLayer Visual { get; }
    public ReadOnlyCollection<MapSlotSource> Slots { get; }
    public ReadOnlyCollection<MapObjectSource> Objects { get; }
    public ReadOnlyCollection<MapDecoration> Decorations { get; }
    public ReadOnlyCollection<MapSurfaceCell>? Surface { get; }
    public Source Origin { get; }

    public MapSource(string id, bool isSkirmish, int width, int height, MapLayer terrain, MapLayer visual,
        IReadOnlyList<MapSlotSource> slots, IReadOnlyList<MapObjectSource> objects,
        int cellSize = WorldPosition.UnitsPerCell, Source? origin = null, IReadOnlyList<MapSurfaceCell>? surface = null,
        IReadOnlyList<MapDecoration>? decorations = null)
    {
        ArgumentNullException.ThrowIfNull(terrain); ArgumentNullException.ThrowIfNull(visual);
        ArgumentNullException.ThrowIfNull(slots); ArgumentNullException.ThrowIfNull(objects);
        if (slots.Count > MapCompiler.MaximumSlots || objects.Count > MapCompiler.MaximumObjects)
            throw new ArgumentException("Map exceeds its slot or object budget.");
        if (surface is { Count: > NavigationGrid.MaximumCells })
            throw new ArgumentException("Map exceeds its surface cell budget.");
        if (decorations is { Count: > TerrainDecoration.MaximumPlacements })
            throw new ArgumentException("Map exceeds its decoration budget.");
        Id = id; IsSkirmish = isSkirmish; Width = width; Height = height; CellSize = cellSize;
        Terrain = terrain; Visual = visual; Slots = Array.AsReadOnly(slots.ToArray()); Objects = Array.AsReadOnly(objects.ToArray());
        Origin = origin ?? new("<map>", 1, 1);
        Surface = surface is null ? null : Array.AsReadOnly(surface.ToArray());
        Decorations = Array.AsReadOnly(decorations?.ToArray() ?? []);
        FormatVersion = Objects.Any(obj => obj.TransitNetwork is not null) ? 7 : Objects.Any(obj => obj.Bridge.HasValue) ? 6 :
            Surface is null ? (Objects.Any(obj => obj.HasInitialProperties) ? 2 : 1) :
            Surface.Any(cell => cell.UpperTerrainId is not null || cell.UpperVisualId is not null) ? 5 :
            Surface.Any(cell => cell.Cut != default) ? 4 : 3;
    }

    internal int FormatVersion { get; }

    public string Write() => MapJson.Write(this);
    public static MapSource Read(ContentSource source) => MapJson.ReadSource(source);
}
