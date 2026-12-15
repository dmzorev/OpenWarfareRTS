using Frent;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly SortedSet<uint> _ammoPolicies = [];
    private readonly SortedSet<uint> _ammoSuppliers = [];
    private uint[]? _policyOrder, _supplierOrder;

    private void RemoveAmmo(EntityId id)
    {
        if (_ammoPolicies.Remove(id.Value)) _policyOrder = null;
        if (_ammoSuppliers.Remove(id.Value)) _supplierOrder = null;
    }

    public bool TryGetAmmo(EntityId id, out AmmoSnapshot snapshot)
    {
        ThrowIfDisposed();
        snapshot = default;
        if (!TryGetEntity(id, out var actor) || !actor.Has<AmmoState>()) return false;
        snapshot = ReadAmmo(actor);
        return true;
    }

    private static AmmoSnapshot ReadAmmo(Entity actor) =>
        actor.Get<AmmoState>().Snapshot(actor.Get<AmmoServiceState>().Requested);

    private void InitializeAmmo(Entity actor, UnitDefinition type, EntityId id)
    {
        if (type.AmmoSupplier is not null && _ammoSuppliers.Add(id.Value)) _supplierOrder = null;
        if (type.Ammo is null) return;
        actor.Add(new AmmoState(type.Ammo));
        actor.Add(new AmmoServiceState());
        if (type.OnAmmoDepleted != AmmoDepletion.None && _ammoPolicies.Add(id.Value)) _policyOrder = null;
    }

    private void UpdateAmmoRequests()
    {
        if (_ammoPolicies.Count == 0) return;
        bool fieldRequests = false;
        foreach (uint value in _policyOrder ??= _ammoPolicies.ToArray())
        {
            var actor = _entityHandles[_indices[new EntityId(value)]];
            var ammo = actor.Get<AmmoState>();
            var service = actor.Get<AmmoServiceState>();
            if (ammo.Full)
            {
                if (service.Requested) CompleteAmmoRequest(actor, service);
                continue;
            }
            if (!IsOnMap(actor)) continue;
            var type = TypeOf(actor);
            if (!service.Requested)
            {
                if (!AmmoService.Depleted(type, ammo, actor.Get<CombatState>().Weapons)) continue;
                service.RequestedAt = Tick;
            }
            if (IsAircraft(actor) && type.OnAmmoDepleted != AmmoDepletion.RequestSupply)
            {
                // A manual move or stop can interrupt a return. A new attack can request it again.
                if (service.RequestedAt == Tick || actor.Get<OrderState>() is { HasOrder: true, ActiveOrder.Kind:
                    UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.Patrol or UnitActionKind.AttackContact or UnitActionKind.ForceFire })
                    RequestAirService(actor, type.OnAmmoDepleted == AmmoDepletion.ReturnAndResume);
                continue;
            }
            if (service.Supplier != default && !SupplyTripActive(actor, service.Supplier))
                service.Supplier = default;
            fieldRequests = true;
        }
        if (fieldRequests) AdvanceAmmoSuppliers();
    }

    private bool ReloadAtStation(Entity actor, int interval)
    {
        if (!actor.Has<AmmoState>()) return true;
        var service = actor.Get<AmmoServiceState>();
        if (!AmmoService.AdvanceReload(actor.Get<AmmoState>(), service, interval)) return false;
        if (service.Requested) CompleteAmmoRequest(actor, service);
        return true;
    }
}
