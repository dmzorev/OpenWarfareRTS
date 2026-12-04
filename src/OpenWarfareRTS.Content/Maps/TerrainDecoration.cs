using System.Collections;
using DeclarativeContent;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Content;

/// <summary>Static scenery for the forest and mountains terrain palette.</summary>
public static class TerrainDecoration
{
    public const int MaximumPlacements = 1_000_000;
    public const int DirectionCount = 8;
    public const double MaximumTreeScale = 1.8;
    public const string Excluded = "none";
    private static readonly string[] Forest = ["trees", "trees-small", "tree-pine"];
    private static readonly string[][] MountainPasses =
    [
        ["mountain-range"],
        ["mountain-plateau"],
        ["mountain-cirque", "mountain-elbow"],
        ["mountain-saddle"],
        ["mountain-apron"],
        ["mountain-peak", "mountain-massif", "mountain-ridge"]
    ];
    private const string MountainShoulder = "mountain-shoulder";
    private static readonly GridCell[] SingleCell = [default];
    private static readonly Dictionary<string, (GridCell[][] Occupied, GridCell[][] Opening)> Mountains = new(StringComparer.Ordinal)
    {
        ["mountain-range"] = Shape("######", "######", "######", "######", "######", "######"),
        ["mountain-plateau"] = Shape("######", "######", "######", "######"),
        ["mountain-saddle"] = Shape("######", "######"),
        ["mountain-apron"] = Shape("####", "####"),
        ["mountain-elbow"] = Shape("#####", "#####", "##ooo", "##ooo"),
        ["mountain-cirque"] = Shape("#####", "#####", "##oo#", "##oo#", "##oo#"),
        ["mountain-peak"] = Shape("###", "##"),
        ["mountain-massif"] = Shape("##", "##"),
        ["mountain-ridge"] = Shape("###"),
        [MountainShoulder] = Shape("#")
    };
    public static IReadOnlyList<string> Variants { get; } =
        Array.AsReadOnly<string>([.. Forest, "rocks", "cliff", .. Mountains.Keys]);

    public static bool IsMountainPiece(string variant) => Mountains.ContainsKey(variant);

    public static ReadOnlySpan<GridCell> Footprint(string variant, int direction) =>
        Mountains.TryGetValue(variant, out var shape) ? shape.Occupied[direction / 2] : SingleCell;

    private static (GridCell[][] Occupied, GridCell[][] Opening) Shape(params string[] rows)
    {
        var occupied = new List<GridCell>();
        var opening = new List<GridCell>();
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
            {
                if (rows[y][x] == '#') occupied.Add(new(x, y));
                if (rows[y][x] == 'o') opening.Add(new(x, y));
            }
        return (Rotations(occupied.ToArray()), Rotations(opening.ToArray()));
    }

    private static GridCell[][] Rotations(GridCell[] cells)
    {
        var rotations = new GridCell[4][];
        rotations[0] = cells;
        for (int i = 1; i < rotations.Length; i++)
            rotations[i] = rotations[i - 1].Select(cell => new GridCell(-cell.Y, cell.X))
                .OrderBy(cell => cell.Y).ThenBy(cell => cell.X).ToArray();
        return rotations;
    }

    internal static string? GroundFor(string variant) => variant switch
    {
        "trees" or "trees-small" or "tree-pine" => "forest",
        "rocks" or "cliff" => "mountains",
        _ when IsMountainPiece(variant) => "mountains",
        _ => null
    };

    internal static bool SupportsPlacement(MapSource source, int index) =>
        source.Surface?[index] is not { } cell || cell.Rise == default && cell.Cut == default;

