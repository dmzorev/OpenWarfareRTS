using System.Collections;
using DeclarativeContent;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Content;

/// <summary>One-cell static scenery for the forest and mountains terrain palette.</summary>
public static class TerrainDecoration
{
    public const int MaximumPlacements = 1_000_000;
    public const string Excluded = "none";
    private static readonly string[] Forest = ["trees", "trees-small", "tree-pine"];
    private static readonly string[] Mountains = ["rocks", "cliff"];
    public static IReadOnlyList<string> Variants { get; } = Array.AsReadOnly(Forest.Concat(Mountains).ToArray());

    private static string[]? ForGround(string terrain) => terrain switch
    {
        "forest" => Forest,
        "mountains" => Mountains,
        _ => null
    };

    internal static string? GroundFor(string variant) => variant switch
    {
        "trees" or "trees-small" or "tree-pine" => "forest",
        "rocks" or "cliff" => "mountains",
        _ => null
    };

    internal static void RequireFlat(MapSource source, CancellationToken stop)
    {
        if (source.Surface is not { } surface) return;
        foreach (var cell in surface)
        {
            stop.ThrowIfCancellationRequested();
            if (cell != default)
                throw new ContentException(source.Origin, "decorations", "The decoration palette requires a flat map at ground level.");
        }
    }

    /// <summary>A null seed disables automatic placement. Stamps and exclusions are still applied.</summary>
    public static MapSource Apply(MapSource source, UnitCatalog catalog, int? seed,
        IReadOnlyDictionary<GridCell, string>? stamps = null, CancellationToken stop = default)
    {
        if (seed is null && stamps is not { Count: > 0 }) return source;
        if (seed < 0 || source.Decorations.Count != 0 || stamps is { Count: > MaximumPlacements })
            throw new ContentException(source.Origin, "decorations", "Use a nonnegative seed and an undecorated source within the stamp budget.");

        MapCompiler.ValidateDimensions(source.Width, source.Height, source.CellSize, source.Origin);
        RequireFlat(source, stop);
        var variants = source.Terrain.Palette.Select(ForGround).ToArray();
        if (stamps is not { Count: > 0 } && variants.All(choices => choices is null)) return source;
        int width = source.Width, height = source.Height, size = source.CellSize;
        var reserved = new BitArray(width * height);
        void Reserve(int x, int y)
        {
            if ((uint)x < width && (uint)y < height) reserved[y * width + x] = true;
        }
        void ReserveBox(WorldBox box)
        {
            int left = Math.Clamp(box.MinX, 0, width * size), top = Math.Clamp(box.MinY, 0, height * size);
            int right = Math.Clamp(box.MaxX, 0, width * size), bottom = Math.Clamp(box.MaxY, 0, height * size);
            for (int y = top / size; y * size < bottom; y++)
                for (int x = left / size; x * size < right; x++) Reserve(x, y);
        }
        foreach (var slot in source.Slots)
            if (slot.Position is { X: >= 0, Y: >= 0 } anchor) Reserve(anchor.X / size, anchor.Y / size);
        var types = catalog.Units.ToDictionary(type => type.Id, StringComparer.Ordinal);
        var rotated = new Dictionary<(string Type, int Turns), UnitDefinition>();
        foreach (var item in source.Objects)
        {
            stop.ThrowIfCancellationRequested();
            if (item.Position is not { X: >= 0, Y: >= 0 } point || point.X >= width * size || point.Y >= height * size)
                continue;
            Reserve(point.X / size, point.Y / size);
            if (item.Bridge is { } deck)
                foreach (var cell in deck.Cells()) Reserve(cell.X, cell.Y);
            if (!types.TryGetValue(item.Type, out var type) || item.QuarterTurns is < 0 or > 3) continue;
            var key = (item.Type, item.QuarterTurns);
            if (!rotated.TryGetValue(key, out var oriented))
                rotated.Add(key, oriented = type.WithRotation(item.QuarterTurns));
            if (oriented.Footprint is { } footprint)
                foreach (var cell in footprint.Cells) ReserveBox(footprint.Bounds(cell, point));
            else if (oriented.Body.Kind != BodyKind.None)
                ReserveBox(new(point.X - oriented.Body.HalfWidth, point.Y - oriented.Body.HalfHeight,
                    point.X + oriented.Body.HalfWidth, point.Y + oriented.Body.HalfHeight));
        }

        var changes = new Dictionary<int, string>();
        var result = new List<MapDecoration>();
        if (stamps is not null)
            foreach (var (cell, variant) in stamps.OrderBy(stamp => stamp.Key.Y).ThenBy(stamp => stamp.Key.X))
            {
                stop.ThrowIfCancellationRequested();
                if ((uint)cell.X >= width || (uint)cell.Y >= height)
                    throw Error(cell, "Decoration stamp is outside the map.");
                int index = cell.Y * width + cell.X;
                if (variant == Excluded) { reserved[index] = true; continue; }
                string ground = GroundFor(variant) ?? throw Error(cell, "Unknown decoration variant.");
                if (reserved[index]) throw Error(cell, "Decoration stamp overlaps a start or a placed object.");
                reserved[index] = true;
                if (source.Terrain.Palette[source.Terrain.Cells[index]] != ground) changes.Add(index, ground);
                Add(cell, variant);
            }

        if (seed is { } value)
        {
            for (int y = 0; y < height; y++)
            {
                stop.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    int index = y * width + x;
                    if (reserved[index] || variants[source.Terrain.Cells[index]] is not { } choices) continue;
                    uint roll = Roll((uint)value, x, y);
                    if ((roll & 3) != 0) Add(new(x, y), choices[(int)((roll >> 2) % choices.Length)]);
                }
            }
        }
        return new(source.Id, source.IsSkirmish, width, height, Paint(source.Terrain), Paint(source.Visual), source.Slots,
            source.Objects, size, source.Origin, source.Surface, result);

        MapLayer Paint(MapLayer layer)
        {
            if (changes.Count == 0) return layer;
            var palette = layer.Palette.ToList();
            var cells = layer.Cells.ToArray();
            foreach (var (index, ground) in changes)
            {
                int entry = palette.IndexOf(ground);
                if (entry < 0) { entry = palette.Count; palette.Add(ground); }
                cells[index] = entry;
            }
            return new(palette, cells);
        }

        ContentException Error(GridCell cell, string message) =>
            new(source.Origin, $"decorations cell ({cell.X}, {cell.Y})", message);
        void Add(GridCell cell, string variant)
        {
            if (result.Count == MaximumPlacements) throw Error(cell, "Decoration placement budget exceeded.");
            result.Add(new(cell, variant));
        }
    }

    private static uint Roll(uint seed, int x, int y)
    {
        unchecked
        {
            uint hash = seed ^ ((uint)x * 0x9E3779B9u) ^ ((uint)y * 0x85EBCA6Bu);
            hash = (hash ^ (hash >> 16)) * 0x7FEB352Du;
            hash = (hash ^ (hash >> 15)) * 0x846CA68Bu;
            return hash ^ (hash >> 16);
        }
    }
}
