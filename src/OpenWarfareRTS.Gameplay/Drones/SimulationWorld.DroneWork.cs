using Frent;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private Entity UtilityDroneController(EntityId drone)
    {
        if (!_droneControllers.TryGetValue(drone, out var link)) return default;
        var host = _entityHandles[_indices[link.Controller]];
        return TypeOf(host).DroneEscort is { Role: not DroneEscortRole.Combat } ? host : default;
    }

    private bool UpdateEngineeringController(int index, DroneEscortDefinition escort)
    {
        var host = _entityHandles[index];
        ref var orders = ref host.Get<OrderState>();
        if (!orders.HasOrder) return false;
        var order = orders.ActiveOrder;
        WorldPosition position;
        if (order.Kind == UnitActionKind.Build)
        {
            if (_construction?.TryGetBuildSite(host, order.Target, out position) != true)
            {
                FinishDroneWork(index, ref orders);
                return true;
            }
        }
        else
        {
            bool repair = IsDroneRepairOrder(host, order);
            if (!repair && order.Kind is not (UnitActionKind.UpgradeSupport or UnitActionKind.Capture)) return false;
            if (!TryGetEntity(order.Target, out var target) || !IsOnMap(target) ||
                (repair ? OrderWeapon(index, repair: true, target: order.Target) is not { } weapon ||
                    !ValidTarget(index, order.Target, weapon, out _) : order.Kind == UnitActionKind.Capture
                    ? _capture?.CanStart(host, order.Target) != true : !CanSupportUpgradeProject(host, order.Target)))
            {
                FinishDroneWork(index, ref orders);
                return true;
            }
            position = target.Get<SpatialState>().Position;
        }
        orders.OrderPhase = ReachDroneWork(index, position, escort.Radius);
        return true;
    }

    private void UpdateSupplyController(int index, DroneEscortDefinition escort)
    {
        var host = _entityHandles[index];
        ref var truck = ref host.Get<TruckState>();
        ref var orders = ref host.Get<OrderState>();
        truck.Station = default;
        if (orders.HasOrder || !truck.Automatic) return;
        uint owner = host.Get<OwnershipState>().Owner;
        if (DepletedSupply(truck.Mine)) truck.Mine = default;
        if (truck.Mine == default) truck.Mine = NearestSupplyStation(host, owner, returning: false);
        if (!TrySupplyStation(truck.Mine, owner, returning: false, out var mine))
        {
            Halt(index);
            orders.OrderPhase = OrderPhase.Waiting;
            return;
        }
        orders.OrderPhase = ReachDroneWork(index, mine.Get<SpatialState>().Position, escort.Radius);
        if (orders.OrderPhase == OrderPhase.Engaging) truck.Station = truck.Mine;
    }

    private OrderPhase ReachDroneWork(int index, WorldPosition site, int radius)
    {
        var host = _entityHandles[index];
        var identity = host.Get<EntityIdentity>();
        var position = host.Get<SpatialState>().Position;
        int reach = radius - 768;
        if (DistanceSquared(position, site) <= (long)reach * reach && StopAllowed(identity.Type, position))
        {
            Halt(index);
            return OrderPhase.Engaging;
        }
        if (!host.Get<MotionState>().Moving && (Tick + identity.Id.Value) % 4 == 0)
        {
            int bearing = AirMovement.Heading((long)position.X - site.X, (long)position.Y - site.Y);
            var type = TypeOf(host);
            for (int step = 0; step < 8; step++)
            {
                int offset = (step + 1) / 2 * 128 * (step % 2 == 0 ? 1 : -1);
                var heading = AirMovement.Direction(bearing + offset);
                var point = ClampEscortPoint(new(site.X + (int)((long)heading.X * (reach - 128) / 65536),
                    site.Y + (int)((long)heading.Y * (reach - 128) / 65536), site.Elevation), type);
                if (!CanApproachSupply(identity.Type, position, point) || !SetTarget(index, point, requireMove: true)) continue;
                break;
            }
        }
        return host.Get<MotionState>().Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
    }

    private void UpdateUtilityDrone(int index, Entity host)
    {
        var drone = _entityHandles[index];
        ref var orders = ref drone.Get<OrderState>();
        var parent = host.Get<OrderState>();
        bool active = EscortActive(host) && !UpgradeImmobilizes(host);
        if (TypeOf(host).DroneEscort!.Role == DroneEscortRole.Supply)
        {
            ref var truck = ref drone.Get<TruckState>();
            var job = host.Get<TruckState>();
            bool collecting = active && !parent.HasOrder && job.Automatic && job.Station != default;
            bool unloading = active && !parent.HasOrder && truck.Cargo > 0 && job.Station == default &&
                (job.Automatic || EscortProfile(host)!.Deployment != DroneDeployment.Airborne);
            truck.Automatic = collecting || unloading;
            if (truck.Automatic)
                UpdateSupplyOrder(index, job.Station, host.Get<EntityIdentity>().Id);
            else
            {
                truck.Station = default;
                truck.Arrival = 0;
            }
            return;
        }
        if (!active || !parent.HasOrder || parent.OrderPhase != OrderPhase.Engaging || !IsEngineeringDroneOrder(host, parent.ActiveOrder))
        {
            if (orders.HasOrder) FinishDroneWork(index, ref orders);
            return;
        }

        var delegated = parent.ActiveOrder;
        if (delegated.Kind is UnitActionKind.Ability or UnitActionKind.Repair)
            delegated = new(UnitActionKind.Repair, default, delegated.Target,
                Ability: MountAbility(drone.Get<EntityIdentity>().Type, 0));
        if (!orders.HasOrder || orders.ActiveOrder != delegated)
        {
            CancelWindups(index);
            orders.ActiveOrder = delegated;
            orders.HasOrder = true;
            orders.OrderStarted = Tick;
            orders.CombatTarget = default;
        }
        switch (delegated.Kind)
        {
            case UnitActionKind.Build: _construction!.UpdateOrder(drone, delegated); break;
            case UnitActionKind.Capture: _capture!.Advance(drone, Tick); break;
            case UnitActionKind.UpgradeSupport: UpdateUpgradeSupport(index); break;
            case UnitActionKind.Repair: UpdateAbilityOrder(index); break;
        }
    }

    private bool IsEngineeringDroneOrder(Entity host, UnitOrder order) =>
        order.Kind is UnitActionKind.Build or UnitActionKind.Capture or UnitActionKind.UpgradeSupport || IsDroneRepairOrder(host, order);

    private bool IsDroneRepairOrder(Entity actor, UnitOrder order) =>
        order.Kind == UnitActionKind.Repair || order.Kind == UnitActionKind.Ability &&
        TypeOf(actor).Weapons[AbilityMount(actor.Get<EntityIdentity>().Type, order.Ability)].Weapon.Effect == WeaponEffect.Repair;

    private void FinishDroneWork(int index, ref OrderState orders)
    {
        orders.HasOrder = false;
        orders.OrderPhase = OrderPhase.Idle;
        orders.CombatTarget = default;
        ClearAutomaticAim(index);
        Halt(index);
    }
}
