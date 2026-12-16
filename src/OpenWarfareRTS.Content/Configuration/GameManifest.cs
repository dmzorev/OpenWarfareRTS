using DeclarativeContent;

namespace OpenWarfareRTS.Content;

/// <summary>Explicit source lists for a game; parsing and directory expansion happen before catalog compilation.</summary>
public sealed class GameManifest
{
    public ContentFiles Files { get; }
    public string Title { get; }
    public IReadOnlyList<ContentSource> Rules { get; }
    public IReadOnlyList<ContentSource> Terrain { get; }
    public ArmorCatalog Armor { get; }
    public IReadOnlyList<ContentSource> Weapons { get; }
    public IReadOnlyList<ContentSource> Models { get; }
    public IReadOnlyList<ContentSource> Icons { get; }
    public IReadOnlyList<ContentSource> Effects { get; }
    public IReadOnlyList<ContentSource> Mechanics { get; }
    public GameSettings Settings { get; }
    public string? TerrainArtworkPath { get; }

    private GameManifest(ContentFiles files, string title, IReadOnlyList<ContentSource> rules,
        IReadOnlyList<ContentSource> terrain, ArmorCatalog armor, IReadOnlyList<ContentSource> weapons,
        IReadOnlyList<ContentSource> models, IReadOnlyList<ContentSource> icons, IReadOnlyList<ContentSource> effects,
        IReadOnlyList<ContentSource> mechanics, GameSettings settings, string? terrainArtworkPath)
    {
        Files = files; Title = title; Rules = rules; Terrain = terrain; Armor = armor; Weapons = weapons;
        Models = models; Icons = icons; Effects = effects; Mechanics = mechanics; Settings = settings;
        TerrainArtworkPath = terrainArtworkPath;
    }

    public static GameManifest Load(string filename)
    {
        string full = Path.GetFullPath(filename);
        // A manifest installed under a content root addresses sources from that root, not from its own directory.
        for (string? directory = Path.GetDirectoryName(full); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (!File.Exists(Path.Combine(directory, ModCatalog.FileName))) continue;
            var files = ContentFiles.FromDirectory(directory);
            return Load(files, Path.GetRelativePath(directory, full).Replace('\\', '/'));
        }
        return Load(ContentFiles.FromDirectory(Path.GetDirectoryName(full)!), Path.GetFileName(full));
    }

    public static GameManifest Load(ContentFiles files, string filename = "game.yaml")
    {
        var source = files.Read(filename);
        var yaml = new MapYaml(source);
        var root = yaml.Root();
        var fields = yaml.Fields(root, filename, "Version", "Title", "Rules", "Terrain", "Armor", "Weapons", "Models", "Icons", "Effects", "Mechanics", "Settings", "TerrainArtwork");
        yaml.Integer(yaml.Required(fields, "Version", root, filename), "Version", 1, 1);
        string title = yaml.Text(yaml.Required(fields, "Title", root, filename), "Title");
        IReadOnlyList<ContentSource> Sources(string key, bool required = false)
        {
            if (!fields.TryGetValue(key, out var node))
            {
                if (required) throw yaml.Error(root, key, "Missing source list.");
                return Array.Empty<ContentSource>();
            }
            var items = yaml.Items(node, key);
            if (items.Count == 0) throw yaml.Error(node, key, "Source list must not be empty; omit optional sections instead.");
            var result = new List<ContentSource>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                try
                {
                    // Source lists are relative to the content root, not to the manifest file.
                    string path = yaml.Text(item, key);
                    foreach (var file in files.Expand([path]))
                        if (seen.Add(file.Name)) result.Add(file);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                { throw yaml.Error(item, key, error.Message); }
            }
            return result.AsReadOnly();
        }
        return new(files, title, Sources("Rules", true), Sources("Terrain"), ArmorCatalog.Load(Sources("Armor")), Sources("Weapons"),
            Sources("Models"), Sources("Icons"), Sources("Effects"), Sources("Mechanics"), GameSettings.Load(Sources("Settings")),
            fields.TryGetValue("TerrainArtwork", out var artwork) ? yaml.Text(artwork, "TerrainArtwork") : null);
    }

    public ContentSource? ReadTerrainArtwork() => TerrainArtworkPath is { } path ? Files.Read(path) : null;

    public UnitCatalog LoadUnits(IEnumerable<ContentSource>? rules = null, IEnumerable<ContentSource>? weapons = null) =>
        LoadUnits(rules, weapons, null);

    public UnitCatalog LoadUnitsWithTraits(UnitTraitRegistry traits) => LoadUnits(null, null, traits);

    private UnitCatalog LoadUnits(IEnumerable<ContentSource>? rules, IEnumerable<ContentSource>? weapons, UnitTraitRegistry? traits)
    {
        var locomotion = Terrain.Count == 0 ? null : LocomotionCatalog.Load(Terrain);
        return UnitCatalog.Load(rules ?? Rules, locomotion,
            Weapons.Count == 0 && weapons is null ? null : WeaponCatalog.Load(weapons ?? Weapons, Armor, locomotion), Armor, traits);
    }

    public ModelCatalog LoadModels() => ModelCatalog.Load(Models, Icons, Settings.Presentation.ModelOverrides);
}
