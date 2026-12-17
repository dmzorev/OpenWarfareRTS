using Frent;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

// Composition boundary for the live ECS store and the existing simulation services.
public sealed partial class SimulationWorld : IOrderActors, IOrderMovement, IOrderWeapons, IOrderActivities, IOrderEscorts, IOrderGroups
{
    bool IOrderGroups.HasAircraft => _aircraft.Count > 0;
    bool IOrderGroups.OrbitalFormation => _mechanics.Orbits != null;
    bool IOrderGroups.HasNavigation => _navigation is not null;
    void IOrderGroups.StopTransit(WorldCommand command) => StopTransit(command);
    bool IOrderGroups.TryRally(Entity actor, WorldPosition point) => _production.TryHandleMoveAsRally(actor, point);
    void IOrderGroups.SetGroupTarget(WorldPosition goal, int[] members, UnitActionKind kind, bool queued) =>
        SetGroupTarget(goal, members, kind, queued);

    bool IOrderActors.HasObservers => _fog is not null || _sensors is not null;
    bool IOrderActors.HasRadarTracks => _sensors is { Knowledge.Count: > 0 };
    Entity IOrderActors.this[int index] => _entityHandles[index];
    bool IOrderActors.TryIndex(EntityId id, out int index) => _indices.TryGetValue(id, out index);
    bool IOrderActors.TryGetEntity(EntityId id, out Entity entity) => TryGetEntity(id, out entity);
    UnitDefinition IOrderActors.TypeOf(Entity actor) => TypeOf(actor);
    bool IOrderActors.HasEquipment(EntityId id, string equipment) => HasEquipment(id, equipment);
    bool IOrderActors.Purchase(EntityId id, int price, string? pool)
    {
        if (price <= 0 || !TryGetEntity(id, out var actor) || Offline(id)) return false;
        if (pool != null && (TypeOf(actor).Ammo?.Pools.FirstOrDefault(p => p.Id == pool) is not { } recipe ||
            actor.Get<AmmoState>().Remaining(pool) >= recipe.Capacity)) return false;
        if (!_economy.Spend(actor.Get<OwnershipState>().Owner, price)) return false;
        if (pool != null) actor.Get<AmmoState>().Refill(pool, 1);
        return true;
    }

    bool IOrderActors.IsOnMap(Entity entity) => IsOnMap(entity);
    long IOrderActors.ActorDistanceSquared(Entity actor, Entity target) => ActorDistanceSquared(actor, target);
    void IOrderActors.EmitCustom<T>(SimulationEvent<T> channel, EntityId source, T payload) => EmitCustom(channel, source, payload);
    void IOrderActors.Emit(WorldEvent value) => EmitEvent(value);

    bool IOrderMovement.SetTarget(int index, WorldPosition position, bool requireMove, bool preservePursuitRoute, bool keepGroupSlot) =>
        SetTarget(index, position, requireMove, preservePursuitRoute, keepGroupSlot);
    bool IOrderMovement.StopAllowed(int type, WorldPosition position) => StopAllowed(type, position);
    bool IOrderMovement.TransitMove(int index, WorldPosition goal, out bool waiting) => TransitMove(index, goal, out waiting);
    bool IOrderMovement.ResumeJourney(int index, EntityId id) => ResumeOrderJourney(index, id);
    void IOrderMovement.CancelJourney(EntityId id) => _journeys.Remove(id.Value);
    bool IOrderMovement.ShouldWaitForBridgeMove(int index, WorldPosition goal) => ShouldWaitForBridgeMove(index, goal);
    void IOrderMovement.WaitForBridgeMove(int index, WorldPosition goal) => WaitForBridgeMove(index, goal);
    bool IOrderMovement.HasJourney(EntityId id) => _journeys.ContainsKey(id.Value);
    bool IOrderMovement.HasBridges => _bridgeDecks.Count != 0;
    bool IOrderMovement.AdvanceQueuedGroupMove(int index, Entity actor, ref OrderState orders) =>
        AdvanceQueuedGroupMove(index, actor, ref orders);
    bool IOrderMovement.UsesGlobalMoveRoutes => UsesGlobalMoveRoutes;
    bool IOrderMovement.WaitForGlobalRoute(Entity actor, WorldPosition goal) => WaitForGlobalRoute(actor, goal);
    void IOrderMovement.FollowGroupContinuation(Entity actor, WorldPosition[] route, long cohort) =>
        GroundMovement.FollowGroupContinuation(actor, _navigation!, route, cohort);
    WorldPosition IOrderMovement.TargetContact(int target, WorldPosition source) => TargetContact(target, source);
    bool IOrderMovement.UpdateWithdrawal(int index, int target, WeaponDefinition weapon, bool started, WorldPosition? ground) =>
        UpdateWithdrawal(index, target, weapon, started, ground);

