using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DeclarativeContent;

namespace OpenWarfareRTS.Content;

/// <summary>Custom traits join the built-in registry before template validation and inheritance checks.</summary>
public sealed class UnitTraitRegistry
{
    private readonly Dictionary<string, Action<TraitRegistry<string>>> _registrations = new(StringComparer.Ordinal);

    public void Register<T>(string module, int version, string name, bool multiple, params string[] requires)
        where T : class, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.StartsWith('-') || name.Contains('@') || name == "Inherits")
            throw new ArgumentException($"Reserved trait name '{name}'.", nameof(name));
        var dependencies = requires.ToArray();
        _registrations.Add(name, registry => registry.Register<T>(name,
            (id, key, options) => new BoundTrait(module, version, options,
                node => Options.Bind<T>(node, $"{id}.{key}")), multiple, requires: dependencies));
    }

    internal void Install(TraitRegistry<string> registry)
    {
        foreach (var install in _registrations.Values) install(registry);
    }

    internal ContentNode OrderOptions(ContentNode definition)
    {
        // Only sort extension settings. The order of built-in traits and their fields may be significant.
        Dictionary<string, ContentNode>? fields = null;
        foreach (var (key, node) in definition.Fields!)
        {
            int suffix = key.IndexOf('@');
            if (!_registrations.ContainsKey(suffix < 0 ? key : key[..suffix])) continue;
            fields ??= new(definition.Fields, StringComparer.Ordinal);
            fields[key] = ExtensionOptions.Ordered(node);
        }
        return fields == null ? definition : definition with { Fields = fields };
    }

    internal sealed record BoundTrait(string Module, int Version, object Value, Func<ContentNode, object> Bind);
}

public sealed record UnitTraitFingerprint(string Module, int Version, string Digest);

/// <summary>Typed settings by catalog index and full trait key. Resolve once when building a mechanic.</summary>
public sealed class UnitTraits
{
    private sealed record Entry(string Key, Type Type, ContentNode Node, Func<ContentNode, object> Bind);
    private readonly int[] _bases = [];
    private readonly Entry[][] _entries;
    private readonly IReadOnlyDictionary<string, Type> _schema;
    public IReadOnlyList<UnitTraitFingerprint> Fingerprints { get; }

    internal UnitTraits(IReadOnlyDictionary<string, Type> schema,
        int count, IEnumerable<(string Id, ContentNode Node, TraitSet Traits)>? definitions)
    {
        _schema = schema;
        _entries = new Entry[count][];
        if (definitions == null)
        {
            Array.Fill(_entries, Array.Empty<Entry>());
            Fingerprints = [];
            return;
        }
        var values = new List<(string Unit, string Key, UnitTraitRegistry.BoundTrait Trait)>();
        int index = 0;
        foreach (var (id, node, traits) in definitions)
        {
            var entries = new List<Entry>();
            foreach (var item in traits.Entries.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                if (item.Value is not UnitTraitRegistry.BoundTrait trait) continue;
                values.Add((id, item.Key, trait));
                entries.Add(new(item.Key, trait.Value.GetType(), node.Fields![item.Key], trait.Bind));
            }
            _entries[index++] = entries.ToArray();
        }

        var fingerprints = new List<UnitTraitFingerprint>();
        foreach (var group in values.GroupBy(v => v.Trait.Module).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            foreach (var (unit, key, trait) in group)
            {
                writer.Write(unit);
                writer.Write(key);
                ExtensionOptions.WriteOption(writer, trait.Value);
            }
            fingerprints.Add(new(group.Key, group.First().Trait.Version,
                Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)))));
        }
        Fingerprints = fingerprints.AsReadOnly();
    }

    private UnitTraits(UnitTraits source, IEnumerable<int> bases)
    {
        _schema = source._schema;
        Fingerprints = source.Fingerprints;
        var added = bases.ToArray();
        _bases = [..source._bases, ..added];
        _entries = [..source._entries, ..added.Select(index => source._entries[index])];
    }

    internal void WriteIdentity(BinaryWriter writer)
    {
        if (Fingerprints.Count == 0) return;
        writer.Write("unit-traits.v1");
        writer.Write(Fingerprints.Count);
        foreach (var rule in Fingerprints)
        {
            writer.Write(rule.Module);
            writer.Write(rule.Version);
            writer.Write(rule.Digest);
        }
        writer.Write(_bases.Length);
        foreach (int index in _bases) writer.Write(index);
    }

    internal UnitTraits WithVariants(IEnumerable<int> bases) => new(this, bases);

    /// <summary>Editor schema for Rules, including built-in traits.</summary>
    public JsonObject Schema() => ContentSchema.Generate(_schema);

    /// <summary>Custom occurrences in catalog order, including inherited keys on effective map variants.</summary>
    public IEnumerable<(int UnitType, string Key)> Keys()
    {
        for (int type = 0; type < _entries.Length; type++)
            foreach (var entry in _entries[type]) yield return (type, entry.Key);
    }

    public bool TryGet<T>(int unitType, string key, [NotNullWhen(true)] out T? options) where T : class
    {
        foreach (var entry in _entries[unitType])
            if (entry.Key == key)
            {
                options = entry.Bind(entry.Node) as T ?? throw new ArgumentException($"Wrong option type for '{key}'.");
                return true;
            }
        options = null;
        return false;
    }

    public T Get<T>(int unitType, string key) where T : class => TryGet<T>(unitType, key, out var value)
        ? value : throw new ArgumentException($"Unit type {unitType} has no trait '{key}'.");

    public IEnumerable<(string Key, T Options)> All<T>(int unitType) where T : class
    {
        foreach (var entry in _entries[unitType])
            if (typeof(T).IsAssignableFrom(entry.Type)) yield return (entry.Key, (T)entry.Bind(entry.Node));
    }
}
