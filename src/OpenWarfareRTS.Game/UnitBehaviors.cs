using System.Security.Cryptography;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

/// <summary>Compile settings once per effective unit type and full key in each world.</summary>
public sealed record UnitTraitContext(int UnitType, string Key, MapMatch Placement, GameDeclarations Declarations)
{
    public UnitTraits Traits => Placement.Map.Catalog.Traits;

    public int ResolveUnit(string id) =>
        MechanicContext.Resolve(Placement, id, Placement.Map.Catalog.Units[UnitType].Id, Key);
}

internal sealed class UnitBehaviors
{
    internal sealed record Behavior(string Module, int Version, GameplayPhase Phases, Func<UnitTraitContext, Func<IUnitTrait>> Compile);
    internal readonly Dictionary<string, EventDefinition> Events = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, (string Key, TraitProjection Projection)> Views = new(StringComparer.Ordinal);
    internal readonly UnitCommandRegistry Commands = new();
    internal readonly Dictionary<string, Behavior> Bindings = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Source, string Id), (string Module, int Version, ActorTransformation Recipe)> _actions = [];

    internal void Add(string module, int version, ActorTransformation recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (!_actions.TryAdd((recipe.Source, recipe.Id), (module, version, recipe)))
            throw new ArgumentException($"Duplicate transformation '{recipe.Id}' on '{recipe.Source}'.");
    }

    internal ActorTransformation[] Transformations => _actions.Values.Select(v => v.Recipe).ToArray();

    private IEnumerable<(int Type, string Key, string Name, Behavior Behavior)> Active(UnitTraits traits)
    {
        if (Bindings.Count == 0) yield break;
        foreach (var (type, key) in traits.Keys())
        {
            int suffix = key.IndexOf('@');
            string name = suffix < 0 ? key : key[..suffix];
            if (Bindings.TryGetValue(name, out var behavior)) yield return (type, key, name, behavior);
        }
    }

    internal UnitTraitFactory[] Compile(MapMatch placement, GameDeclarations declarations)
    {
        if (Bindings.Count == 0) return [];
        var result = new List<UnitTraitFactory>();
        var views = Views.Values.OrderBy(v => v.Projection.Id, StringComparer.Ordinal).ToLookup(v => v.Key, v => v.Projection);
        foreach (var (type, key, _, behavior) in Active(placement.Map.Catalog.Traits))
        {
            var create = behavior.Compile(new(type, key, placement, declarations)) ??
                throw new InvalidOperationException($"Null factory for '{key}' on type {type}.");
            result.Add(new(type, behavior.Module, behavior.Version, key, behavior.Phases, create) { Views = views[key].ToArray() });
        }
        return result.ToArray();
    }

    // Extend the existing per-module digest only when concrete units or transformations use behavior.
    internal IEnumerable<MatchRule> Rules(UnitTraits traits)
    {
        foreach (var (key, projection) in Views.Values)
        {
            var parts = key.Split('@');
            if (parts.Length > 2 || parts.Any(string.IsNullOrWhiteSpace) || !Bindings.ContainsKey(parts[0]))
                throw new ArgumentException($"View '{projection.Id}' requires a stateful trait '{key}'.");
        }
        var commands = Commands.Resolve(traits, this);
        var active = Active(traits).DistinctBy(x => x.Name).OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToLookup(x => x.Behavior.Module);
        var actions = _actions.Values.OrderBy(x => x.Recipe.Source, StringComparer.Ordinal)
            .ThenBy(x => x.Recipe.Id, StringComparer.Ordinal).ToLookup(x => x.Module);
        var data = traits.Fingerprints.ToDictionary(x => x.Module);
        foreach (string module in data.Keys.Union(actions.Select(g => g.Key)).Union(commands.Select(g => g.Key)).Order(StringComparer.Ordinal))
        {
            data.TryGetValue(module, out var fingerprint);
            if (!active.Contains(module) && !actions.Contains(module) && !commands.Contains(module))
            {
                yield return new(module, fingerprint!.Version, "traits", fingerprint.Digest);
                continue;
            }

            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write("unit-lifecycle.v1");
            writer.Write(fingerprint?.Digest ?? "");
            writer.Write(active[module].Count());
            foreach (var entry in active[module])
            {
                writer.Write(entry.Name);
                writer.Write((int)entry.Behavior.Phases);
            }
            writer.Write(actions[module].Count());
            foreach (var (_, _, recipe) in actions[module])
            {
                writer.Write(recipe.Source);
                writer.Write(recipe.Id);
                writer.Write(recipe.Target);
                writer.Write(recipe.AllowRotation);
                WriteClip(writer, recipe.Before);
                WriteClip(writer, recipe.After);
            }
            if (commands.Contains(module))
            {
                writer.Write("unit-commands.v1");
                writer.Write(commands[module].Count());
                foreach (var command in commands[module])
                {
                    writer.Write(command.Id);
                    writer.Write(command.TraitKey);
                    writer.Write((int)command.Target);
                    writer.Write(command.IsOrder);
                }
            }
            int version = fingerprint?.Version ?? commands[module].FirstOrDefault()?.Version ?? actions[module].First().Version;
            yield return new(module, version, "traits",
                Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length))));
        }
    }

    private static void WriteClip(BinaryWriter writer, TransformationAnimation? clip)
    {
        writer.Write(clip != null);
        if (clip == null) return;
        writer.Write(clip.Clip);
        writer.Write(clip.Ticks);
        writer.Write(clip.Facing.HasValue);
        if (clip.Facing is { } facing)
        {
            writer.Write(facing.X);
            writer.Write(facing.Y);
        }
    }
}
