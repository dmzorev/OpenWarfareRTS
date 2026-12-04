using System.Globalization;
using System.Numerics;
using DeclarativeContent;
using OpenWarfareRTS.Core.Navigation;
using YamlDotNet.RepresentationModel;

namespace OpenWarfareRTS.Content;

/// <summary>Assigns visual brushes using shared grid corners and independent per-cell variation.</summary>
public sealed class TerrainArtwork
{
    public const string HighwayMarker = "highway";
    public const string WideHighwayMarker = "highway-wide";
    public const string MarkedHighwayMarker = "highway-marked";
    private static readonly GridCell[] Sides = [new(0, -1), new(1, 0), new(0, 1), new(-1, 0)];
    private sealed record Brush(string Visual, int Weight);
    private sealed record Transition(string Base, string Accent, string Atlas, string Fill, Dictionary<int, Brush[]> Variants);
    private sealed record Variation(int Chance, Brush[] Brushes);
    private sealed record Bevel(string Terrain, string Surrounding, string Atlas);
    private readonly List<Transition> _transitions = [];
    private readonly Dictionary<string, Variation> _variations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _solid = new(StringComparer.Ordinal);
    private Variation? _forest;
    private Bevel? _bevel;

    public static TerrainArtwork Load(ContentSource source, LocomotionCatalog locomotion)
    {
        var artwork = new TerrainArtwork();
        var yaml = new MapYaml(source);
        var root = yaml.Root();
        var fields = yaml.Fields(root, "terrain artwork", "Version", "Transitions", "Solid", "Bevel", "Variations", "Forest");
        yaml.Integer(yaml.Required(fields, "Version", root, "terrain artwork"), "Version", 1, 1);
        if (fields.TryGetValue("Transitions", out var transitions))
            foreach (var node in yaml.Items(transitions, "Transitions"))
            {
                var rule = yaml.Fields(node, "Transitions", "Base", "Accent", "Atlas", "Fill", "Variants");
                string basis = Terrain(yaml.Required(rule, "Base", node, "Transitions"));
                string accent = Terrain(yaml.Required(rule, "Accent", node, "Transitions"));
                if (basis == accent || artwork._transitions.Any(rule =>
                    rule.Base == basis && rule.Accent == accent || rule.Base == accent && rule.Accent == basis))
                    throw yaml.Error(node, "Transitions", "Each transition requires a distinct pair of terrains.");
                string atlas = ReadVisual(yaml.Required(rule, "Atlas", node, "Transitions"));
                var variants = new Dictionary<int, Brush[]>();
                if (rule.TryGetValue("Variants", out var masks))
                    foreach (var (mask, brushes) in yaml.Fields(masks, "Variants"))
                    {
                        if (!int.TryParse(mask, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                            index is < 1 or > 31 || !variants.TryAdd(index, Brushes(brushes)))
                            throw yaml.Error(brushes, "Variants", "Each atlas index must be a unique number from 1 to 31.");
                    }
                artwork._transitions.Add(new(basis, accent, atlas,
                    ReadVisual(yaml.Required(rule, "Fill", node, "Transitions")), variants));
            }
        if (fields.TryGetValue("Solid", out var solid))
            foreach (var (terrain, node) in yaml.Fields(solid, "Solid"))
                artwork._solid.Add(KnownTerrain(terrain, node), ReadVisual(node));
        if (fields.TryGetValue("Bevel", out var bevel))
        {
            var rule = yaml.Fields(bevel, "Bevel", "Terrain", "Surrounding", "Atlas");
            string terrain = Terrain(yaml.Required(rule, "Terrain", bevel, "Bevel"));
            string surrounding = Terrain(yaml.Required(rule, "Surrounding", bevel, "Bevel"));
            if (terrain == surrounding || !artwork._solid.ContainsKey(terrain))
                throw yaml.Error(bevel, "Bevel", "Choose distinct terrains and declare the paved texture in Solid.");
            artwork._bevel = new(terrain, surrounding, ReadVisual(yaml.Required(rule, "Atlas", bevel, "Bevel")));
        }
        if (fields.TryGetValue("Variations", out var variations))
            foreach (var (terrain, node) in yaml.Fields(variations, "Variations"))
            {
                artwork._variations.Add(KnownTerrain(terrain, node), ReadVariation(node, "Variations"));
            }
        if (fields.TryGetValue("Forest", out var forest))
        {
            artwork._forest = ReadVariation(forest, "Forest");
            if (artwork._forest.Brushes.Any(brush => TerrainDecoration.GroundFor(brush.Visual) != "forest"))
                throw yaml.Error(forest, "Forest.Brushes", "Expected known tree variants.");
        }
        return artwork;

        Variation ReadVariation(YamlNode node, string path)
        {
            var rule = yaml.Fields(node, path, "Chance", "Brushes");
            int chance = (int)yaml.Integer(yaml.Required(rule, "Chance", node, path), "Chance", 0, 100);
            return new(chance, Brushes(yaml.Required(rule, "Brushes", node, path)));
        }

        string Terrain(YamlNode node) => KnownTerrain(yaml.Text(node, "Terrain"), node);
        string KnownTerrain(string id, YamlNode node)
        {
            if (!locomotion.Terrains.Contains(id)) throw yaml.Error(node, "Terrain", $"Unknown terrain '{id}'.");
            return id;
        }
        string ReadVisual(YamlNode node) => Visual(yaml.Text(node, "Visual"), node);
        string Visual(string id, YamlNode node)
        {
            if (id.Length > 120 || id.Any(ch => ch is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
                throw yaml.Error(node, "Visual", "Use a resource ID consisting of lowercase letters, digits and hyphens.");
            return id;
        }
        Brush[] Brushes(YamlNode node)
        {
            var weights = yaml.Fields(node, "Brushes");
            if (weights.Count is < 1 or > 64) throw yaml.Error(node, "Brushes", "Expected 1..64 brush weights.");
            return weights.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
                new Brush(Visual(pair.Key, pair.Value), (int)yaml.Integer(pair.Value, "Weight", 1, 1000))).ToArray();
        }
    }

    public MapSource Apply(MapSource source, int seed, IReadOnlySet<GridCell>? locked = null, CancellationToken stop = default)
    {
        int width = source.Width, height = source.Height;
        var terrain = source.Terrain;
        var visual = source.Visual;
        var variants = terrain.Palette.Select(id => _variations.GetValueOrDefault(id)).ToArray();
        var solids = terrain.Palette.Select(id => _solid.GetValueOrDefault(id)).ToArray();
        int bevelTerrain = _bevel is { } bevel ? terrain.Palette.IndexOf(bevel.Terrain) : -1;
        int bevelSurrounding = _bevel is not null ? terrain.Palette.IndexOf(_bevel.Surrounding) : -1;
        var transitions = _transitions.Select(rule => (Rule: rule, Base: terrain.Palette.IndexOf(rule.Base), Accent: terrain.Palette.IndexOf(rule.Accent)))
            .Where(rule => rule.Base >= 0 && rule.Accent >= 0).ToArray();
        if (transitions.Length == 0 && variants.All(brush => brush is null) && solids.All(id => id is null)) return source;
        var ids = visual.Palette.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index, StringComparer.Ordinal);
        var palette = visual.Palette.ToList();
        int[]? cells = null;
        for (int y = 0; y < height; y++)
        {
            stop.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x, current = terrain.Cells[index];
                if (!TerrainDecoration.SupportsPlacement(source, index)) continue;
                string old = visual.Palette[visual.Cells[index]];
                if (old != terrain.Palette[current] && old != solids[current] || locked?.Contains(new(x, y)) == true) continue;
                string? chosen = current == bevelTerrain && bevelSurrounding >= 0 ? PavementBevel(x, y) : null;
                string? fill = null;
                int bestScore = 0;
                if (chosen is null)
                    foreach (var (rule, basis, accent) in transitions)
                    {
                        if (current != basis && current != accent) continue;
                        if (current == accent) fill ??= rule.Fill;
                        int score = ContactScore(x, y, current == basis ? accent : basis);
                        if (score <= bestScore) continue;
                        int mask = Corner(x, y, accent) | Corner(x + 1, y, accent) << 1 |
                            Corner(x + 1, y + 1, accent) << 2 | Corner(x, y + 1, accent) << 3;
                        int frame = mask + (current == accent ? 16 : 0);
                        if (rule.Variants.TryGetValue(frame, out var brushes))
                            chosen = Pick(brushes, TerrainDecoration.Roll((uint)seed ^ 0xC13FA9A9u, x, y));
                        else if (frame is > 0 and < 31)
                            chosen = Frame(rule.Atlas, frame);
                        else continue;
                        bestScore = score;
                    }
                if (chosen is null && variants[current] is { } variation &&
                    TerrainDecoration.Roll((uint)seed ^ 0x98B5EA3Bu, x, y) % 100 < variation.Chance &&
                    SameNeighbors(x, y, current))
                    chosen = Pick(variation.Brushes, TerrainDecoration.Roll((uint)seed ^ 0x91E10DA5u, x, y));
                chosen ??= solids[current] ?? fill;
                if (chosen is null || chosen == old) continue;
                if (!ids.TryGetValue(chosen, out int visualIndex))
                {
                    visualIndex = palette.Count;
                    ids.Add(chosen, visualIndex);
                    palette.Add(chosen);
                }
                (cells ??= visual.Cells.ToArray())[index] = visualIndex;
            }
        }
        return cells is null ? source : new(source.Id, source.IsSkirmish, width, height, terrain, new(palette, cells),
            source.Slots, source.Objects, source.CellSize, source.Origin, source.Surface, source.Decorations);

        int At(int x, int y) => terrain.Cells[Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)];
        string? PavementBevel(int x, int y)
        {
            int links = 0;
            for (int side = 0; side < Sides.Length; side++)
                if (Paved(Sides[side])) links |= 1 << side;
            int connected = BitOperations.PopCount((uint)links);
            if (connected is < 1 or > 2) return null;

            int corners = 0;
            for (int corner = 0; corner < 4; corner++)
            {
                var a = Sides[(corner + 3) & 3];
                var b = Sides[corner];
                if (At(x + a.X, y + a.Y) != bevelSurrounding || At(x + b.X, y + b.Y) != bevelSurrounding ||
                    At(x + a.X + b.X, y + a.Y + b.Y) != bevelSurrounding) continue;
                if (connected == 2 && (Paved(new(-a.X - b.X, -a.Y - b.Y)) ||
                    Paved(new(-2 * a.X, -2 * a.Y)) && Paved(new(-2 * b.X, -2 * b.Y)))) continue;
                corners |= 1 << corner;
            }
            return corners == 0 ? null : Frame(_bevel!.Atlas, corners);

            bool Paved(GridCell delta) => At(x + delta.X, y + delta.Y) == bevelTerrain;
        }
        int Corner(int x, int y, int accent)
        {
            int votes = (At(x - 1, y - 1) == accent ? 1 : 0) + (At(x, y - 1) == accent ? 1 : 0) +
                (At(x - 1, y) == accent ? 1 : 0) + (At(x, y) == accent ? 1 : 0);
            return votes >= 2 ? 1 : 0;
        }
        bool SameNeighbors(int x, int y, int current)
        {
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (At(x + dx, y + dy) != current) return false;
            return true;
        }
        int ContactScore(int x, int y, int other)
        {
            int score = 0;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (At(x + dx, y + dy) == other) score += dx == 0 || dy == 0 ? 2 : 1;
            return score;
        }
    }

    public static MapLayer ConnectHighways(MapLayer visual, int width, int height, CancellationToken stop = default)
    {
        int marker = visual.Palette.IndexOf(HighwayMarker);
        int wideMarker = visual.Palette.IndexOf(WideHighwayMarker);
        int markedMarker = visual.Palette.IndexOf(MarkedHighwayMarker);
        if (marker < 0 && wideMarker < 0 && markedMarker < 0) return visual;
        var palette = visual.Palette.ToList();
        var frames = new Dictionary<(int Marker, int Links, int Markings), int>();
        var axes = wideMarker < 0 ? [] : WideAxes();
        int[]? cells = null;
        for (int y = 0; y < height; y++)
        {
            stop.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int cell = y * width + x;
                int current = visual.Cells[cell];
                if (!IsHighway(current)) continue;
                bool wide = current == wideMarker;
                int links = 0, markings = 0;
                for (int side = 0; side < Sides.Length; side++)
                {
                    var delta = Sides[side];
                    int u = x + delta.X, v = y + delta.Y, neighbor = v * width + u;
                    if ((uint)u >= width || (uint)v >= height) continue;
                    int neighborType = visual.Cells[neighbor];
                    if (!IsHighway(neighborType)) continue;
                    links |= 1 << side;
                    if (wide && axes[cell] == (side % 2 + 1) && axes[neighbor] == axes[cell])
                        markings |= 1 << side;
                }
                var key = (current, links, markings);
                if (!frames.TryGetValue(key, out int index))
                {
                    string visualId = Frame(visual.Palette[current], links);
                    if (wide) visualId = Frame(visualId, markings);
                    index = palette.IndexOf(visualId);
                    if (index < 0)
                    {
                        index = palette.Count;
                        if (index == MapCompiler.MaximumPaletteEntries) throw new ArgumentException("Highway exceeds the map visual palette budget.");
                        palette.Add(visualId);
                    }
                    frames.Add(key, index);
                }
                (cells ??= visual.Cells.ToArray())[cell] = index;
            }
        }
        return cells is null ? visual : new(palette, cells);

        bool IsHighway(int index) => index == marker || index == wideMarker || index == markedMarker;

        byte[] WideAxes()
        {
            var spans = new byte[visual.Cells.Count];
            for (int y = 0; y < height; y++)
            {
                stop.ThrowIfCancellationRequested();
                for (int x = 0; x < width;)
                {
                    int start = y * width + x;
                    if (visual.Cells[start] != wideMarker) { x++; continue; }
                    int run = 1;
                    while (x + run < width && visual.Cells[start + run] == wideMarker) run++;
                    Array.Fill(spans, (byte)Math.Min(255, run), start, run);
                    x += run;
                }
            }
            for (int x = 0; x < width; x++)
            {
                stop.ThrowIfCancellationRequested();
                for (int y = 0; y < height;)
                {
                    int start = y * width + x;
                    if (visual.Cells[start] != wideMarker) { y++; continue; }
                    int run = 1;
                    while (y + run < height && visual.Cells[start + run * width] == wideMarker) run++;
                    int length = Math.Min(255, run);
                    for (int i = 0; i < run; i++)
                    {
                        int cell = start + i * width;
                        spans[cell] = (byte)(spans[cell] > length ? 1 : spans[cell] < length ? 2 : 0);
                    }
                    y += run;
                }
            }
            return spans;
        }
    }

    private static string Frame(string prefix, int frame) => prefix + "-" + frame.ToString("00", CultureInfo.InvariantCulture);

    internal string? ForestVariant(uint seed, int x, int y, string? fallback)
    {
        if (_forest is not { } forest) return fallback;
        if (TerrainDecoration.Roll(seed ^ 0xC6BC2796u, x, y) % 100 >= forest.Chance) return null;
        return Pick(forest.Brushes, TerrainDecoration.Roll(seed ^ 0xA0761D65u, x, y));
    }

    private static string Pick(Brush[] brushes, uint roll)
    {
        int draw = (int)(roll % brushes.Sum(brush => brush.Weight));
        foreach (var brush in brushes)
        {
            if (draw < brush.Weight) return brush.Visual;
            draw -= brush.Weight;
        }
        throw new InvalidOperationException("The tile brush palette has inconsistent weights.");
    }
}
