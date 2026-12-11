using OpenWarfareRTS.Core.Simulation;
namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int MaximumQueuedOrders = 32;

    private int[] Recipients(WorldCommand command)
    {
        bool escortCommand = command.Kind is CommandKind.Move or CommandKind.MoveGroup or CommandKind.MoveSelected or
            CommandKind.AttackTarget or CommandKind.AttackMove or CommandKind.Defend or CommandKind.Follow or CommandKind.Patrol or
            CommandKind.SetStance or CommandKind.Stop or CommandKind.HoldPosition or CommandKind.Land or CommandKind.ReturnToBase;
        if (command.Recipients is null)
        {
            if (command.Entity.Value == 0 && command.Kind == CommandKind.MoveGroup)
                return Enumerable.Range(0, Count).Where(i => CanReceiveOrders(_entityHandles[i], escortCommand)).OrderBy(i => _entityHandles[i].Get<EntityIdentity>().Id.Value).ToArray();
            if (_indices.TryGetValue(command.Entity, out int index)) return CanReceiveOrders(_entityHandles[index], escortCommand) ? [index] : [];
            EmitEvent(new(Tick, WorldEventKind.MissingEntity, command.Entity)); return [];
        }
        var indices = new List<int>(command.Recipients.Count);
        foreach (var id in command.Recipients.Ids)
            if (_indices.TryGetValue(id, out int index)) { if (CanReceiveOrders(_entityHandles[index], escortCommand)) indices.Add(index); }
            else EmitEvent(new(Tick, WorldEventKind.MissingEntity, id));
        return indices.ToArray();
    }

    private bool CanReceiveOrders(Frent.Entity actor, bool escortCommand)
    {
        var id = actor.Get<EntityIdentity>().Id;
        return IsOnMap(actor) && TypeOf(actor).TerrainSeeker is null && (!_droneControllers.ContainsKey(id) || escortCommand);
    }

    private void IssueOrder(int index, UnitOrder order, bool queued)
    {
        if (!CanReceiveOrders(_entityHandles[index], order.Kind is UnitActionKind.Move or UnitActionKind.Attack or
            UnitActionKind.Stop or UnitActionKind.HoldPosition or UnitActionKind.Land or UnitActionKind.ReturnToBase || IsEscortRoute(order.Kind))) return;
        if (!EscortOrderAllowed(index, order)) { RejectAction(_entityHandles[index].Get<EntityIdentity>().Id); return; }
        if (_fog is not null && order.Target.Value != 0 && !IsVisible(_entityHandles[index].Get<OwnershipState>().Owner, order.Target)) return;
        if (IsTransformationLocked(_entityHandles[index])) { RejectAction(_entityHandles[index].Get<EntityIdentity>().Id); return; }
        ref var entity = ref _entityHandles[index];
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityOrders = ref entity.Get<OrderState>();
        if (order.Kind == UnitActionKind.Patrol)
        {
            if (!TypeOf(entity).Movable || UpgradeImmobilizes(entity))
            { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return; }
            if (queued && AppendPatrolPoint(entity, order.Position)) return;
            order = order with { PatrolRoute = [order.Position] };
        }
        if (queued && (entityOrders.HasOrder || entityOrders.PendingOrders is { Count: > 0 }))
        {
            entityOrders.PendingOrders ??= new();
            if (entityOrders.PendingOrders.Count == MaximumQueuedOrders) EmitEvent(new(Tick, WorldEventKind.QueueFull, entityIdentity.Id));
            else entityOrders.PendingOrders.Enqueue(order);
            return;
        }
        if (StartOrder(index, order) && !queued) entityOrders.PendingOrders?.Clear();
    }

    private bool StartOrder(int index, UnitOrder order, bool resumed = false, WorldPosition[]? groupContinuation = null)
    {
        if (!EscortOrderAllowed(index, order)) return false;
        if (_fog is not null && order.Target.Value != 0 && !IsVisible(_entityHandles[index].Get<OwnershipState>().Owner, order.Target)) return false;
        ref var entity = ref _entityHandles[index];
        if (order.Kind == UnitActionKind.Build && CanSupportUpgradeProject(entity, order.Target))
            order = order with { Kind = UnitActionKind.UpgradeSupport };
        if (order.Kind == UnitActionKind.UpgradeSupport && !CanSupportUpgradeProject(entity, order.Target)) return false;
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityPresentation = ref entity.Get<PresentationState>();
        ref var entityOrders = ref entity.Get<OrderState>();
        ref var entityMotion = ref entity.Get<MotionState>();
        if (UpgradeImmobilizes(entity) && order.Kind is not (UnitActionKind.UnloadAt or UnitActionKind.Stop)) return false;
        if ((ReadLocalConditions(entity) & GameplayConditions.Constructing) != 0 ||
            order.Kind == UnitActionKind.Build && _construction?.CanBuild(entity, order.Target) != true)
        {
            EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id));
            return false;
        }
        if (order.Kind == UnitActionKind.Capture && _capture?.CanStart(entity, order.Target) != true)
        { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return false; }
        if (order.Kind is UnitActionKind.Enter or UnitActionKind.Pickup or UnitActionKind.UnloadAt && _transport?.CanStartOrder(entity, order) != true)
        { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return false; }
        if (order.Kind == UnitActionKind.Enter && TryGetEntity(order.Target, out var carrier) && IsAircraft(carrier))
        {
            uint revision = carrier.Get<FlightState>().BoardingRevision;
            if (resumed && order.BoardingRevision != revision) return false;
            order = order with { BoardingRevision = revision };
        }
        if (order.Kind is UnitActionKind.Land or UnitActionKind.ReturnToBase)
        {
            if (!StartFlightOrder(entity, order)) { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return false; }
            if (order.Kind == UnitActionKind.Land && IsAmbushDrone(TypeOf(entity))) DetachEscort(entityIdentity.Id);
            entityOrders.SuspendedOrder = null;
            entityOrders.ActiveOrder = order; entityOrders.HasOrder = true; entityOrders.OrderStarted = Tick;
            entityOrders.DefenseOrigin = entityOrders.LastAnchor = null;
            entityOrders.ProtectedAttackers = null;
            entityOrders.CombatTarget = default; CancelWindups(index); entityOrders.OrderPhase = OrderPhase.Approaching;
            return true;
        }
        bool repair = order.Kind == UnitActionKind.Repair;
        if (order.Kind == UnitActionKind.AttackContact &&
            (!TryGetContact(entity.Get<OwnershipState>().Owner, order.ContactId, out var contact) ||
                !HasContactWeapon(index, contact))) return false;
        if (order.Kind == UnitActionKind.ForceFire)
        {
            if (entity.Get<OwnershipState>().Owner == 0 || ForceFireWeapon(index, order) is null)
            { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return false; }
            if (order.Target != default)
                order = order with { Position = _entityHandles[_indices[order.Target]].Get<SpatialState>().Position };
        }
        var weapon = OrderWeapon(index, repair, order.Target, designate: order.Kind is UnitActionKind.Attack or UnitActionKind.AttackMove);
        bool bridgeWaiting = false;
        bool anchorOrder = order.Kind is UnitActionKind.Defend or UnitActionKind.Follow;
        if (anchorOrder && order.Target != default &&
            (!TypeOf(entity).Movable || !CanTrackAnchor(index, order.Target, out int anchor) || StartsAnchorCycle(index, anchor)))
        { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return false; }
        if (order.Kind is UnitActionKind.Move or UnitActionKind.AttackMove && !_types[entityIdentity.Type].Movable ||
            order.Kind == UnitActionKind.AttackMove && weapon is null &&
                TypeOf(entity).DroneEscort is not { Role: DroneEscortRole.Engineering } ||
            order.Kind == UnitActionKind.Repair && (weapon is null || !ValidTarget(index, order.Target, weapon, out _, explicitOrder: true)) ||
            order.Kind == UnitActionKind.Attack && (weapon is null || !ValidTarget(index, order.Target, weapon, out _, explicitOrder: true)) &&
                !CanEscortAttack(entity, order.Target))
        { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return false; }
        if (order.Kind is UnitActionKind.Move or UnitActionKind.AttackMove)
        {
            if (groupContinuation is not null)
                GroundMovement.FollowGroupContinuation(entity, _navigation!, groupContinuation, order.Cohort);
            else if (order.GlobalRoute && !UsesGlobalMoveRoutes)
            {
                if (!StopAllowed(entityIdentity.Type, order.Position))
                {
                    EmitEvent(new(Tick, WorldEventKind.NoRoute, entityIdentity.Id, order.Position, entityIdentity.Type));
                    return false;
                }
                _journeys.Remove(entityIdentity.Id.Value);
                bridgeWaiting = WaitForGlobalRoute(entity, order.Position);
            }
            else
            {
                bool transit = TransitMove(index, order.Position, out bridgeWaiting);
                if (!transit)
                {
                    bridgeWaiting = ShouldWaitForBridgeMove(index, order.Position);
                    if (bridgeWaiting) WaitForBridgeMove(index, order.Position);
                    else if (!SetTarget(index, order.Position, keepGroupSlot: order.GroupAnchor.HasValue)) return false;
                    _journeys.Remove(entityIdentity.Id.Value);
                }
                // Validate and project regular Move targets using the same rules in either mode.
                // A closed bridge keeps its normal waiting order until the bridge can be used.
                if (order.GlobalRoute && !bridgeWaiting)
                {
                    if (!transit) order = order with { Position = entityMotion.Target };
                    bridgeWaiting = entityMotion.Moving;
                    entityMotion.Moving = false;
                }
                else
                {
                    order = order with { GlobalRoute = false };
                    if (!transit && !bridgeWaiting)
                    {
                        if (order.Kind == UnitActionKind.AttackMove || order.Kind == UnitActionKind.Move && _droneControllers.ContainsKey(entityIdentity.Id))
                            order = order with { Position = entityMotion.Target };
                        GroundMovement.AssignCohort(entity, order.Group, order.Cohort);
                    }
                }
            }
        }
        else if (order.Kind == UnitActionKind.Patrol)
        {
            order = order with { PatrolRoute = [entity.Get<SpatialState>().Position, .. order.PatrolRoute!] };
            if (!SetPatrolLeg(index, ref order, 1, out bridgeWaiting))
            {
                EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id, order.Position));
                return false;
            }
        }
        else if (anchorOrder && order.Target == default)
        {
            if (TypeOf(entity).Movable)
            {
                if (!SetTarget(index, order.Position)) return false;
                order = order with { Position = entityMotion.Target };
            }
            else
            {
                long radius = TypeOf(entity).GuardRadius ?? CombatRange(index);
                if (weapon is null || DistanceSquared(entity.Get<SpatialState>().Position, order.Position) > radius * radius)
                    return false;
            }
        }
        else if (order.Kind == UnitActionKind.UnloadAt)
        {
            if (!_transport!.PrepareUnloadOrder(entity, order.Position)) return false;
        }
        else if (order.Kind is UnitActionKind.Stop or UnitActionKind.HoldPosition)
        { if (!_types[entityIdentity.Type].Movable) Halt(index); else if (!SetTarget(index, entity.Get<SpatialState>().Position)) return false; }
        else Halt(index);
        if (order.Kind is not (UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol))
            _journeys.Remove(entityIdentity.Id.Value);
        BeforeFlightOrder(entity);
        CancelTransformation(entityIdentity.Id, stop: false);
        if (entityOrders.CombatTarget.Value != 0 || order.Kind is UnitActionKind.Stop or UnitActionKind.HoldPosition)
        { entityPresentation.HasAim = false; entityPresentation.AimEntity = default; }
        entityOrders.CombatTarget = order.Kind == UnitActionKind.ForceFire ? order.Target : default;
        CancelWindups(index);
        entityOrders.DefenseOrigin = null;
        entityOrders.LastAnchor = anchorOrder && order.Target == default ? order.Position : null;
        entityOrders.ProtectedAttackers = null;
        _capture?.Reset(entity);
        entityOrders.SuspendedOrder = null;
        entityOrders.ActiveOrder = order; entityOrders.HasOrder = order.Kind != UnitActionKind.Stop || entityMotion.Moving;
        entityOrders.OrderStarted = Tick;
        entityOrders.OrderPhase = bridgeWaiting ? OrderPhase.Waiting :
            order.Kind == UnitActionKind.HoldPosition ? OrderPhase.Holding : entityMotion.Moving ? OrderPhase.Moving : OrderPhase.Idle;
        return true;
    }

    private void Halt(int index) => GroundMovement.Halt(_entityHandles[index]);

    private void UpdateOrders()
    {
        _construction?.BeginOrders();
        BeginSupplyOrders();
        EnsureMovementOrder();
        _pendingGlobalMoves.Clear();
        for (int orderIndex = 0; orderIndex < Count; orderIndex++)
        {
            int i = _movementOrder[orderIndex]; ref var entity = ref _entityHandles[i];
            var entityIdentity = entity.Get<EntityIdentity>();
            ref var entityOrders = ref entity.Get<OrderState>();
            ref var entityMotion = ref entity.Get<MotionState>();
            AgeAttackers(i, ref entityOrders.Attackers);
            AgeAttackers(i, ref entityOrders.ProtectedAttackers);
            if (_droneControllers.TryGetValue(entityIdentity.Id, out var link))
            {
                var host = _entityHandles[_indices[link.Controller]];
                if (IsDockedDrone(entityIdentity.Id)) UpdateDockedDrone(i, host);
                if (IsOnMap(entity) && TypeOf(host).DroneEscort is { Role: not DroneEscortRole.Combat }) UpdateUtilityDrone(i, host);
                continue;
            }
            if (!IsOnMap(entity) || (ReadLocalConditions(entity) & GameplayConditions.Constructing) != 0) continue;
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Transform) continue;
            if (UpgradeImmobilizes(entity))
            {
                if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.UnloadAt)
                    _transport!.UpdateUnload(entity, entityOrders.ActiveOrder);
                continue;
            }
            if (IsAircraft(entity) && (entity.Get<FlightState>().ReturnRequested ||
                entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is (UnitActionKind.Land or UnitActionKind.ReturnToBase)))
            { entityOrders.OrderPhase = OrderPhase.Waiting; continue; }
            if (GroundMovement.IsStranded(entity)) { entityOrders.OrderPhase = OrderPhase.Waiting; continue; }
            if (TypeOf(entity).TerrainSeeker is { } seeker)
            {
                UpdateTerrainSeeker(i, seeker);
                continue;
            }
            bool global = entityOrders.HasOrder && entityOrders.ActiveOrder.GlobalRoute;
            bool interruptedAttackMove = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.AttackMove &&
                entityOrders.OrderPhase is OrderPhase.Approaching or OrderPhase.Engaging or OrderPhase.Withdrawing;
            if (!global && !entityMotion.Moving && entityOrders.CombatTarget == default &&
                _journeys.ContainsKey(entityIdentity.Id.Value)) continue;
            if (!global && _bridgeDecks.Count != 0 && entityOrders.HasOrder && !entityMotion.Moving && entityOrders.CombatTarget == default &&
                entityOrders.OrderPhase == OrderPhase.Waiting && entityOrders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.AttackMove) continue;
            if (AdvanceQueuedGroupMove(i, entity, ref entityOrders)) continue;
            if (entityOrders.HasOrder && !interruptedAttackMove && !entityMotion.Moving && (!global || entityOrders.OrderPhase != OrderPhase.Waiting) &&
                entityOrders.CombatTarget.Value == 0 && entityOrders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Stop)
                entityOrders.HasOrder = false;
            if (!entityOrders.HasOrder && entityOrders.SuspendedOrder is { } suspended)
            {
                entityOrders.SuspendedOrder = null;
                if (suspended.Kind != UnitActionKind.Defend || entityOrders.PendingOrders is not { Count: > 0 })
                    StartOrder(i, suspended, resumed: true);
                else
                {
                    while (!entityOrders.HasOrder && entityOrders.PendingOrders.Count > 0)
                        StartOrder(i, entityOrders.PendingOrders.Dequeue());
                    if (!entityOrders.HasOrder) StartOrder(i, suspended, resumed: true);
                }
            }
            while (!entityOrders.HasOrder && entityOrders.PendingOrders is { Count: > 0 }) StartOrder(i, entityOrders.PendingOrders.Dequeue());
            if (!entityOrders.HasOrder && entityOrders.CombatTarget.Value == 0)
            {
                entityOrders.OrderPhase = OrderPhase.Idle;
                if (entityOrders.AutoBuild && !entityMotion.Moving && entityOrders.Stance != UnitStance.HoldFire)
                    _construction!.AddIdleBuilder(entityIdentity.Id);
            }
            if (_types[entityIdentity.Type].DroneEscort is { Role: DroneEscortRole.Engineering } engineer && UpdateEngineeringController(i, engineer))
                continue;
            if (_types[entityIdentity.Type].Supply?.Role == SupplyRole.Truck)
            {
                if (TypeOf(entity).DroneEscort is { Role: DroneEscortRole.Supply } supplier) UpdateSupplyController(i, supplier);
                else UpdateSupplyOrder(i);
                if (!entityOrders.HasOrder) continue;
            }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.GlobalRoute)
            {
                QueueGlobalPreparation(i);
                continue;
            }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.UpgradeSupport) { UpdateUpgradeSupport(i); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Pickup) { _transport!.UpdatePickup(entity, entityOrders.ActiveOrder); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Enter) { _transport!.UpdateEnter(entity, entityOrders.ActiveOrder); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.UnloadAt) { _transport!.UpdateUnload(entity, entityOrders.ActiveOrder); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Build) { _construction!.UpdateOrder(entity, entityOrders.ActiveOrder); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Capture) { _capture!.Advance(entity, Tick); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Ability) { UpdateAbilityOrder(i); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.AttackContact) { UpdateContactOrder(i); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.ForceFire) { UpdateForceFire(i); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Patrol) { UpdatePatrolOrder(i); continue; }
            bool repair = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Repair;
            var weapon = OrderWeapon(i, repair, entityOrders.HasOrder ? entityOrders.ActiveOrder.Target : entityOrders.CombatTarget,
                designate: entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Attack or UnitActionKind.AttackMove);
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Defend or UnitActionKind.Follow)
            { UpdateAnchorOrder(i, weapon); continue; }
            if (entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Attack && EscortProfile(entity) is not null &&
                (weapon is null || !ValidTarget(i, entityOrders.ActiveOrder.Target, weapon, out _, explicitOrder: true)))
            {
                bool active = CanEscortAttack(entity, entityOrders.ActiveOrder.Target);
                entityOrders.CombatTarget = active ? entityOrders.ActiveOrder.Target : default;
                entityOrders.HasOrder = active;
                entityOrders.OrderPhase = active ? OrderPhase.Engaging : OrderPhase.Idle;
                continue;
            }
            if (entityMotion.Moving && entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Stop or UnitActionKind.HoldPosition) continue;
            if (weapon is null || entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Move) continue;
            if (entity.Get<OwnershipState>().Owner == 0) continue;
            ref var entityPresentation = ref entity.Get<PresentationState>();
            bool attack = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Attack or UnitActionKind.Repair;
            bool aggressive = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.AttackMove;
            bool autoDefending = aggressive || !entityOrders.HasOrder;
            bool landed = IsAircraft(entity) && entity.Get<FlightState>().Phase == FlightPhase.Landed;
            bool planted = landed && IsAmbushDrone(TypeOf(entity)) && entityOrders.ActiveOrder.Kind == UnitActionKind.Land;
            bool landedTrap = !entityOrders.HasOrder && weapon.ConsumesSource && landed && !planted;
            bool closeDefense = weapon.Effect != WeaponEffect.Designate && EscortProfile(entity) is not null &&
                DesignationMount(entity) is not null;
            bool guard = autoDefending && CanPursue(entityOrders.Stance) && TypeOf(entity).Movable && !landedTrap && !closeDefense;
            int range = guard ? TypeOf(entity).GuardRadius ?? weapon.AcquireRange : weapon.Range;
            if (!guard && entityOrders.Stance == UnitStance.Defensive && !attack)
                range = TypeOf(entity).GuardRadius ?? weapon.AcquireRange;
            if (!guard) range = Math.Min(weapon.Range, range);
            if (attack) entityOrders.CombatTarget = entityOrders.ActiveOrder.Target;
            var origin = entityOrders.DefenseOrigin;
            bool anchored = !attack && guard && entityOrders.Stance == UnitStance.Defensive;
            if (!ValidTarget(i, entityOrders.CombatTarget, weapon, out int target, explicitOrder: attack) || !attack &&
                (!AllowsAutomaticTarget(i, target, weapon) || !(guard
                    ? InGuardRange(i, target, range, weapon, out _, anchored ? origin : null) ||
                        entityOrders.Stance == UnitStance.Aggressive
                    : InWeaponRange(i, target, range, weapon))))
            {
                if (entityOrders.CombatTarget.Value != 0 || interruptedAttackMove)
                {
                    entityOrders.CombatTarget = default; entityPresentation.HasAim = false; entityPresentation.AimEntity = default;
                    if (attack) { entityOrders.HasOrder = false; Halt(i); entityOrders.OrderPhase = OrderPhase.Idle; continue; }
                    if (aggressive) ResumeAttackMove(i);
                    else if (origin is { } home && !entityOrders.HasOrder)
                    {
                        SetTarget(i, home);
                        entityOrders.OrderPhase = entityMotion.Moving ? OrderPhase.Moving : OrderPhase.Idle;
                    }
                    else
                    {
                        if (!entityOrders.HasOrder) Halt(i);
                        entityOrders.OrderPhase = entityOrders.HasOrder ? OrderPhase.Holding : OrderPhase.Idle;
                    }
                }
                if (!entityOrders.HasOrder && entityOrders.DefenseOrigin.HasValue)
                {
                    if (entityMotion.Moving) continue;
                    entityOrders.DefenseOrigin = null;
                }
                if (entityOrders.Stance == UnitStance.HoldFire) continue;
                if ((Tick + entityIdentity.Id.Value) % 4 != 0 && entityOrders.OrderStarted != Tick) continue;
                target = AcquireWeaponTarget(i, weapon, range, guard, automatic: true);
                if (target < 0) continue;
                entityOrders.CombatTarget = _entityHandles[target].Get<EntityIdentity>().Id;
                if (anchored) entityOrders.DefenseOrigin = entity.Get<SpatialState>().Position;
            }
            if (!attack && !planted && !(landedTrap || closeDefense) && (aggressive || !entityOrders.HasOrder))
            {
                EngageAutomatic(i, target, weapon, guard, keepMoving: aggressive && !guard);
                continue;
            }
            entityPresentation.HasAim = true; entityPresentation.AimEntity = entityOrders.CombatTarget;
            if (repair && !PrepareAirWork(entity, DisplayAimPoint(target, entity.Get<SpatialState>().Position)))
            { entityOrders.OrderPhase = OrderPhase.Approaching; continue; }
            if (!planted && InWeaponRange(i, target, weapon.Range, weapon) && (_types[entityIdentity.Type].Footprint is not null || StopAllowed(entityIdentity.Type, entity.Get<SpatialState>().Position))) { Halt(i); entityOrders.OrderPhase = OrderPhase.Engaging; }
            else if (TargetBelowMinimum(i, target, weapon) || entityOrders.OrderPhase == OrderPhase.Withdrawing && entityMotion.Moving)
            {
                if (attack && !repair && TypeOf(entity).Movable && !IsAircraft(entity) &&
                    UpdateWithdrawal(i, target, weapon, entityOrders.OrderStarted == Tick))
                    entityOrders.OrderPhase = OrderPhase.Withdrawing;
                else
                {
                    Halt(i);
                    entityOrders.OrderPhase = OrderPhase.Waiting;
                }
            }
            else if (attack && !repair && closeDefense)
            {
                Halt(i);
                entityOrders.OrderPhase = OrderPhase.Waiting;
            }
            else if ((guard || attack) && _types[entityIdentity.Type].Movable)
            {
                if (!entityMotion.Moving || (Tick + entityIdentity.Id.Value) % 4 == 0)
                {
                    var goal = AimPoint(i, target);
                    if (entityMotion.Target != goal)
                        SetTarget(i, goal, preservePursuitRoute: !repair && entityOrders.OrderPhase == OrderPhase.Approaching);
                }
                entityOrders.OrderPhase = entityMotion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
            }
            else entityOrders.OrderPhase = OrderPhase.Waiting;
        }
        PrepareGlobalMoves();
    }

    private static void WriteOrders(BinaryWriter writer, Frent.Entity entity)
    {
        ref var entityOrders = ref entity.Get<OrderState>();
        GroundMovement.WriteCohortState(writer, entity); writer.Write(entityOrders.HasOrder); Write(entityOrders.ActiveOrder); writer.Write((int)entityOrders.OrderPhase); writer.Write(entityOrders.OrderStarted);
        writer.Write(entityOrders.CombatTarget.Value);
        writer.Write(entityOrders.SuspendedOrder.HasValue);
        if (entityOrders.SuspendedOrder is { } suspended) Write(suspended);
        if (entity.Get<EntityDefinition>().Armament?.Abilities.Any(a => a.Kind == AbilityKind.Build) == true)
            writer.Write(entityOrders.AutoBuild);
        writer.Write(entityOrders.PendingOrders?.Count ?? 0);
        if (entityOrders.PendingOrders is not null) foreach (var order in entityOrders.PendingOrders) Write(order);
        if (HasStanceState(entityOrders))
        {
            writer.Write(-43);
            writer.Write((int)entityOrders.Stance);
            WritePoint(entityOrders.DefenseOrigin);
            WritePoint(entityOrders.LastAnchor);
            WriteMemory(entityOrders.Attackers);
            WriteMemory(entityOrders.ProtectedAttackers);
        }
        void Write(UnitOrder order)
        {
            writer.Write((int)order.Kind); writer.Write(order.Position.X); writer.Write(order.Position.Y); writer.Write(order.Position.Elevation); writer.Write(order.Target.Value); writer.Write(order.Group); writer.Write(order.Cohort); writer.Write(order.Ability);
            if (order.GroupAnchor is { } anchor)
            { writer.Write(-42); writer.Write(anchor.X); writer.Write(anchor.Y); writer.Write(anchor.Elevation); }
            if (order.Kind == UnitActionKind.AttackContact) writer.Write(order.ContactId);
            if (order.Kind == UnitActionKind.Enter) writer.Write(order.BoardingRevision);
            if (order.GlobalRoute) writer.Write(-41);
            if (order.Kind != UnitActionKind.Patrol) return;
            writer.Write(order.PatrolPoint);
            writer.Write(order.PatrolRoute?.Count ?? 0);
            if (order.PatrolRoute is { } route)
                foreach (var point in route)
                { writer.Write(point.X); writer.Write(point.Y); writer.Write(point.Elevation); }
        }
        void WritePoint(WorldPosition? point)
        {
            writer.Write(point.HasValue);
            if (point is not { } p) return;
            writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Elevation);
        }
        void WriteMemory(Dictionary<EntityId, AttackerMemory>? memory)
        {
            writer.Write(memory?.Count ?? 0);
            if (memory is not null) foreach (var (id, entry) in memory.OrderBy(pair => pair.Key.Value))
            { writer.Write(id.Value); writer.Write(entry.LastHit); writer.Write(entry.LastContact); }
        }
    }

    private static bool HasStanceState(in OrderState orders) => orders.Stance != default || orders.DefenseOrigin.HasValue ||
        orders.LastAnchor.HasValue || orders.Attackers is not null || orders.ProtectedAttackers is not null;
}
