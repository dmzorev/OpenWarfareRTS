using Frent;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Core.Transport;

internal enum CargoApproach { Approaching, Ready, Blocked }

internal interface ITransportWorld
{
    long Tick { get; }
    IEnumerable<Entity> Recipients(WorldCommand command);
    bool TryGetEntity(EntityId id, out Entity entity);
    Entity GetEntity(EntityId id);
    UnitDefinition TypeOf(Entity entity);
    TransportDefinition? TransportOf(Entity entity);
    bool IsUnderConstruction(Entity entity);
    bool CanBePickedUp(Entity entity);
    CargoApproach PrepareCargoTransfer(Entity carrier, WorldPosition ground, BodyShape cargoBody, CargoTransferPlan plan);
    bool CargoWorkComplete(Entity carrier, int ticks);
    void FinishCargoTransfer(Entity carrier);
    bool CanBoardTransport(Entity carrier);
    bool CanRequestBoarding(Entity carrier);
    bool BoardingRequestCurrent(Entity passenger, Entity carrier);
    bool PrepareBoardingLanding(Entity passenger, Entity carrier, int range, out WorldPosition approach);
    bool ApproachTransport(Entity passenger, Entity carrier, int range, WorldPosition goal);
    bool PrepareUnloadLanding(Entity carrier, WorldPosition destination);

    void IssueOrder(EntityId actor, UnitOrder order, bool queued);
    bool TrySetTarget(EntityId actor, WorldPosition position);
    void Halt(EntityId actor);
    void ChangeOwner(EntityId actor, uint owner);
    void RemoveEntity(EntityId actor);

    void EnsureMotionIndex();
    bool TryFindExitPlacement(int type, WorldPosition origin, int radius, out WorldPosition exit, UnitDefinition? carrier, EntityId cargoCarrier = default);
    void PassengerBoarded(EntityId actor);
    void PlacePassenger(EntityId actor, WorldPosition exit, FacingDirection? facing = null);
    void Emit(WorldEvent value);
}
