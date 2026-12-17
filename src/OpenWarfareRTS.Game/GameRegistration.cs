using System.Security.Cryptography;
using System.Text.Json;
using DeclarativeContent;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Production;

namespace OpenWarfareRTS.Game;

/// <summary>A trusted, explicitly installed extension. Registration runs once before loading unit definitions.</summary>
public interface IGameModule
{
    string Id { get; }
    int RulesVersion { get; }
    void Register(GameRegistration game);
}

/// <summary>A named conversion from host options to a request. Only the resolved request affects a match.</summary>
public sealed record MatchPreset<T>(string Id);

/// <summary>Production work per tick in each power state. Resolved once, never invoked on the tick path.</summary>
public readonly record struct ProductionRates(ProductionRate Powered, ProductionRate LowPower);

/// <summary>One factory invocation per bot, including restarts and host handovers.</summary>
public sealed record BotContext(GameMap Map, SkirmishAiProfile Profile, SkirmishStart Start, uint PlayerId, long InitialTick)
{
    public SkirmishAi CreateStandard() => Start.Create(Map.Catalog, Map.Grid, Profile, PlayerId, initialTick: InitialTick);
}

/// <summary>Immutable identity of a resolved rule. Order is significant within each slot.</summary>
public sealed record MatchRule(string Module, int Version, string Operation, string Parameters)
{
    internal const int Limit = 32;
    internal static bool ValidId(string? id) => id is { Length: > 0 and <= 96 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    internal bool IsElimination => Operation == "elimination";
    internal bool IsBot => Operation is "bot" or "bot.wrap";

    internal static void Write(Utf8JsonWriter writer, IReadOnlyList<MatchRule> rules)
    {
        writer.WriteStartArray();
        foreach (var rule in rules)
        {
            writer.WriteStartObject();
            writer.WriteString("module", rule.Module);
            writer.WriteNumber("version", rule.Version);
            writer.WriteString("operation", rule.Operation);
            writer.WriteString("parameters", rule.Parameters);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    internal static string Fingerprint(IReadOnlyList<MatchRule> rules)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) Write(writer, rules);
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }

    internal static void Validate(IReadOnlyList<MatchRule> rules)
    {
        if (rules.Count > Limit) throw new InvalidDataException("Too many match rules.");
        var modules = new Dictionary<string, int>(StringComparer.Ordinal);
        var slots = new HashSet<(string, string)>();
        string? lastTrait = null, lastMechanic = null;
        bool bot = false, production = false;
        foreach (var r in rules)
        {
            string slot = r.Operation switch
            {
                "production.wrap" => "production",
                "bot.wrap" => "bot",
                _ => r.Operation
            };
            if (!ValidId(r.Module) || r.Version <= 0 ||
                modules.TryGetValue(r.Module, out var version) && version != r.Version ||
                !slots.Add((r.Module, slot)))
                throw new InvalidDataException("Invalid or duplicate module registration.");
            modules[r.Module] = r.Version;
            if (r.IsElimination)
            {
                if (slots.Count != 1 || r.Module != "openwarfare.outcome" || r.Version != 1 ||
                    r.Parameters.Length != 0 && !ValidId(r.Parameters))
                    throw new InvalidDataException("Invalid match elimination rule.");
            }
            else if (r.IsBot)
            {
                if (bot && r.Operation == "bot" || r.Parameters.Length > 128 ||
                    r.Parameters.Any(c => c is < ' ' or > '~'))
                    throw new InvalidDataException("Invalid bot rule.");
                bot = true;
            }
            else if (r.Operation == "traits")
            {
                if (bot || lastMechanic != null || string.CompareOrdinal(lastTrait, r.Module) >= 0 ||
                    r.Parameters.Length != 64 || !r.Parameters.All(char.IsAsciiHexDigitUpper))
                    throw new InvalidDataException("Invalid unit trait rule.");
                lastTrait = r.Module;
            }
            else if (r.Operation == "mechanics")
            {
                if (bot || string.CompareOrdinal(lastMechanic, r.Module) >= 0 ||
                    r.Parameters.Length != 64 || !r.Parameters.All(char.IsAsciiHexDigitUpper))
                    throw new InvalidDataException("Invalid mechanics rule.");
                lastMechanic = r.Module;
            }
            else
            {
                if (bot || lastTrait != null || lastMechanic != null || r.Operation is not ("production" or "production.wrap") ||
                    production && r.Operation == "production" ||
                    r.Parameters.Length != 2 || r.Parameters.Any(c => c is < '0' or > '2'))
                    throw new InvalidDataException("Invalid production rule.");
                production = true;
            }
        }
    }
}

/// <summary>Only valid during the owning module's Register call. The last decorator is outermost.</summary>
public sealed partial class GameRegistration
{
    private readonly string _id;
    private readonly int _version;
    private ExtensionBuilder? _owner;
    internal GameRegistration(ExtensionBuilder owner, string id, int version) =>
        (_owner, _id, _version) = (owner, id, version);
    private ExtensionBuilder Owner => _owner ?? throw new InvalidOperationException("Registration has closed.");
    internal void Close() => _owner = null;

