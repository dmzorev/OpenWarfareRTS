using System.Collections.ObjectModel;
using DeclarativeContent;

namespace OpenWarfareRTS.Content;

/// <summary>One installed game mode declared in <c>mods.yaml</c>.</summary>
public sealed record ModDefinition(string Id, string Title, string Description, string Manifest);

/// <summary>Installed mods and the launch default; paths are relative to the content root.</summary>
public sealed class ModCatalog
{
    public const string FileName = "mods.yaml";

    private readonly Dictionary<string, ModDefinition> _byId;

    public string Title { get; }
    public string Default { get; }
    public ReadOnlyCollection<ModDefinition> Mods { get; }

    private ModCatalog(string title, string @default, ModDefinition[] mods)
    {
        Title = title;
        Default = @default;
        Mods = Array.AsReadOnly(mods);
        _byId = mods.ToDictionary(mod => mod.Id, StringComparer.Ordinal);
    }

    public ModDefinition Require(string id) =>
        _byId.TryGetValue(id, out var mod) ? mod : throw new ContentException(
            new(FileName, 1, 1), "Mods", $"Unknown mod '{id}'. Declared: {string.Join(", ", _byId.Keys.Order(StringComparer.Ordinal))}.");

    public bool TryGet(string id, out ModDefinition mod) => _byId.TryGetValue(id, out mod!);

    public static ModCatalog Load(ContentFiles files, string filename = FileName)
    {
        var source = files.Read(filename);
        var yaml = new MapYaml(source);
        var root = yaml.Root();
        var fields = yaml.Fields(root, filename, "Version", "Title", "Default", "Mods");
        yaml.Integer(yaml.Required(fields, "Version", root, filename), "Version", 1, 1);
        string title = yaml.Text(yaml.Required(fields, "Title", root, filename), "Title");
        string @default = yaml.Text(yaml.Required(fields, "Default", root, filename), "Default");
        var declarations = yaml.Fields(yaml.Required(fields, "Mods", root, filename), "Mods");
        if (declarations.Count == 0) throw yaml.Error(fields["Mods"], "Mods", "At least one mod must be declared.");
        var mods = new List<ModDefinition>();
        foreach (var (id, node) in declarations)
        {
            if (!ValidId(id)) throw yaml.Error(node, "Mods." + id, "Mod IDs use letters, digits, '-' and '_' and start with a letter or digit.");
            var entry = yaml.Fields(node, "Mods." + id, "Title", "Description", "Manifest");
            string modTitle = yaml.Text(yaml.Required(entry, "Title", node, "Mods." + id), "Mods." + id + ".Title");
            string description = entry.TryGetValue("Description", out var descriptionNode)
                ? yaml.Text(descriptionNode, "Mods." + id + ".Description") : "";
            string manifest = yaml.Text(yaml.Required(entry, "Manifest", node, "Mods." + id), "Mods." + id + ".Manifest");
            try { manifest = ContentFiles.Normalize(manifest); }
            catch (ArgumentException error) { throw yaml.Error(entry["Manifest"], "Mods." + id + ".Manifest", error.Message); }
            if (!manifest.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) &&
                !manifest.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                throw yaml.Error(entry["Manifest"], "Mods." + id + ".Manifest", "Expected a YAML manifest file.");
            try { files.Read(manifest); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { throw yaml.Error(entry["Manifest"], "Mods." + id + ".Manifest", error.Message); }
            mods.Add(new(id, modTitle, description, manifest));
        }
        if (!mods.Any(mod => mod.Id == @default))
            throw yaml.Error(fields["Default"], "Default", $"Default mod '{@default}' is not declared.");
        return new(title, @default, mods.ToArray());
    }

    private static bool ValidId(string id) => id.Length > 0 && (char.IsAsciiLetterOrDigit(id[0])) &&
        id.All(value => char.IsAsciiLetterOrDigit(value) || value is '-' or '_');
}
