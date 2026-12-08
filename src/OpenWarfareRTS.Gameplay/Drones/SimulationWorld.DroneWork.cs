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
        if (!orders.HasOrder) return TryStartDroneAutoRepair(index, escort);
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
            if (!repair && order.Kind is not (UnitActionKind.UpgradeSupport or UnitActionKind.Capture))
                return TryStartDroneAutoRepair(index, escort);
            if (!TryGetEntity(order.Target, out var target) || !IsOnMap(target) ||
                (repair ? OrderWeapon(index, repair: true, target: order.Target) is not { } weapon ||
                    !ValidTarget(index, order.Target, weapon, out _) : order.Kind == UnitActionKind.Capture
                    ? _capture?.CanStart(host, order.Target) != true : !CanSupportUpgradeProject(host, order.Target)))
            {
                FinishDroneWork(index, ref orders);
                return true;
            }
            position = target.Get<SpatialState>().Position;
            if (repair && orders.SuspendedOrder is { } route &&
                (AutomaticRepairWeapon(index, order.Target) is null || route.Kind != UnitActionKind.Defend &&
                    (orders.Stance == UnitStance.HoldFire ||
                     !WithinDroneWorkRange(host.Get<SpatialState>().Position, position, escort.Radius))))
            {
                FinishDroneWork(index, ref orders);
                return true;
            }
        }
        orders.OrderPhase = ReachDroneWork(index, position, escort.Radius);
        return true;
    }

    private bool TryStartDroneAutoRepair(int index, DroneEscortDefinition escort)
    {
        var host = _entityHandles[index];
        ref var orders = ref host.Get<OrderState>();
        if (orders.Stance == UnitStance.HoldFire ||
            orders.HasOrder && orders.ActiveOrder.Kind is not (UnitActionKind.AttackMove or UnitActionKind.HoldPosition) ||
            (Tick + host.Get<EntityIdentity>().Id.Value) % 4 != 0 ||
            AutomaticRepairWeapon(index) is not { } weapon) return false;

        var position = host.Get<SpatialState>().Position;
        if (!StopAllowed(host.Get<EntityIdentity>().Type, position)) return false;
        int target = AcquireWeaponTarget(index, weapon, escort.Radius - DroneWorkMargin, guard: true, guardCenter: position);
        if (target < 0) return false;
        var resume = orders.HasOrder ? orders.ActiveOrder : new UnitOrder(UnitActionKind.Stop, default);
        return SuspendForDroneRepair(index, _entityHandles[target].Get<EntityIdentity>().Id, resume);
    }

    private bool SuspendForDroneRepair(int index, EntityId target, UnitOrder resume)
    {
        if (!StartOrder(index, new(UnitActionKind.Repair, default, target))) return false;
        _entityHandles[index].Get<OrderState>().SuspendedOrder = resume;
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

    private const int DroneWorkMargin = 768;

    private static bool WithinDroneWorkRange(WorldPosition position, WorldPosition site, int radius)
    {
        long reach = radius - DroneWorkMargin;
        return DistanceSquared(position, site) <= reach * reach;
    }

    private OrderPhase ReachDroneWork(int index, WorldPosition site, int radius)
    {
        var host = _entityHandles[index];
        var identity = host.Get<EntityIdentity>();
        var position = host.Get<SpatialState>().Position;
        if (WithinDroneWorkRange(position, site, radius) && StopAllowed(identity.Type, position))
        {
            Halt(index);
            return OrderPhase.Engaging;
        }
        ref var motion = ref host.Get<MotionState>();
        if (motion.Moving && WithinDroneWorkRange(motion.Target, site, radius)) return OrderPhase.Approaching;
        if ((Tick + identity.Id.Value) % 4 == 0)
        {
            if (TryDroneWorkPosition(host, site, radius, out var point) && SetTarget(index, point, requireMove: true))
                return OrderPhase.Approaching;
            Halt(index);
        }
        return motion.Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
    }

    private bool TryDroneWorkPosition(Entity host, WorldPosition site, int radius, out WorldPosition point)
    {
        var identity = host.Get<EntityIdentity>();
        var position = host.Get<SpatialState>().Position;
        if (WithinDroneWorkRange(position, site, radius) && StopAllowed(identity.Type, position))
        {
            point = position;
            return true;
        }

        var type = TypeOf(host);
        int approach = radius - DroneWorkMargin - 128;
        int bearing = AirMovement.Heading((long)position.X - site.X, (long)position.Y - site.Y);
        for (int step = 0; step < 8; step++)
        {
            int offset = (step + 1) / 2 * 128 * (step % 2 == 0 ? 1 : -1);
            var heading = AirMovement.Direction(bearing + offset);
            point = ClampEscortPoint(new(site.X + (int)((long)heading.X * approach / 65536),
                site.Y + (int)((long)heading.Y * approach / 65536), site.Elevation), type);
            if (CanStage(point) && (_navigation is null ||
                SelectRoutePlanner(identity.Type, position, point).CanReach(identity.Type, type.Locomotor, position, point, StepCancellation)))
                return true;
        }

        // A narrow channel or shoreline can intersect the work area between all eight samples.
        if (_navigation is not null &&
            SelectRoutePlanner(identity.Type, position, site).ResolveDestinationWithin(
                identity.Type, type.Locomotor, position, site, radius - DroneWorkMargin, CanStage, out point, StepCancellation))
            return true;

        point = default;
        return false;

        bool CanStage(WorldPosition candidate) => StopAllowed(identity.Type, candidate) &&
            (_motion ?? _combatIndex)?.ClearPlacement(candidate, out _, type.Body, ignore: identity.Id) != false;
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
        TypeOf(actor).Abilities[order.Ability].Kind == AbilityKind.Weapon &&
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
