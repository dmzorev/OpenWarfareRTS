using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

/// <summary>Creation-time view of one YAML occurrence and the resolved starting placement.</summary>
public sealed record MechanicContext(string Definition, string Key, MapMatch Placement, GameDeclarations Declarations)
{
    public UnitTraits Traits => Placement.Map.Catalog.Traits;

    /// <summary>Resolve once against the effective map catalog, including map-specific variants.</summary>
    public int UnitType(string id) => Resolve(Placement, id, Definition, Key);

    internal static int Resolve(MapMatch placement, string id, string definition, string key)
    {
        var units = placement.Map.Catalog.Units;
        for (int i = 0; i < units.Count; i++)
            if (units[i].Id == id) return i;
        throw new InvalidDataException($"Unknown unit '{id}' for '{definition}.{key}'.");
    }
}

internal sealed record Declaration(string Module, int Version, string Definition, string Key, object Options,
    GameplayPhase Phases, Func<MechanicContext, IGameMechanic>? Create);

internal sealed class DeclarationBuilder
{
    private readonly TraitRegistry<string> _registry = new();

    internal void Register<T>(string module, int version, string name, Func<MechanicContext, T, IGameMechanic>? create,
        GameplayPhase phases = GameplayPhase.EndOfTick) where T : class, new()
    {
        if (!MatchRule.ValidId(name) || name.StartsWith('-') || name == "Inherits")
            throw new ArgumentException($"Invalid declaration name '{name}'.", nameof(name));
        _registry.Register<T>(name, (id, key, options) => new Declaration(module, version, id, key, options, phases,
            create == null ? null : context => create(context, options)), multiple: true);
    }

    internal GameDeclarations Build(IReadOnlyList<ContentSource> sources, IEnumerable<MatchRule> traitRules)
    {
        var definitions = DefinitionSet.Load(sources);
        _registry.ValidateTemplates(definitions);
        var plans = new Dictionary<string, TraitPlan<string>>(StringComparer.Ordinal);
        foreach (var (id, node) in definitions.Concrete.OrderBy(d => d.Key, StringComparer.Ordinal))
            plans.Add(id, _registry.Compile(id, ExtensionOptions.Ordered(node)));
        return new(plans, _registry.OptionTypes, traitRules);
    }
}

/// <summary>Compiled YAML declarations. Each lookup or new world gets fresh option instances.</summary>
public sealed class GameDeclarations
{
    private readonly Dictionary<string, TraitPlan<string>> _plans;
    private readonly IReadOnlyDictionary<string, Type> _types;
    private readonly string? _identity;
    internal MatchRule[] Rules { get; }

    internal GameDeclarations(Dictionary<string, TraitPlan<string>> plans, IReadOnlyDictionary<string, Type> types, IEnumerable<MatchRule> traitRules)
    {
        _plans = plans;
        _types = types;
        var entries = Bind().ToArray();
        var mechanics = entries.GroupBy(e => e.Module).Select(group =>
            new MatchRule(group.Key, group.First().Version, "mechanics", Fingerprint(group)));
        Rules = traitRules.Concat(mechanics).ToArray();
        if (Rules.Length > 0) _identity = MatchRule.Fingerprint(Rules);
    }

    public JsonObject Schema() => ContentSchema.Generate(_types);

    public T Get<T>(string definition, string key) where T : class
    {
        if (_plans.TryGetValue(definition, out var plan))
            foreach (var entry in plan.Create(definition).All<Declaration>())
                if (entry.Key == key && entry.Options is T value) return value;
        throw new ArgumentException($"Expected {typeof(T).Name} at '{definition}.{key}'.");
    }

    private IEnumerable<Declaration> Bind() => _plans.SelectMany(p => p.Value.Create(p.Key).All<Declaration>())
        .OrderBy(e => e.Module, StringComparer.Ordinal)
        .ThenBy(e => e.Definition, StringComparer.Ordinal)
        .ThenBy(e => e.Key, StringComparer.Ordinal);

    internal GameplayRegistration<IEndOfTickRule>? ForWorld(MapMatch placement)
    {
        if (_identity == null) return null;
        // Called once per CreateWorld. Resolve references before allocating simulation resources.
        var instances = new List<(GameplayPhase Phases, IGameMechanic Instance)>();
        foreach (var entry in Bind())
        {
            if (entry.Create == null) continue;
            var context = new MechanicContext(entry.Definition, entry.Key, placement, this);
            instances.Add((entry.Phases, entry.Create(context) ??
                throw new InvalidOperationException($"Null mechanic at '{entry.Definition}.{entry.Key}'.")));
        }
        var group = new MechanicGroup(instances);
        // Effective map variants can share physical stats but inherit traits from different base types.
        var catalog = placement.Map.Catalog;
        string identity = catalog.Traits.Fingerprints.Count == 0 ? _identity : _identity + catalog.Summary.Fingerprint;
        return new(identity, 1, () => group);
    }

    private static string Fingerprint(IEnumerable<Declaration> entries)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        foreach (var entry in entries)
        {
            writer.Write(entry.Definition);
            writer.Write(entry.Key);
            // Preserve the original boolean encoding for data and end-of-tick rules.
            if (entry.Phases == GameplayPhase.EndOfTick) writer.Write(entry.Create != null);
            else { writer.Write((byte)2); writer.Write((int)entry.Phases); }
            ExtensionOptions.WriteOption(writer, entry.Options);
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }
}
