using Frent;

namespace OpenWarfareRTS.Core.Production;

internal interface IProductionWorld
{
    long Tick { get; }
    int Width { get; }
    int Depth { get; }
    bool TryGetEntity(EntityId id, out Entity entity);
    Entity GetEntity(EntityId id);
    bool IsConstructing(Entity actor);
    bool IsUpgrading(Entity actor);
    bool ProductEnabled(Entity actor, int product);
    GameplayConditions ReadConditions(UnitDefinition type, uint owner);
    void RebuildMotionIndex();
    bool TryFindExitPlacement(Entity producer, int type, WorldPosition origin, int radius, out WorldPosition exit);
    void ClearExit(Entity producer, WorldPosition exit);
    UnitDefinition TypeOf(Entity actor);
    int RotationOf(Entity actor);
    bool TryPlaceBuilding(int type, WorldPosition position, uint owner, int quarterTurns, out EntityId created);
    EntityId SpawnUnit(Entity producer, int type, WorldPosition position);
    bool TryProduceAircraft(Entity producer, int type, out EntityId created);
    void DispatchAircraft(EntityId terminal, int queue, long order, int carrier, int duration);
    void PlayExitAnimation(EntityId actor, int animation, int duration);
    void IssueRallyOrder(EntityId actor, WorldPosition point, EntityId target);
    void Emit(WorldEvent value);
}
