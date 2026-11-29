namespace OpenWarfareRTS.Core;

/// <summary>Builds the game-owned navigation profile map without leaking UnitDefinition into OpenWarfareRTS.Navigation.</summary>
internal static class GameplayNavigation
{
    public static NavigationProfiles Build(NavigationGrid grid, UnitDefinition[] types)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(types);
        int maximum = Math.Max(grid.MaximumTerrain, types.SelectMany(t => t.Footprint?.Cells ?? []).Max(c => (int?)c.Navigation.Terrain) ?? 0);
        bool useClearance = grid.HasGeometry || grid.CellSize < 514 || types.Any(t => t.Flight is null && t.Footprint is null &&
            (t.Body != BodyShape.Default || t.Locomotor.MaximumStep != int.MaxValue ||
                t.Locomotor.MaximumSlope != int.MaxValue || t.Locomotor.MaximumDepth != int.MaxValue));
        foreach (var type in types)
            if (type.Flight is null && type.Footprint is null && type.Locomotor.Rules.Count <= maximum)
                throw new ArgumentException("Unit locomotor does not define every terrain in this grid.");

        Locomotor[] profiles = [];
        if (useClearance || maximum != 0 || grid.HasTerrain || types.Any(t => t.Flight is null && t.Locomotor.Rules[0] != TerrainRule.Ground))
        {
            profiles = types.Where(t => t.Footprint is null && t.Flight is null).Select(t => t.Locomotor)
                .GroupBy(p => p.NavigationKey, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g =>
                {
                    var first = g.First();
                    if (g.Any(p => !p.Rules.SequenceEqual(first.Rules) || p.MaximumDepth != first.MaximumDepth ||
                        p.MaximumSlope != first.MaximumSlope || p.MaximumStep != first.MaximumStep))
                        throw new ArgumentException("Conflicting locomotors share an ID.");
                    return first;
                }).ToArray();
        }

        int[] indices = types.Select(t => t.Flight is not null ? -1 : Math.Max(0, Array.FindIndex(profiles, p => p.NavigationKey == t.Locomotor.NavigationKey))).ToArray();
        return new(profiles, indices, useClearance, profiles.Length > 0);
    }

    public static Func<IGridPathfinder>? CreatePathfinder(GameplayRegistration<IGridPathfinder>? registration) =>
        registration is null ? null : () => registration.Create();
}
