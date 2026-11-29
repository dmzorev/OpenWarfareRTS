using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    internal TerrainRoutePlanner? NavigationDiagnostics => _navigation;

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

    private DestinationResolver Resolver(int unitType) => _navigation!.Resolver(unitType, _types[unitType].Locomotor);

    private bool StopAllowed(int unitType, WorldPosition position) =>
        _types[unitType].Flight is not null || _construction?.SiteStopClear(position, _types[unitType].Body) != false &&
        (_navigation is null ? _types[unitType].Locomotor.Rules[0].CanStop :
            TerrainGeometry.CanStop(GroundGrid(position), position, _types[unitType].Body, _types[unitType].Locomotor));

    private WorldPosition GroundPosition(WorldPosition point, int fallback, NavigationGrid? grid = null) =>
        GroundMovement.GroundPosition(point, fallback, grid ?? (_navigation is null ? null : GroundGrid(point)));
}