    public void AddPreset<T>(MatchPreset<T> preset, Func<GameMap, T, MatchRequest> create)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(create);
        if (!MatchRule.ValidId(preset.Id) || !Owner.Presets.TryAdd(preset.Id, create))
            throw new ArgumentException($"Invalid or duplicate match preset '{preset.Id}'.", nameof(preset));
    }

    /// <summary>Register typed options in unit Rules. Dependencies must occur on the same concrete unit.</summary>
    public void AddUnitTrait<T>(string name, bool multiple = false, params string[] requires) where T : class, new()
    {
        if (!MatchRule.ValidId(name) || requires.Any(required => !MatchRule.ValidId(required)))
            throw new ArgumentException($"Invalid trait name or dependency for '{name}'.");
        (Owner.UnitTraits ??= new()).Register<T>(_id, _version, name, multiple, requires);
    }

    /// <summary>Compile a fresh instance factory per unit type, key and world. Zero phases selects lifecycle callbacks only.</summary>
    public void AddUnitTrait<T>(string name, Func<UnitTraitContext, T, Func<IUnitTrait>> compile,
        GameplayPhase phases = 0, bool multiple = false, params string[] requires) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(compile);
        if (phases != 0) IPhasedGameplayRule.Validate(phases);
        AddUnitTrait<T>(name, multiple, requires);
        Owner.Behaviors.Bindings.Add(name, new(_id, _version, phases,
            context => compile(context, context.Traits.Get<T>(context.UnitType, context.Key))));
    }

    /// <summary>Expose a named unit replacement to commands and GameplayTick.TryTransform.</summary>
    public void AddTransformation(ActorTransformation recipe) => Owner.Behaviors.Add(_id, _version, recipe);

    /// <summary>Register an optional YAML victory rule. Only one concrete occurrence may be active.</summary>
    public void AddVictoryCondition<T>(string name, Func<MechanicContext, T, VictoryCondition> compile) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(compile);
        Owner.Declarations.Register<T>(_id, _version, name, null, victory: compile);
    }

    /// <summary>Register reusable data in the manifest's Mechanics sources.</summary>
    public void AddDeclaration<T>(string name) where T : class, new() =>
        Owner.Declarations.Register<T>(_id, _version, name, null);

    /// <summary>Each concrete YAML occurrence creates a separate end-of-tick rule per world.</summary>
    public void AddMechanic<T>(string name, Func<MechanicContext, T, IGameMechanic> create) where T : class, new() =>
        AddMechanic(name, GameplayPhase.EndOfTick, create);

    /// <summary>One instance per occurrence and world, shared across the requested phases.</summary>
    public void AddMechanic<T>(string name, GameplayPhase phases, Func<MechanicContext, T, IGameMechanic> create)
        where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(create);
        IPhasedGameplayRule.Validate(phases);
        Owner.Declarations.Register(_id, _version, name, create, phases);
    }

    public void ReplaceProductionRate(ProductionRates rates) =>
        Owner.Rates.Add(new(_id, _version, "production", ""), _ => rates);

    public void DecorateProductionRate(Func<ProductionRates, ProductionRates> decorate) =>
        Owner.Rates.Add(new(_id, _version, "production.wrap", ""), decorate);

    /// <summary>Parameters identify all behavior-affecting factory settings in a stable ASCII representation.</summary>
    public void ReplaceBot(Func<BotContext, ISkirmishPlanner> create, string parameters = "")
    {
        ArgumentNullException.ThrowIfNull(create);
        Owner.Bots.Add(new(_id, _version, "bot", parameters ?? throw new ArgumentNullException(nameof(parameters))), _ => create);
    }

    public void DecorateBot(Func<BotContext, ISkirmishPlanner, ISkirmishPlanner> decorate, string parameters = "")
    {
        ArgumentNullException.ThrowIfNull(decorate);
        Owner.Bots.Add(new(_id, _version, "bot.wrap", parameters ?? throw new ArgumentNullException(nameof(parameters))),
            next => context => decorate(context, next(context) ?? throw new InvalidOperationException("Null inner bot.")));
    }
}

