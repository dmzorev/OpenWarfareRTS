namespace OpenWarfareRTS.Core;

public enum ExperienceSource { Kill, Damage, Healing, Ability, Distance, Tick }

public sealed record ExperienceRule(ExperienceSource On, int Amount, int Every = 1, string? Ability = null);

public sealed record DamageModifier(int Dealt = 100, int Received = 100, ConditionRequirement? Condition = null);

/// <summary>Thresholds are exclusive. All names below the current experience remain active.</summary>
public sealed class VeterancyDefinition
{
    private readonly Dictionary<string, int> _levels;
    internal readonly ExperienceRule[] Rules;
    internal readonly bool Passive;
    internal readonly bool NeedsProgress;
    public IReadOnlyDictionary<string, int> Levels { get; }

    public VeterancyDefinition(IReadOnlyDictionary<string, int> levels, IEnumerable<ExperienceRule>? rules = null)
    {
        _levels = new(StringComparer.Ordinal);
        foreach (var name in ConditionRequirement.Names(levels.Keys))
        {
            if (levels[name] is < 0 or int.MaxValue) throw new ArgumentException("Expected a reachable, nonnegative experience threshold.");
            _levels.Add(name, levels[name]);
        }
        Levels = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(_levels);
        Rules = rules?.ToArray() ?? [];
        if (_levels.Count == 0 || Rules.Length > 32 || Rules.Any(r => !Enum.IsDefined(r.On) || r.Amount <= 0 ||
            r.Every <= 0 || r.Ability != null && r.On != ExperienceSource.Ability))
            throw new ArgumentException("Veterancy requires levels and up to 32 valid experience rules with positive Amount and Every.");
        Passive = Rules.Any(r => r.On is ExperienceSource.Tick or ExperienceSource.Distance);
        NeedsProgress = Rules.Any(r => r.Every > 1);
    }

    public bool HasCondition(string name, int experience) => _levels.TryGetValue(name, out int limit) && experience > limit;

    /// <summary>Highest active threshold and the first point that will unlock the next one.</summary>
    public (string? Rank, int? Next) Progress(int experience)
    {
        string? rank = null;
        int previous = -1;
        int? next = null;
        foreach (var (name, threshold) in _levels)
        {
            if (experience > threshold)
            {
                if (threshold > previous) { rank = name; previous = threshold; }
            }
            else if (next == null || threshold < next.Value - 1) next = threshold + 1;
        }
        return (rank, next);
    }

    internal void Write(BinaryWriter writer)
    {
        writer.Write(_levels.Count);
        foreach (var (name, threshold) in _levels) { writer.Write(name); writer.Write(threshold); }
        writer.Write(Rules.Length);
        foreach (var rule in Rules)
        {
            writer.Write((int)rule.On); writer.Write(rule.Amount); writer.Write(rule.Every); writer.Write(rule.Ability ?? "");
        }
    }
}
