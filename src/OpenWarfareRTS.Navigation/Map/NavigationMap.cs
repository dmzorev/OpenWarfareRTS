namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Map and locomotor queries for one traversable surface.</summary>
public sealed class NavigationMap(NavigationGrid grid, NavigationProfiles profiles, int workers = 1,
    int fieldsPerTick = 2, int cachedFields = 8, bool reverseJobs = false,
    Func<IGridPathfinder>? createPathfinder = null, bool useCoarseCorridors = false)
{
    internal TerrainRoutePlanner Planner { get; } =
        new(grid, profiles, workers, fieldsPerTick, cachedFields, reverseJobs, createPathfinder, useCoarseCorridors);

    private GlobalWalkingPlanner? _walking;
    internal GlobalWalkingPlanner Walking => _walking ??= new(Grid);

    public NavigationGrid Grid => Planner.Grid;
    public int BuiltFields => Planner.BuiltFields;
    public int VisitedCells => Planner.VisitedCells;
    public double BuildMilliseconds => Planner.BuildMilliseconds;
    public int GroupBuilds => Planner.GroupBuilds;
    public int GroupVisitedCells => Planner.GroupVisitedCells;

    public void UpdateGrid(NavigationGrid replacement)
    {
        Planner.SetGrid(replacement);
        _walking = null;
    }

    public bool CanStop(int unitType, Locomotor locomotor, WorldPosition point) =>
        Planner.Resolver(unitType, locomotor).CanStop(point);

    public bool CanReach(int unitType, Locomotor locomotor, WorldPosition from, WorldPosition to, CancellationToken token = default) =>
        Planner.Resolver(unitType, locomotor).CanReach(from, to, token);

    public bool ResolveDestination(int unitType, Locomotor locomotor, WorldPosition from, WorldPosition requested,
        out WorldPosition destination, CancellationToken token = default) =>
        Planner.Resolver(unitType, locomotor).Resolve(from, requested, out destination, token);

    /// <summary>Finds the nearest reachable stop within the given world-space radius of the requested point.</summary>
    public bool ResolveDestinationWithin(int unitType, Locomotor locomotor, WorldPosition from, WorldPosition requested,
        int radius, Func<WorldPosition, bool> accept, out WorldPosition destination, CancellationToken token = default) =>
        Planner.Resolver(unitType, locomotor).ResolveWithin(from, requested, radius, accept, out destination, token);

    public bool SupportsSnapshot => Planner.SupportsSnapshot;
    /// <summary>Transfers routing state for the current grid. Restore the effective grid before reading this section.</summary>
    public void Snapshot(RuntimeArchive archive) => Planner.Snapshot(archive);
    public void WriteState(BinaryWriter writer) => Planner.WriteState(writer);
    public void WriteGroupState(BinaryWriter writer) => Planner.WriteGroupState(writer);
    public bool HasAnchoredGroups => Planner.HasAnchoredGroups;
    public void SnapshotAnchoredGroups(RuntimeArchive archive) => Planner.SnapshotAnchoredGroups(archive);
}
