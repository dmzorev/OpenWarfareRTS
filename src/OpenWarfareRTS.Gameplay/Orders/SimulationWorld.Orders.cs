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
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityPresentation = ref entity.Get<PresentationState>();
        ref var entityOrders = ref entity.Get<OrderState>();
        ref var entityMotion = ref entity.Get<MotionState>();
        if (UpgradeImmobilizes(entity) && order.Kind is not (UnitActionKind.UnloadAt or UnitActionKind.Stop)) return false;
        bool waiting = false;
        var execution = new OrderExecution(this, index, ref order, ref waiting, resumed, groupContinuation);
        if ((ReadLocalConditions(entity) & GameplayConditions.Constructing) != 0) return execution.Reject();
        if (!_handlers[order.Kind].Start(execution)) return false;

        // Only commit a replacement once its handler has accepted the target.
        if (order.Kind is UnitActionKind.Land or UnitActionKind.ReturnToBase)
        {
            entityOrders.SuspendedOrder = null;
            entityOrders.ActiveOrder = order; entityOrders.HasOrder = true; entityOrders.OrderStarted = Tick;
            entityOrders.DefenseOrigin = entityOrders.LastAnchor = null;
            entityOrders.ProtectedAttackers = null;
            entityOrders.CombatTarget = default; CancelWindups(index); entityOrders.OrderPhase = OrderPhase.Approaching;
            return true;
        }
        if (order.Kind is not (UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol))
            _journeys.Remove(entityIdentity.Id.Value);
        BeforeFlightOrder(entity);
        CancelTransformation(entityIdentity.Id, stop: false);
        if (entityOrders.CombatTarget.Value != 0 || order.Kind is UnitActionKind.Stop or UnitActionKind.HoldPosition)
        { entityPresentation.HasAim = false; entityPresentation.AimEntity = default; }
        entityOrders.CombatTarget = order.Kind == UnitActionKind.ForceFire ? order.Target : default;
        CancelWindups(index);
        entityOrders.DefenseOrigin = null;
        entityOrders.LastAnchor = order.Kind is (UnitActionKind.Defend or UnitActionKind.Follow) && order.Target == default ? order.Position : null;
        entityOrders.ProtectedAttackers = null;
        _capture?.Reset(entity);
        entityOrders.SuspendedOrder = null;
        entityOrders.ActiveOrder = order; entityOrders.HasOrder = order.Kind != UnitActionKind.Stop || entityMotion.Moving;
        entityOrders.OrderStarted = Tick;
        entityOrders.OrderPhase = waiting ? OrderPhase.Waiting :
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
                    AdvanceOrder(i, ref entityOrders.ActiveOrder);
                continue;
            }
            if (IsAircraft(entity) && entity.Get<FlightState>().ReturnRequested)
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
                if (entityOrders.AutoBuild && !entityMotion.Moving && _stances[entityOrders.Stance].Automatic)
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
            if (entityOrders.HasOrder) AdvanceOrder(i, ref entityOrders.ActiveOrder, interruptedAttackMove);
            else AdvanceCombatOrder(i, interruptedAttackMove);
        }
        PrepareGlobalMoves();
    }

    private void AdvanceOrder(int index, ref UnitOrder order, bool interruptedAttackMove = false)
    {
        bool waiting = false;
        var execution = new OrderExecution(this, index, ref order, ref waiting, interrupted: interruptedAttackMove);
        _handlers[order.Kind].Advance(execution);
    }
}
