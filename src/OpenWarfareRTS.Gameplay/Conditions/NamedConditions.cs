using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

/// <summary>All required names must be present and all excluded names must be absent.</summary>
public sealed class ConditionRequirement
{
    private readonly string[] _required, _excluded;

    public ConditionRequirement(IEnumerable<string>? required = null, IEnumerable<string>? excluded = null)
    {
        _required = Names(required ?? []);
        _excluded = Names(excluded ?? []);
        if (_required.Length + _excluded.Length == 0 || _required.Intersect(_excluded, StringComparer.Ordinal).Any())
            throw new ArgumentException("Expected a nonempty condition with no name both required and excluded.");
    }

    internal bool Allows(string[] active, bool submerged = false, bool activeSonar = false,
        IOrbitalSystems? systems = null, long tick = 0, int lockLevel = 0, VeterancyDefinition? ranks = null, int experience = 0)
    {
        foreach (string name in _required)
            if (!Has(name)) return false;
        foreach (string name in _excluded)
            if (Has(name)) return false;
        return true;

        bool Has(string name) => ranks?.HasCondition(name, experience) == true || systems?.HasCondition(name, tick) == true ||
            lockLevel >= 2 && name == "radar-2" || lockLevel >= 3 && name == "radar-3" || submerged && name == "submerged" ||
            activeSonar && name == "active-sonar" || Array.BinarySearch(active, name, StringComparer.Ordinal) >= 0;
    }

    internal static string[] Names(IEnumerable<string> source)
    {
        var names = source.Order(StringComparer.Ordinal).ToArray();
        if (names.Length > 32 || names.Any(name => name is null || name.Length is < 1 or > 64 ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) ||
            names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new ArgumentException("Use up to 32 unique condition names made of ASCII letters, digits, '-' and '_'.");
        return names;
    }

    internal void Write(BinaryWriter writer)
    {
        WriteNames(writer, _required);
        WriteNames(writer, _excluded);
    }

    internal static void WriteNames(BinaryWriter writer, string[] names)
    {
        writer.Write(names.Length);
        foreach (string name in names) writer.Write(name);
    }
}

public sealed class TerrainConditionDefinition
{
    private readonly Dictionary<byte, string[]> _grants;

    public TerrainConditionDefinition(IEnumerable<KeyValuePair<byte, string[]>> grants)
    {
        _grants = grants.ToDictionary(pair => pair.Key, pair => ConditionRequirement.Names(pair.Value));
        if (_grants.Count == 0 || _grants.Values.Any(names => names.Length == 0))
            throw new ArgumentException("Expected at least one named condition per configured terrain.");
    }

    internal string[] At(byte terrain) => _grants.GetValueOrDefault(terrain) ?? [];

    internal void Write(BinaryWriter writer)
    {
        writer.Write(_grants.Count);
        foreach (var (terrain, names) in _grants.OrderBy(pair => pair.Key))
        {
            writer.Write(terrain);
            ConditionRequirement.WriteNames(writer, names);
        }
    }
}

public sealed partial class SimulationWorld
{
    private bool AllowsCondition(Frent.Entity entity, ConditionRequirement? requirement, int lockLevel = 0) =>
        requirement is null || requirement.Allows(ReadNamedConditions(entity), IsSubmerged(entity),
            entity.Has<SubmergenceState>() && entity.Get<SubmergenceState>().ActiveSonar,
            Systems(entity.Get<EntityIdentity>().Id), Tick, lockLevel, TypeOf(entity).Veterancy,
            TypeOf(entity).Veterancy == null ? 0 : entity.Get<ExperienceState>().Points);

    private string[] ReadNamedConditions(Frent.Entity entity)
    {
        if (TypeOf(entity).Definition.TerrainConditions is not { } producer || _navigation is null ||
            !IsOnMap(entity) || !GroundContact(entity)) return [];
        var point = entity.Get<SpatialState>().Position;
        return producer.At(GroundGrid(point).TerrainAt(point));
    }

    public bool MeetsCondition(EntityId id, ConditionRequirement requirement)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("Incomplete world.");
        ArgumentNullException.ThrowIfNull(requirement);
        return TryGetEntity(id, out var entity) && AllowsCondition(entity, requirement);
    }
}
