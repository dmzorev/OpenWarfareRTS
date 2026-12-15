using System.Collections;
using System.Security.Cryptography;
using System.Text;
using DeclarativeContent;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Content;

/// <summary>Validated map data, bound to installed gameplay content; no runtime caches or scene objects.</summary>
public sealed class CompiledMap
{
    public MapSource Source { get; }
    public GameMap Map { get; }
    public string ContentFingerprint { get; }
    public string EffectiveContentFingerprint => Map.Catalog.Summary.Fingerprint;
    public string GameplayFingerprint { get; }
    public string DataFingerprint { get; }

    internal CompiledMap(MapSource source, UnitCatalog effective, string content, CancellationToken stop)
    {
        Source = source; ContentFingerprint = content;
        GameplayFingerprint = Digest(MapJson.Write(source, gameplayOnly: true, stop));
        DataFingerprint = Digest(MapJson.Write(source, stop: stop));
        Map = new GameMap(source, effective, GameplayFingerprint);
    }
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public string Write(CancellationToken cancellationToken = default) => MapJson.Write(this, cancellationToken);
}

public static class MapCompiler
{
    public const int Version = 7;
    public const string Geometry = "ground-plane-v1";
    internal const string SurfaceGeometry = "single-surface-v1";
    internal const string CutSurfaceGeometry = "single-surface-cuts-v1";
    internal const string SplitTerrainGeometry = "single-surface-split-terrain-v1";
    internal const string TransitGeometry = "transit-networks-v1";
    internal const string BridgeGeometry = "single-surface-bridges-v1";
    public const int MaximumDocumentBytes = 64 * 1024 * 1024;
    public const int MaximumPaletteEntries = 65536;
    public const int MaximumObjects = 1000000;
    public const int MaximumSlots = 256;
    public const int MaximumTextBytes = 1024;
    public const double MinimumVisualScale = 0.25, MaximumVisualScale = 4;
    internal static bool ValidVisualScale(double scale) => scale is >= MinimumVisualScale and <= MaximumVisualScale;