    int IOrderWeapons.ActiveMounts(Entity actor) => ActiveMounts(actor);
    bool IOrderWeapons.CanAutoFireMount(Entity actor, int index) => CanAutoFireMount(actor, index);
    WeaponDefinition? IOrderWeapons.OrderWeapon(int index, bool repair, EntityId target, bool designate, bool forced, WorldPosition groundPoint) =>
        OrderWeapon(index, repair, target, designate, forced, groundPoint);
    bool IOrderWeapons.ValidTarget(int index, EntityId id, WeaponDefinition weapon, out int target, bool explicitOrder) =>
        ValidTarget(index, id, weapon, out target, explicitOrder);
    bool IOrderWeapons.InWeaponRange(int index, int target, int range, WeaponDefinition weapon) =>
        InWeaponRange(index, target, range, weapon);
    bool IOrderWeapons.InGuardRange(int index, int target, int range, WeaponDefinition weapon, WorldPosition? center) =>
        InGuardRange(index, target, range, weapon, out _, center);
    bool IOrderWeapons.WithinLaunchArc(int index, int target) => WithinOrderLaunchArc(index, target);
    bool IOrderWeapons.TargetBelowMinimum(int index, int target, WeaponDefinition weapon) =>
        TargetBelowMinimum(index, target, weapon);
    int IOrderWeapons.Acquire(int index, WeaponDefinition weapon, int range, bool guard, WorldPosition? center) =>
        AcquireWeaponTarget(index, weapon, range, guard, guardCenter: center, automatic: true);
    WorldPosition IOrderWeapons.AimPoint(int source, int target) => AimPoint(source, target);
    WorldPosition IOrderWeapons.DisplayAimPoint(int target, WorldPosition source) => DisplayAimPoint(target, source);
    void IOrderWeapons.CancelWindups(int index) => CancelWindups(index);
    bool IOrderWeapons.TryGetContact(uint viewer, long id, out ContactKnowledge knowledge) =>
        TryGetContact(viewer, id, out knowledge);
    bool IOrderWeapons.HasContactWeapon(int index, ContactKnowledge contact, bool inRange, bool outsideMinimum) =>
        HasContactWeapon(index, contact, inRange, outsideMinimum);
    bool IOrderWeapons.ContactInRange(int index, WorldPosition point, WeaponDefinition weapon, out bool tooClose) =>
        ContactInRange(index, point, weapon, out tooClose);
    bool IOrderWeapons.AbilityInRange(int index, UnitOrder order, WeaponDefinition weapon, out bool tooClose) =>
        AbilityInRange(index, order, weapon, out tooClose, out _);
    int IOrderWeapons.AbilityMount(int type, int ability) => AbilityMount(type, ability);

    bool IOrderActivities.AssignHarvest(int index, EntityId target) =>
        ApplyHarvest(index, new(Tick, 0, 0, CommandKind.UseAbility, TargetEntity: target));
    bool IOrderActivities.UpgradeImmobilizes(Entity actor) => UpgradeImmobilizes(actor);
    bool IOrderActivities.IsTransformationLocked(Entity actor) => IsTransformationLocked(actor);
    bool IOrderActivities.IsConstructing(Entity actor) => IsConstructing(actor);
    void IOrderActivities.InterruptWork(Entity actor) => InterruptOrderWork(actor);
    bool IOrderActivities.CanSupportUpgradeProject(Entity actor, EntityId target) => CanSupportUpgradeProject(actor, target);
    bool IOrderActivities.InUpgradeRange(Entity actor, Entity target) => InUpgradeRange(actor, target);
    IEnumerable<WorldPosition> IOrderActivities.UpgradeApproaches(Entity actor, Entity target) =>
        UpgradeApproaches(actor, target);
    void IOrderActivities.SupportUpgrade(Entity target, Entity actor) => ApplyUpgradeSupport(target, actor);
    void IOrderActivities.UpdateDeployment(int index, UnitOrder order, AbilityDefinition action) =>
        UpdateDeployment(index, order, action);
    bool IOrderActivities.PrepareAirWork(Entity actor, WorldPosition target) => PrepareAirWork(actor, target);
    bool IOrderActivities.StartFlightOrder(Entity actor, UnitOrder order) => StartFlightOrder(actor, order);

    bool IOrderEscorts.IsDrone(EntityId id) => _droneControllers.ContainsKey(id);
    bool IOrderEscorts.EscortOrderAllowed(int index, UnitOrder order) => EscortOrderAllowed(index, order);
    bool IOrderEscorts.HasSortie(EntityId id) => _escortSorties.ContainsKey(id);
    bool IOrderEscorts.Busy(EntityId id) =>
        _escortSorties.TryGetValue(id, out var sortie) && sortie.Phase != SortiePhase.Ready;
    bool IOrderEscorts.HasEscort(Entity actor) => EscortProfile(actor) is not null;
    bool IOrderEscorts.HasDesignator(Entity actor) => DesignationMount(actor) is not null;
    bool IOrderEscorts.CanEscortAttack(Entity actor, EntityId target) => CanEscortAttack(actor, target);
    void IOrderEscorts.DetachEscort(EntityId id) => DetachEscort(id);
    bool IOrderEscorts.CanReachWork(Entity actor, WorldPosition site, int radius) =>
        TryDroneWorkPosition(actor, site, radius, out _);
    bool IOrderEscorts.SuspendForDroneRepair(int index, EntityId target, UnitOrder resume) =>
        SuspendForDroneRepair(index, target, resume);

    private bool ResumeOrderJourney(int index, EntityId id)
    {
        if (!_journeys.ContainsKey(id.Value)) return false;
        ResumeTransitMove(index);
        return true;
    }

    private bool WithinOrderLaunchArc(int index, int target)
    {
        var departure = CaptureDeparture(index, default);
        var aim = AimPoint(index, target);
        return WithinBowArc(departure.BodyFacing, new(aim.X - departure.Origin.X, aim.Y - departure.Origin.Y));
    }

    private void InterruptOrderWork(Entity actor)
    {
        BeforeFlightOrder(actor);
        CancelTransformation(actor.Get<EntityIdentity>().Id, stop: false);
    }

    private void ApplyUpgradeSupport(Entity target, Entity actor)
    {
        var id = actor.Get<EntityIdentity>().Id;
        if (UtilityDroneController(id) == default) target.Get<UpgradeState>().Support = id;
        if (TypeOf(actor).WorksAt(Tick, id)) AdvanceUpgrade(target);
    }
}
