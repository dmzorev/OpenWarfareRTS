using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    internal NavigationMap? NavigationDiagnostics => _navigation;

    internal bool TryReadNavigationProgress(EntityId id, out WorldPosition position, out WorldPosition target, out bool moving)
    {
        if (TryGetEntity(id, out var actor))
        {
            position = actor.Get<SpatialState>().Position;
            ref var motion = ref actor.Get<MotionState>();
            target = motion.Target;
            moving = motion.Moving;
            return true;
        }
        position = target = default;
        moving = false;
        return false;
    }

    private bool CanReach(int unitType, WorldPosition from, WorldPosition destination, CancellationToken token) =>
        _navigation!.CanReach(unitType, _types[unitType].Locomotor, from, destination, token);

    private bool StopAllowed(int unitType, WorldPosition position) =>
        _types[unitType].Flight is not null || _construction?.SiteStopClear(position, _types[unitType].Body) != false &&
        (_navigation is null ? _types[unitType].Locomotor.Rules[0].CanStop : CanStopOnSurface(_types[unitType], position));

    private bool CanStopOnSurface(UnitDefinition type, WorldPosition position) =>
        TerrainGeometry.CanStop(GroundGrid(position), position, type.Body, type.Locomotor) ||
        _underpassNavigation is { } lower && !IsUnderpassCell(position) &&
        TerrainGeometry.CanStop(lower.Grid, position, type.Body, type.Locomotor);

    private WorldPosition GroundPosition(WorldPosition point, int fallback, NavigationGrid? grid = null) =>
        GroundMovement.GroundPosition(point, fallback, grid ?? (_navigation is null ? null : GroundGrid(point)));
}