    /// <summary>A null seed disables automatic placement. Stamps and exclusions are still applied.</summary>
    public static MapSource Apply(MapSource source, UnitCatalog catalog, int? seed,
        IReadOnlyDictionary<GridCell, string>? stamps = null, CancellationToken stop = default,
        IReadOnlyDictionary<GridCell, double>? scales = null, IReadOnlyDictionary<GridCell, int>? directions = null,
        TerrainArtwork? artwork = null, IReadOnlySet<GridCell>? lockedArtwork = null)
    {
        if (scales is not null)
            foreach (var (cell, scale) in scales)
                if (!MapCompiler.ValidVisualScale(scale) || !IsManual(cell))
                    throw Error(cell, "Scale in [0.25, 4] requires a manual decoration.");
        if (directions is not null)
            foreach (var (cell, direction) in directions)
                if ((uint)direction >= DirectionCount || !IsManual(cell))
                    throw Error(cell, "A direction in [0, 7] requires a manual decoration.");
        if (seed is null && stamps is not { Count: > 0 }) return source;
        if (seed < 0 || source.Decorations.Count != 0 || stamps is { Count: > MaximumPlacements })
            throw new ContentException(source.Origin, "decorations", "Use a nonnegative seed and an undecorated source within the stamp budget.");

        MapCompiler.ValidateDimensions(source.Width, source.Height, source.CellSize, source.Origin);
        bool hasRelief = TerrainLayout.HasRelief(source.Surface);
        int forest = source.Terrain.Palette.IndexOf("forest"), mountain = source.Terrain.Palette.IndexOf("mountains");
        if (hasRelief) mountain = -1; // Authored cliff cells already supply their own geometry.
        if (stamps is not { Count: > 0 } && forest < 0 && mountain < 0) return PaintArtwork(source);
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
        {
            foreach (var (cell, variant) in stamps)
                if (variant == Excluded)
                {
                    stop.ThrowIfCancellationRequested();
                    if (!Inside(cell.X, cell.Y)) throw Error(cell, "Decoration exclusion is outside the map.");
                    Reserve(cell.X, cell.Y);
                }
            foreach (var (cell, variant) in stamps.OrderBy(stamp => stamp.Key.Y).ThenBy(stamp => stamp.Key.X))
            {
                stop.ThrowIfCancellationRequested();
                if (variant == Excluded) continue;
                string ground = GroundFor(variant) ?? throw Error(cell, "Unknown decoration variant.");
                if (hasRelief && ground == "mountains")
                    throw Error(cell, "Use a cliff tile with an authored crest on relief maps.");
                double scale = scales?.GetValueOrDefault(cell, 1) ?? 1;
                int direction = directions?.GetValueOrDefault(cell) ?? 0;
                if (IsMountainPiece(variant) && (scale != 1 || (direction & 1) != 0))
                    throw Error(cell, "Connecting rock models use scale 1 and quarter turns.");
                var footprint = Footprint(variant, direction);
                if (!Fits(cell, footprint))
                    throw Error(cell, "Decoration footprint crosses the map edge or overlaps a reserved cell.");
                foreach (var offset in footprint)
                {
                    int index = (cell.Y + offset.Y) * width + cell.X + offset.X;
                    if (source.Terrain.Palette[source.Terrain.Cells[index]] != ground) changes.Add(index, ground);
                }
                Add(cell, variant, scale, direction, footprint);
            }
        }

        if (seed is { } value)
        {
            if (mountain >= 0)
                foreach (var pass in MountainPasses)
                    for (int y = 0; y < height; y++)
                    {
                        stop.ThrowIfCancellationRequested();
                        for (int x = 0; x < width; x++)
                        {
                            int index = y * width + x;
                            if (reserved[index] || source.Terrain.Cells[index] != mountain) continue;
                            PlaceMountain(new(x, y), pass, Roll((uint)value ^ 0xA24BAED5u, x, y));
                        }
                    }
            for (int y = 0; y < height; y++)
            {
                stop.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    int index = y * width + x;
                    if (reserved[index] || !SupportsPlacement(source, index)) continue;
                    if (source.Terrain.Cells[index] == mountain)
                    {
                        int direction = (int)(Roll((uint)value ^ 0xA24BAED5u, x, y) & 3) * 2;
                        Add(new(x, y), MountainShoulder, 1, direction, SingleCell);
                        continue;
                    }
                    if (source.Terrain.Cells[index] != forest) continue;
                    uint roll = Roll((uint)value, x, y);
                    string? variant = (roll & 3) != 0 ? Forest[(int)((roll >> 2) % Forest.Length)] : null;
                    if (artwork is not null) variant = artwork.ForestVariant((uint)value, x, y, variant);
                    if (variant is not null)
                    {
                        uint sizeRoll = Roll((uint)value ^ 0xD1B54A35u, x, y);
                        uint angleRoll = Roll((uint)value ^ 0x94D049BBu, x, y);
                        const int minimumTreeScale = 850;
                        const int scaleTicks = (int)(MaximumTreeScale * 1000) - minimumTreeScale + 1;
                        Add(new(x, y), variant,
                            (minimumTreeScale + sizeRoll % scaleTicks) / 1000d, (int)(angleRoll % DirectionCount), SingleCell);
                    }
                }
            }
        }
        return PaintArtwork(new(source.Id, source.IsSkirmish, width, height, Paint(source.Terrain), Paint(source.Visual), source.Slots,
            source.Objects, size, source.Origin, source.Surface, result));

