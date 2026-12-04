using DeclarativeContent;

namespace OpenWarfareRTS.Content;

/// <summary>Names shared by unit Health and weapon Versus declarations.</summary>
public sealed class ArmorCatalog
{
    internal static ArmorCatalog Empty { get; } = new(new(StringComparer.Ordinal), null);
    private readonly HashSet<string> _types;
    public string? Default { get; }

    private ArmorCatalog(HashSet<string> types, string? defaultType)
    { _types = types; Default = defaultType; }

    public static ArmorCatalog Load(IEnumerable<ContentSource> sources)
    {
        var types = new HashSet<string>(StringComparer.Ordinal);
        (Source Origin, string Name)? defaultType = null;
        foreach (var source in sources)
        {
            var yaml = new MapYaml(source);
            var root = yaml.Root();
            var fields = yaml.Fields(root, source.Name, "Types", "Default");
            var items = yaml.Items(yaml.Required(fields, "Types", root, source.Name), "Types");
            foreach (var item in items)
            {
                string name = yaml.Text(item, "Types");
                if (!types.Add(name)) throw yaml.Error(item, "Types", $"Duplicate armor type '{name}'.");
            }
            if (fields.TryGetValue("Default", out var node))
            {
                if (defaultType.HasValue) throw yaml.Error(node, "Default", "Declare only one default armor type.");
                defaultType = (yaml.Location(node), yaml.Text(node, "Default"));
            }
        }
        if (defaultType is { } entry && !types.Contains(entry.Name))
            throw new ContentException(entry.Origin, "Default", $"Unknown armor type '{entry.Name}'.");
        return new(types, defaultType?.Name);
    }

    internal void Require(string name, ContentNode node, string path)
    {
        if (!_types.Contains(name)) throw node.Error(path, $"Unknown armor type '{name}'.");
    }
}
