namespace OpenWarfareRTS.Core;

/// <summary>Builds the game-owned navigation profile map without leaking UnitDefinition into OpenWarfareRTS.Navigation.</summary>
internal static class GameplayNavigation
{
    public static NavigationProfiles Build(NavigationGrid grid, UnitDefinition[] types) =>
        NavigationProfiles.Build(grid, types.Select(t => (t.Locomotor, t.Flight is not null, t.Footprint is not null)).ToArray(),
            types.SelectMany(t => t.Footprint?.Cells ?? []).Max(c => (int?)c.Navigation.Terrain) ?? 0);

    public static Func<IGridPathfinder>? CreatePathfinder(GameplayRegistration<IGridPathfinder>? registration) =>
        registration is null ? null : () => registration.Create();
}
