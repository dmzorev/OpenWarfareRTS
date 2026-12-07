namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Movement profiles and per-unit-type indices supplied by the game; navigation does not know UnitDefinition.</summary>
public sealed class NavigationProfiles
{
    internal const int MaximumCount = 32;

    public Locomotor[] Profiles { get; }
    public int[] ProfileByType { get; }
    public bool UseClearance { get; }
    public bool UseWeighted { get; }

    public NavigationProfiles(Locomotor[] profiles, int[] profileByType, bool useClearance, bool useWeighted)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(profileByType);
        if (profiles.Length > MaximumCount) throw new ArgumentException($"Navigation expects 0..{MaximumCount} profiles.", nameof(profiles));
        if (profileByType.Length == 0) throw new ArgumentException("At least one unit type is required.", nameof(profileByType));
        Profiles = profiles;
        ProfileByType = profileByType;
        UseClearance = useClearance;
        UseWeighted = useWeighted && profiles.Length > 0;
    }

    public static NavigationProfiles Build(NavigationGrid grid,
        IReadOnlyList<(Locomotor Locomotor, bool Aircraft, bool HasFootprint)> types, int maxFootprintTerrain)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(types);
        int maximum = Math.Max(grid.MaximumTerrain, maxFootprintTerrain);
        bool useClearance = grid.HasGeometry || grid.CellSize < 514 || types.Any(t => !t.Aircraft && !t.HasFootprint &&
            (t.Locomotor.Body != BodyShape.Default || t.Locomotor.MaximumDepth != int.MaxValue));
        foreach (var type in types)
            if (!type.Aircraft && !type.HasFootprint && type.Locomotor.Rules.Count <= maximum)
                throw new ArgumentException("Unit locomotor does not define every terrain in this grid.");

        Locomotor[] profiles = [];
        if (useClearance || maximum != 0 || grid.HasTerrain || types.Any(t => !t.Aircraft && t.Locomotor.Rules[0] != TerrainRule.Ground))
        {
            profiles = types.Where(t => !t.HasFootprint && !t.Aircraft).Select(t => t.Locomotor)
                .GroupBy(p => p.NavigationKey, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g =>
                {
                    var first = g.First();
                    if (g.Any(p => !p.Rules.SequenceEqual(first.Rules) || p.MaximumDepth != first.MaximumDepth))
                        throw new ArgumentException("Conflicting locomotors share an ID.");
                    return first;
                }).ToArray();
        }

        int[] indices = types.Select(t => t.Aircraft ? -1 : Math.Max(0, Array.FindIndex(profiles, p => p.NavigationKey == t.Locomotor.NavigationKey))).ToArray();
        return new(profiles, indices, useClearance, profiles.Length > 0);
    }
}
