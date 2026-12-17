using Frent;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core.Orders;

// Indices and Frent handles are borrowed for a synchronous call. Persist only domain IDs.
internal interface IOrderActors
{
    long Tick { get; }
    bool Purchase(EntityId actor, int price, string? pool);
    int TickRate { get; }
    int Count { get; }
    bool HasObservers { get; }
    bool HasRadarTracks { get; }
    Entity this[int index] { get; }
    bool TryIndex(EntityId id, out int index);
    bool TryGetEntity(EntityId id, out Entity entity);
    UnitDefinition TypeOf(Entity actor);
    bool HasEquipment(EntityId id, string equipment);
    bool IsOnMap(Entity entity);
    bool IsVisible(uint viewer, EntityId id);
    bool Locate(uint viewer, EntityId target, long reference, out ContactKnowledge contact, out EntityId visible);
    UnitDefinition TypeAt(int index);
    bool AreAllied(uint first, uint second);
    long ActorDistanceSquared(Entity actor, Entity target);
    void Emit(WorldEvent value);
    void EmitCustom<T>(SimulationEvent<T> channel, EntityId source, T payload) where T : unmanaged;
}

internal interface IOrderMovement
{
    bool SetTarget(int index, WorldPosition position, bool requireMove = false, bool preservePursuitRoute = false, bool keepGroupSlot = false);
    bool StopAllowed(int type, WorldPosition position);
    bool TransitMove(int index, WorldPosition goal, out bool waiting);
    bool ResumeJourney(int index, EntityId id);
    void CancelJourney(EntityId id);
    bool ShouldWaitForBridgeMove(int index, WorldPosition goal);
    void WaitForBridgeMove(int index, WorldPosition goal);
    bool HasJourney(EntityId id);
    bool HasBridges { get; }
    bool AdvanceQueuedGroupMove(int index, Entity actor, ref OrderState orders);
    bool UsesGlobalMoveRoutes { get; }
    bool WaitForGlobalRoute(Entity actor, WorldPosition goal);
    void FollowGroupContinuation(Entity actor, WorldPosition[] route, long cohort);
    WorldPosition TargetContact(int target, WorldPosition source);
    bool UpdateWithdrawal(int index, int target, WeaponDefinition weapon, bool started, WorldPosition? ground = null);
}

internal interface IOrderWeapons
{
    int ActiveMounts(Entity actor);
    bool CanAutoFireMount(Entity actor, int index);
    WeaponDefinition? OrderWeapon(int index, bool repair = false, EntityId target = default, bool designate = false, bool forced = false, WorldPosition groundPoint = default);
    bool ValidTarget(int index, EntityId id, WeaponDefinition weapon, out int target, bool explicitOrder = false);
    bool InWeaponRange(int index, int target, int range, WeaponDefinition weapon);
    bool InGuardRange(int index, int target, int range, WeaponDefinition weapon, WorldPosition? center);
    bool WithinLaunchArc(int index, int target);
    bool TargetBelowMinimum(int index, int target, WeaponDefinition weapon);
    int Acquire(int index, WeaponDefinition weapon, int range, bool guard, WorldPosition? center = null);
    WorldPosition AimPoint(int source, int target);
    WorldPosition DisplayAimPoint(int target, WorldPosition source);
    void CancelWindups(int index);
    bool AcquireContact(int index, int range, out ContactKnowledge contact);
    bool TryGetContact(uint viewer, long id, out ContactKnowledge knowledge);
    bool HasContactWeapon(int index, ContactKnowledge contact, bool inRange = false, bool outsideMinimum = false);
    bool ContactInRange(int index, WorldPosition point, WeaponDefinition weapon, out bool tooClose);
    bool AbilityInRange(int index, UnitOrder order, WeaponDefinition weapon, out bool tooClose);
    int AbilityMount(int type, int ability);
}

internal interface IOrderActivities
{
    bool UpgradeImmobilizes(Entity actor);
    bool IsTransformationLocked(Entity actor);
    bool IsConstructing(Entity actor);
    void InterruptWork(Entity actor);
    bool CanSupportUpgradeProject(Entity actor, EntityId target);
    bool InUpgradeRange(Entity actor, Entity target);
    IEnumerable<WorldPosition> UpgradeApproaches(Entity actor, Entity target);
    void SupportUpgrade(Entity target, Entity actor);
    bool AssignHarvest(int index, EntityId target);
    void UpdateDeployment(int index, UnitOrder order, AbilityDefinition action);
    bool PrepareAirWork(Entity actor, WorldPosition target);
    bool StartFlightOrder(Entity actor, UnitOrder order);
}

internal interface IOrderEscorts
{
    bool IsDrone(EntityId id);
    bool EscortOrderAllowed(int index, UnitOrder order);
    bool HasSortie(EntityId id);
    bool Busy(EntityId id);
    bool HasEscort(Entity actor);
    bool HasDesignator(Entity actor);
    bool CanEscortAttack(Entity actor, EntityId target);
    void DetachEscort(EntityId id);
    bool CanReachWork(Entity actor, WorldPosition site, int radius);
    bool SuspendForDroneRepair(int index, EntityId target, UnitOrder resume);
}