    /// <summary>Read a compiled artifact or compile an M1 or MapSource document, retaining content identity.</summary>
    public static CompiledMap Load(ContentSource input, UnitCatalog catalog, IEnumerable<ContentSource>? brushSources = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input.Name.EndsWith(".ortmap.json", StringComparison.OrdinalIgnoreCase))
            return Read(input, catalog, cancellationToken);
        var source = input.Name.EndsWith(".mapsource.json", StringComparison.OrdinalIgnoreCase)
            ? MapSource.Read(input) : MapSource.FromM1(input, catalog, brushSources);
        return Compile(source, catalog, cancellationToken);
    }

    /// <summary>Checks static data; physical placement and chosen starting sets are validated by Map.Prepare(...).CreateWorld(...).</summary>
    public static CompiledMap Compile(MapSource source, UnitCatalog catalog, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(catalog);
        cancellationToken.ThrowIfCancellationRequested();
        ContentException Error(string path, string message, Source? origin = null) => new(origin ?? source.Origin, path, message);
        void Text(string? text, string path, Source? origin = null)
        {
            if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > MaximumTextBytes)
                throw Error(path, "Expected nonempty text of at most 1024 UTF-8 bytes.", origin);
        }
        void Position(WorldPosition point, string path, Source? origin = null)
        {
            if (point.Elevation != 0 || point.X < 0 || point.Y < 0 ||
                point.X >= (long)source.Width * source.CellSize || point.Y >= (long)source.Height * source.CellSize)
                throw Error(path, "Expected an exact XY anchor inside the map. Elevation is derived from the surface.", origin);
        }
        Text(source.Id, "id");
        ValidateDimensions(source.Width, source.Height, source.CellSize, source.Origin);
        int cells = checked(source.Width * source.Height);
        var locomotion = catalog.Locomotion ?? throw Error("terrain", "Maps require a terrain catalog.");
        if (source.Surface is { } surface)
        {
            if (surface.Count != cells) throw Error("surface", "The surface must cover every map cell.");
            for (int i = 0; i < cells; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                var cell = surface[i];
                if (2 * Math.Abs((long)cell.Elevation) + Math.Abs((long)cell.RiseX) + Math.Abs((long)cell.RiseY) > 2 * 1048576)
                    throw Error($"surface[{i}]", "Sloped surface corners exceed the elevation limits.");
                if (cell.UpperTerrainId is { } upper)
                {
                    Text(upper, $"surface[{i}].upperTerrain");
                    if (locomotion.Terrains.IndexOf(upper) < 0)
                        throw Error($"surface[{i}].upperTerrain", $"Unknown terrain '{upper}'.");
                }
                if (cell.UpperVisualId is { } visualId)
                {
                    Text(visualId, $"surface[{i}].upperVisual");
                    if (cell.UpperTerrainId is null) throw Error($"surface[{i}].upperVisual", "An upper visual requires an upper terrain.");
                }
                if (cell.Cut.UpperTerrain.HasValue || cell.Cut == default && cell.UpperTerrainId is not null ||
                    cell.Cut != default && (cell.Rise != default ||
                    cell.Cut.UpperCorner is < SurfaceCorner.NorthWest or > SurfaceCorner.SouthWest ||
                    cell.Cut.UpperElevation != cell.Elevation || cell.UpperTerrainId is null))
                    throw Error($"surface[{i}]", "Split terrain needs two ground types at the same flat elevation. Use a mountains tile for a cliff.");
            }
        }
        MapLayer Normalize(MapLayer layer, string path)
        {
            if (layer.Cells.Count != cells) throw Error(path, "Layer must cover every map cell.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in layer.Palette)
            {
                Text(name, path + ".palette");
                if (!names.Add(name)) throw Error(path + ".palette", "Duplicate palette ID.");
            }
            var used = new bool[layer.Palette.Count];
            for (int i = 0; i < cells; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                int index = layer.Cells[i];
                if ((uint)index >= layer.Palette.Count) throw Error(path + $".cells[{i}]", "Unknown palette index.");
                used[index] = true;
            }
            var palette = layer.Palette.Where((_, i) => used[i]).Order(StringComparer.Ordinal).ToArray();
            var indices = palette.Select((name, index) => (name, index)).ToDictionary(p => p.name, p => p.index, StringComparer.Ordinal);
            var remap = layer.Palette.Select(name => indices.GetValueOrDefault(name, -1)).ToArray();
            var values = new int[cells];
            for (int i = 0; i < cells; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                values[i] = remap[layer.Cells[i]];
            }
            return new(palette, values);
        }
        // Validate all declared references, including unused palette entries.
        foreach (string id in source.Terrain.Palette)
            if (locomotion.Terrains.IndexOf(id) < 0) throw Error("terrain.palette", $"Unknown terrain '{id}'.");
        var terrain = Normalize(source.Terrain, "terrain");
        var visual = Normalize(source.Visual, "visual");
        var highways = TerrainArtwork.ConnectHighways(visual, source.Width, source.Height, cancellationToken);
        if (highways != visual) visual = Normalize(highways, "visual");
        var decorations = source.Decorations.OrderBy(item => item.Cell.Y).ThenBy(item => item.Cell.X).ToArray();
        var decorationCells = new BitArray(decorations.Length == 0 ? 0 : cells);
        bool decorateRelief = decorations.Length > 0 && TerrainLayout.HasRelief(source.Surface);
        foreach (var item in decorations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cell = item.Cell;
            string path = $"decorations cell ({cell.X}, {cell.Y})";
            string ground = TerrainDecoration.GroundFor(item.Variant) ?? throw Error(path, "Unknown decoration variant.");
            if (decorateRelief && ground == "mountains")
                throw Error(path, "Use a cliff tile with an authored crest on relief maps.");
            if ((uint)cell.X >= source.Width || (uint)cell.Y >= source.Height)
                throw Error(path, "Decoration anchor is outside the map.");
            if (!ValidVisualScale(item.Scale))
                throw Error(path + ".scale", "Scale must be in [0.25, 4].");
            if ((uint)item.Direction >= TerrainDecoration.DirectionCount)
                throw Error(path + ".direction", "Expected a direction in [0, 7].");
            if (TerrainDecoration.IsMountainPiece(item.Variant) && (item.Scale != 1 || (item.Direction & 1) != 0))
                throw Error(path, "Connecting rock models use scale 1 and quarter turns.");
            foreach (var offset in TerrainDecoration.Footprint(item.Variant, item.Direction))
            {
                int x = cell.X + offset.X, y = cell.Y + offset.Y;
                if ((uint)x >= source.Width || (uint)y >= source.Height)
                    throw Error(path, "Decoration footprint crosses the map edge.");
                int index = y * source.Width + x;
                if (decorationCells[index] || terrain.Palette[terrain.Cells[index]] != ground || !TerrainDecoration.SupportsPlacement(source, index))
                    throw Error(path, $"Footprint must cover free, matching terrain at ({x}, {y}).");
                decorationCells[index] = true;
            }
        }
        if (source.Surface is { } cuts)
            for (int i = 0; i < cuts.Count; i++)
            {
                string ground = terrain.Palette[terrain.Cells[i]];
                if (cuts[i].UpperTerrainId == ground)
                    throw Error($"surface[{i}].upperTerrain", "Split terrain requires two different ground types.");
                if (ground == "mountains" && (cuts[i].Cut != default || cuts[i].Rise != default))
                    throw Error($"surface[{i}]", "A cliff occupies the whole cell and needs one crest elevation.");
            }
        var slots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in source.Slots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (slot is null) throw Error("slots", "Null slot.");
            Text(slot.Id, "slots.id");
            if (slot.Id == "neutral" || !slots.Add(slot.Id)) throw Error("slots", "Reserved or duplicate slot ID.");
            if (source.IsSkirmish)
            {
                if (slot.Position is not { } position) throw Error($"starts.{slot.Id}", "A start needs a position.");
                Position(position, $"starts.{slot.Id}.position");
            }
            else if (slot.Position.HasValue || slot.Reverse) throw Error($"slots.{slot.Id}", "Fixture slots have no start position or reverse flag.");
        }
        if (source.IsSkirmish && slots.Count == 0) throw Error("starts", "Skirmish needs at least one start.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var bridgeCells = new HashSet<GridCell>();
        var unitTypes = catalog.Units.ToDictionary(unit => unit.Id, StringComparer.Ordinal);
        var networks = new Dictionary<(TransitKind Kind, string Name, string Owner), (TransitSpeedMode Mode, int Speed)>();
        foreach (var obj in source.Objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (obj is null) throw Error("objects", "Null object.");
            string path = $"objects.{obj.Id}";
            Text(obj.Id, path, obj.Origin);
            Text(obj.Type, path + ".type", obj.Origin);
            Text(obj.Owner, path + ".owner", obj.Origin);
            if (!ValidVisualScale(obj.Scale)) throw Error(path + ".scale", "Scale must be in [0.25, 4].", obj.Origin);
            if (!ids.Add(obj.Id)) throw Error(path, "Duplicate object ID.", obj.Origin);
            if (obj.Owner != "neutral" && (source.IsSkirmish || !slots.Contains(obj.Owner)))
                throw Error(path + ".owner", $"Owner '{obj.Owner}' is not allowed on this map.", obj.Origin);
            Position(obj.Position, path + ".position", obj.Origin);
            var transit = unitTypes.GetValueOrDefault(obj.Type)?.Transit;
            if (obj.TransitNetwork is { } network && (transit is null || !TransitDefinition.ValidNetwork(network)))
                throw Error(path + ".transitNetwork", "Provide a valid network ID on a tunnel or portal endpoint.", obj.Origin);
            if (transit is not null)
            {
                if ((transit.Kind == TransitKind.Tunnel) != (obj.Owner == "neutral"))
                    throw Error(path + ".owner", "Tunnel endpoints are neutral and portals require a player owner.", obj.Origin);
                var key = (transit.Kind, obj.TransitNetwork ?? transit.Network, obj.Owner);
                var speed = (transit.SpeedMode, transit.Speed);
                if (!networks.TryAdd(key, speed) && networks[key] != speed)
                    throw Error(path + ".transitNetwork", "Endpoints of a network must use the same speed.", obj.Origin);
            }
            if (obj.Bridge is not { } deck) continue;
            string bridgePath = path + ".bridge";
            if (obj.Owner != "neutral" || !locomotion.Terrains.Contains("road"))
                throw Error(bridgePath, "Bridges require a neutral actor and a road terrain type.", obj.Origin);
            if (deck.X < 0 || deck.Y < 0 || deck.Length < 1 || deck.Width < 1 ||
                (long)deck.X + deck.Columns > source.Width || (long)deck.Y + deck.Rows > source.Height)
                throw Error(bridgePath, "Bridge deck is outside the map.", obj.Origin);
            int first = deck.Y * source.Width + deck.X;
            int elevation = source.Surface?[first].Elevation ?? 0;
            foreach (var cell in deck.Cells())
            {
                cancellationToken.ThrowIfCancellationRequested();
                int index = cell.Y * source.Width + cell.X;
                if (!bridgeCells.Add(cell) || terrain.Palette[terrain.Cells[index]] != "water" ||
                    source.Surface is { } deckSurface && deckSurface[index] != new MapSurfaceCell(elevation))
                    throw Error(bridgePath, "Bridge decks must occupy exclusive, level water cells.", obj.Origin);
            }
        }
        var normalized = new MapSource(source.Id, source.IsSkirmish, source.Width, source.Height, terrain, visual,
            source.Slots.OrderBy(s => s.Id, StringComparer.Ordinal).ToArray(), source.Objects, source.CellSize, source.Origin, source.Surface, decorations);
        var effective = catalog.PrepareMapUnits(normalized, cancellationToken);
        var result = new CompiledMap(normalized, effective, catalog.Summary.Fingerprint, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    internal static void ValidateDimensions(int width, int height, int cellSize, Source origin)
    {
        if (cellSize != WorldPosition.UnitsPerCell || width < 1 || height < 1 ||
            (long)width * height > NavigationGrid.MaximumCells ||
            width > WorldPosition.MaximumExtent / cellSize || height > WorldPosition.MaximumExtent / cellSize)
            throw new ContentException(origin, "size", "Expected bounded positive dimensions, at most 16 Mi cells, and cellSize 1024.");
    }

    internal static void ValidateDocument(ContentSource input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Text.Length > MaximumDocumentBytes || Encoding.UTF8.GetByteCount(input.Text) > MaximumDocumentBytes)
            throw new ContentException(new(input.Name, 1, 1), "map", "Map document exceeds 64 MiB.");
    }

    public static CompiledMap Read(ContentSource input, UnitCatalog catalog, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        cancellationToken.ThrowIfCancellationRequested();
        var data = MapJson.ReadCompiled(input);
        if (data.Content != catalog.Summary.Fingerprint)
            throw new ContentException(new(input.Name, 1, 1), "contentFingerprint", "Compiled map requires different gameplay content.");
        var compiled = Compile(data.Source, catalog, cancellationToken);
        if (compiled.GameplayFingerprint != data.Gameplay || compiled.DataFingerprint != data.Data ||
            compiled.EffectiveContentFingerprint != data.EffectiveContent)
            throw new ContentException(new(input.Name, 1, 1), "fingerprint", "Compiled map data is damaged or its fingerprints do not match.");
        return compiled;
    }

    public static void Save(CompiledMap map, string path, CancellationToken cancellationToken = default)
    {
        string text = map.Write(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        string target = Path.GetFullPath(path), temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