        MapSource PaintArtwork(MapSource map) =>
            seed is { } decorationSeed && artwork is not null ? artwork.Apply(map, decorationSeed, lockedArtwork, stop) : map;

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
        bool IsManual(GridCell cell) => stamps is not null && stamps.TryGetValue(cell, out var variant) && variant != Excluded;
        bool Inside(int x, int y) => (uint)x < width && (uint)y < height;
        bool Fits(GridCell cell, ReadOnlySpan<GridCell> footprint, int terrain = -1)
        {
            foreach (var offset in footprint)
            {
                int x = cell.X + offset.X, y = cell.Y + offset.Y;
                if (!Inside(x, y) || reserved[y * width + x] || !SupportsPlacement(source, y * width + x) ||
                    terrain >= 0 && source.Terrain.Cells[y * width + x] != terrain)
                    return false;
            }
            return true;
        }
        void PlaceMountain(GridCell scan, string[] pass, uint roll)
        {
            int first = (int)(roll % pass.Length), firstTurn = (int)((roll >> 8) & 3);
            for (int i = 0; i < pass.Length; i++)
            {
                string variant = pass[(first + i) % pass.Length];
                var shape = Mountains[variant];
                bool transition = variant is "mountain-saddle" or "mountain-apron";
                int chosen = -1, bestScore = int.MinValue;
                GridCell anchor = default;
                for (int turn = 0; turn < 4; turn++)
                {
                    int quarter = (firstTurn + turn) & 3;
                    var footprint = shape.Occupied[quarter];
                    // Scan from the first covered cell so every rotation can compete at this location.
                    var cell = new GridCell(scan.X - footprint[0].X, scan.Y - footprint[0].Y);
                    if (!Fits(cell, footprint, mountain) || !HasOpening(cell, shape.Opening[quarter])) continue;
                    int score = transition ? ScoreTransition(variant, cell, quarter) : 0;
                    if (score <= bestScore) continue;
                    (chosen, anchor, bestScore) = (quarter, cell, score);
                    if (!transition) break;
                }
                if (chosen < 0) continue;
                Add(anchor, variant, 1, chosen * 2, shape.Occupied[chosen]);
                return;
            }
        }
        int ScoreTransition(string variant, GridCell cell, int quarter)
        {
            if (variant == "mountain-saddle")
            {
                int firstEnd = Contacts(-1, 0, 0, 1, 2), secondEnd = Contacts(6, 0, 0, 1, 2);
                return 3 * Math.Min(firstEnd, secondEnd) + firstEnd + 2 * secondEnd;
            }
            return 2 * Contacts(0, -1, 1, 0, 4) - Contacts(0, 2, 1, 0, 4);

            int Contacts(int x, int y, int dx, int dy, int length)
            {
                int count = 0;
                for (int i = 0; i < length; i++, x += dx, y += dy)
                {
                    var (u, v) = quarter switch
                    {
                        1 => (-y, x), 2 => (-x, -y), 3 => (y, -x), _ => (x, y)
                    };
                    u += cell.X;
                    v += cell.Y;
                    if (Inside(u, v) && source.Terrain.Cells[v * width + u] == mountain) count++;
                }
                return count;
            }
        }
        bool HasOpening(GridCell cell, ReadOnlySpan<GridCell> opening)
        {
            foreach (var offset in opening)
            {
                int x = cell.X + offset.X, y = cell.Y + offset.Y;
                if (Inside(x, y) && source.Terrain.Cells[y * width + x] == mountain) return false;
            }
            return true;
        }
        void Add(GridCell cell, string variant, double scale, int direction, ReadOnlySpan<GridCell> footprint)
        {
            if (result.Count == MaximumPlacements) throw Error(cell, "Decoration placement budget exceeded.");
            foreach (var offset in footprint) Reserve(cell.X + offset.X, cell.Y + offset.Y);
            result.Add(new(cell, variant, scale, direction));
        }
    }

    internal static uint Roll(uint seed, int x, int y)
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