internal sealed class ExtensionBuilder
{
    internal sealed class Slot<T>
    {
        private readonly List<(MatchRule Rule, Func<T, T> Apply)> _steps = [];
        internal void Add(MatchRule rule, Func<T, T> apply)
        {
            ArgumentNullException.ThrowIfNull(apply);
            if (_steps.Any(s => s.Rule.Module == rule.Module))
                throw new InvalidOperationException($"Module '{rule.Module}' already configured this rule.");
            if (rule.Operation.EndsWith(".wrap", StringComparison.Ordinal)) _steps.Add((rule, apply));
            else
            {
                if (_steps.Any(s => s.Rule.Operation == rule.Operation))
                    throw new InvalidOperationException($"Conflicting replacements for '{rule.Operation}'.");
                _steps.Insert(0, (rule, apply));
            }
        }

        internal T Resolve(T value, List<MatchRule> rules, Func<T, string>? describe = null)
        {
            foreach (var (rule, apply) in _steps)
            {
                value = apply(value);
                rules.Add(describe == null ? rule : rule with { Parameters = describe(value) });
            }
            return value;
        }
    }

    internal readonly Dictionary<string, Delegate> Presets = new(StringComparer.Ordinal);
    internal readonly Slot<ProductionRates> Rates = new();
    internal readonly Slot<Func<BotContext, ISkirmishPlanner>> Bots = new();

    internal UnitTraitRegistry? UnitTraits;
    internal readonly PresentationBuilder Presentation = new();
    internal readonly UnitBehaviors Behaviors = new();
    internal readonly DeclarationBuilder Declarations = new();

    internal GameExtensions Build(IReadOnlyList<ContentSource> sources, UnitTraits traits)
    {
        var rules = new List<MatchRule>();
        var rate = Rates.Resolve(new(ProductionRate.Normal, ProductionRate.Half), rules, r =>
        {
            if (!Enum.IsDefined(r.Powered) || !Enum.IsDefined(r.LowPower))
                throw new InvalidOperationException("Invalid production rates.");
            return FormattableString.Invariant($"{(byte)r.Powered}{(byte)r.LowPower}");
        });
        var production = rules.ToArray();
        var declarations = Declarations.Build(sources, Behaviors.Rules(traits));
        rules.AddRange(declarations.Rules);
        var simulation = rules.ToArray();
        var factory = Bots.Resolve(context => context.CreateStandard(), rules);
        MatchRule.Validate(rules);
        // Gameplay already hashes the rule ID and resolved rates. Include the whole production chain in that ID.
        ProductionRateRule? policy = production.Length == 0 ? null : new(
            MatchRule.Fingerprint(production), 1,
            low => low ? rate.LowPower : rate.Powered);
        return new(Presets, simulation, rules.ToArray(), policy, factory, declarations, Behaviors, Presentation.Build(Behaviors.Events));
    }
}

internal sealed record GameExtensions(IReadOnlyDictionary<string, Delegate> Presets, MatchRule[] SimulationRules,
    MatchRule[] Rules, ProductionRateRule? Production, Func<BotContext, ISkirmishPlanner> CreateBot,
    GameDeclarations Declarations, UnitBehaviors Behaviors, MatchPresentation Presentation);
