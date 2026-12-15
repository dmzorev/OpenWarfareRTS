using Frent;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly List<EntityId> _ammoCandidates = [];

    private void AdvanceAmmoSuppliers()
    {
        if (_ammoSuppliers.Count == 0) return;
        foreach (uint value in _supplierOrder ??= _ammoSuppliers.ToArray())
        {
            var id = new EntityId(value);
            var provider = _entityHandles[_indices[id]];
            var supply = TypeOf(provider).AmmoSupplier!;
            if (Tick % supply.IntervalTicks != 0 || !IsOnMap(provider) || IsConstructing(provider)) continue;
            int range = Math.Max(supply.Radius, supply.ResponseRadius);
            var center = provider.Get<SpatialState>().Position;
            var owner = provider.Get<OwnershipState>().Owner;
            (_combatIndex ?? _motion)!.Query(center, center, range, _ammoCandidates);
            _ammoCandidates.Sort(static (a, b) => a.Value.CompareTo(b.Value));
            foreach (var clientId in _ammoCandidates)
            {
                if (clientId == id || !TryGetEntity(clientId, out var client) || !client.Has<AmmoServiceState>() ||
                    !IsOnMap(client) || client.Get<OwnershipState>().Owner != owner) continue;
                var service = client.Get<AmmoServiceState>();
                if (!service.Requested) continue;
                bool dispatch = TypeOf(client).OnAmmoDepleted == AmmoDepletion.RequestSupply;
                if (!dispatch && IsAircraft(client)) continue; // Airbase slots handle these returns.
                long distance = ActorDistanceSquared(provider, client);
                if (distance <= (long)supply.Radius * supply.Radius)
                {
                    if (!dispatch && service.Supplier == default && TypeOf(client).OnAmmoDepleted == AmmoDepletion.ReturnAndStay &&
                        client.Get<OrderState>().HasOrder && client.Get<OrderState>().OrderStarted <= service.RequestedAt)
                        _orders.ReplaceWithAutomaticWork(_indices[clientId]);
                    var ammo = client.Get<AmmoState>();
                    ammo.RefillAll(supply.Amount);
                    if (ammo.Full) CompleteAmmoRequest(client, service);
                }
                else if (service.Supplier == default && distance <= (long)supply.ResponseRadius * supply.ResponseRadius)
                {
                    if (!dispatch && client.Get<OrderState>().OrderStarted > service.RequestedAt) continue;
                    if (dispatch && (!TypeOf(provider).Movable || provider.Get<OrderState>().HasOrder ||
                        provider.Get<MotionState>().Moving)) continue;
                    if (StartSupplyTrip(dispatch ? provider : client, dispatch ? clientId : id, dispatch))
                        service.Supplier = id;
                }
            }
        }
    }

    private bool StartSupplyTrip(Entity mover, EntityId target, bool dispatch)
    {
        ref var orders = ref mover.Get<OrderState>();
        var resume = orders.HasOrder ? orders.ActiveOrder : new UnitOrder(UnitActionKind.Move, mover.Get<SpatialState>().Position);
        int index = _indices[mover.Get<EntityIdentity>().Id];
        if (!_orders.StartOrder(index, new(UnitActionKind.Follow, default, target))) return false;
        if (!dispatch)
        {
            if (TypeOf(mover).OnAmmoDepleted == AmmoDepletion.ReturnAndResume) orders.SuspendedOrder = resume;
            else orders.PendingOrders?.Clear();
        }
        return true;
    }

    private bool SupplyTripActive(Entity client, EntityId id)
    {
        if (!TryGetEntity(id, out var provider) || provider.Get<OwnershipState>().Owner != client.Get<OwnershipState>().Owner)
            return false;
        bool dispatch = TypeOf(client).OnAmmoDepleted == AmmoDepletion.RequestSupply;
        ref var orders = ref (dispatch ? provider : client).Get<OrderState>();
        return orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Follow &&
            orders.ActiveOrder.Target == (dispatch ? client.Get<EntityIdentity>().Id : id);
    }

    private void CompleteAmmoRequest(Entity client, AmmoServiceState service)
    {
        service.RequestedAt = 0;
        var id = service.Supplier;
        service.Supplier = default;
        if (id == default || !SupplyTripActive(client, id)) return;
        var mover = TypeOf(client).OnAmmoDepleted == AmmoDepletion.RequestSupply ? _entityHandles[_indices[id]] : client;
        ref var orders = ref mover.Get<OrderState>();
        Halt(_indices[mover.Get<EntityIdentity>().Id]);
        orders.HasOrder = false;
        orders.OrderPhase = OrderPhase.Idle;
        // OrderSystem resumes the saved route or queued work on the next tick.
    }
}
