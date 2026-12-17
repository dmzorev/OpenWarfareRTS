using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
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
            if (Systems(entityIdentity.Id) is { } systems && (systems.Offline(Tick) || systems.Autonomous))
            {
                Halt(i);
                continue;
            }
            _stances.UpdateMemory(i, ref entityOrders);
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
                    _orders.AdvanceOrder(i, ref entityOrders.ActiveOrder);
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
            if (!_orders.Prepare(i, entityIdentity.Id, entity, ref entityOrders, ref entityMotion, out bool interrupted)) continue;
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
            _orders.Advance(i, ref entityOrders, _types[entityIdentity.Type], interrupted);
        }
        PrepareGlobalMoves();
    }
}
