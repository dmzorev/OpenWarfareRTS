using Frent;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int EscortReloadAltitude = FlightGroundContactHeight + 64;
    private enum SortiePhase { Ready, AttackPass, ExitPass, Returning, Reloading }

    private sealed class EscortSortie
    {
        public SortiePhase Phase;
        public long OrderTick, ReadyTick;
        public WorldPosition Exit;
    }

    private readonly Dictionary<EntityId, EscortSortie> _escortSorties = new();

    private void ApplyDroneReload(WorldCommand command)
    {
        foreach (int i in _orders.Recipients(command))
        {
            var controller = _entityHandles[i];
            var id = controller.Get<EntityIdentity>().Id;
            bool recalled = false;
            if (EscortActive(controller) && _escorts.TryGetValue(id.Value, out var escorts))
            {
                foreach (var droneId in escorts.Drones)
                {
                    if (!_escortSorties.TryGetValue(droneId, out var sortie)) continue;
                    int index = _indices[droneId];
                    var drone = _entityHandles[index];
                    int rounds = drone.Get<FlightState>().Ammo;
                    if (rounds <= 0 || rounds >= TypeOf(drone).Flight!.Ammo) continue;
                    recalled = true;
                    if (sortie.Phase is SortiePhase.Returning or SortiePhase.Reloading) continue;
                    sortie.Phase = SortiePhase.Returning;
                    sortie.ReadyTick = 0;
                    drone.Get<OrderState>().CombatTarget = default;
                    CancelWindups(index);
                }
            }
            if (!recalled) EmitEvent(new(Tick, WorldEventKind.InvalidOrder, id));
        }
    }

    private bool AtEscortReloadAltitude(Entity drone, WorldPosition point)
    {
        var type = TypeOf(drone);
        return point.Elevation <= FlightRelief.CruiseAt(point, type.Body, type.Flight!.Motion with { CruiseAltitude = EscortReloadAltitude });
    }

    private bool EscortContactPoint(Entity controller, WeaponDefinition payload, out WorldPosition point)
    {
        point = default;
        var orders = EscortOrderSource(controller).Get<OrderState>();
        if (!orders.HasOrder || orders.ActiveOrder.Kind != UnitActionKind.AttackContact ||
            DesignationMount(controller) is not { } designator ||
            !TryGetContact(controller.Get<OwnershipState>().Owner, orders.ActiveOrder.ContactId, out var contact) ||
            !designator.CanAttackContact(contact.Level) || !CanDesignateContact(payload, contact)) return false;
        long range = DesignationRange(controller, designator.Range);
        if (DistanceSquared(EscortPosition(controller), contact.Position) > range * range) return false;
        point = contact.Position;
        return true;
    }

    private bool TryEscortContact(int index, EntityId controllerId, WeaponDefinition payload, out WorldPosition point)
    {
        point = default;
        var drone = _entityHandles[index];
        var controller = _entityHandles[_indices[controllerId]];
        return !drone.Get<OrderState>().HasOrder &&
            (!_escortSorties.TryGetValue(drone.Get<EntityIdentity>().Id, out var sortie) || sortie.Phase == SortiePhase.AttackPass) &&
            EscortActive(controller) && InEscortRadius(controller, drone.Get<SpatialState>().Position) &&
            EscortContactPoint(controller, payload, out point);
    }

    private void UpdateEscortSortie(int index, Entity controller, UnitDefinition droneType, EscortSortie sortie, WorldPosition patrol)
    {
        var drone = _entityHandles[index];
        var position = drone.Get<SpatialState>().Position;
        var flight = drone.Get<FlightState>();
        ref var droneOrders = ref drone.Get<OrderState>();
        var goal = patrol;
        var anchor = EscortPosition(controller);
        var servicePoint = ClampEscortPoint(anchor with { X = anchor.X - 768 }, droneType);
        var payload = droneType.Weapon!;
        var order = EscortOrderSource(controller).Get<OrderState>();
        var designator = DesignationMount(controller);
        if (droneOrders.HasOrder && (!InEscortRadius(controller, position) ||
            !EscortOrderInRange(index, controller, droneOrders.ActiveOrder) ||
            droneOrders.ActiveOrder.Kind == UnitActionKind.Attack &&
            (!ValidTarget(index, droneOrders.ActiveOrder.Target, payload, out int forcedVictim, explicitOrder: true) ||
                !InEscortRadius(controller, _entityHandles[forcedVictim].Get<SpatialState>().Position))))
        {
            droneOrders.HasOrder = false;
            droneOrders.PendingOrders?.Clear();
            if (sortie.Phase is SortiePhase.AttackPass or SortiePhase.ExitPass) sortie.Phase = SortiePhase.Returning;
        }
        if (droneOrders.HasOrder && droneOrders.ActiveOrder.Kind == UnitActionKind.Move &&
            droneOrders.PendingOrders is { Count: > 0 } && DistanceSquared(position, droneOrders.ActiveOrder.Position) == 0)
            droneOrders.HasOrder = false;
        if (sortie.Phase == SortiePhase.Ready)
            while (!droneOrders.HasOrder && droneOrders.PendingOrders is { Count: > 0 }) _orders.StartOrder(index, droneOrders.PendingOrders.Dequeue());
        bool route = droneOrders.HasOrder && OrderTraits.IsEscortRoute(droneOrders.ActiveOrder.Kind);
        if (route && sortie.Phase == SortiePhase.Ready)
        {
            _orders.AdvanceOrder(index, ref droneOrders.ActiveOrder, escortRoute: true, escortWeapon: payload);
            if (droneOrders.CombatTarget == default) return;
        }
        var routeTarget = droneOrders.CombatTarget;
        droneOrders.CombatTarget = default;
        bool manual = droneOrders.HasOrder;
        int victim = -1;
        EntityId attack = default;
        if (!manual) attack = EscortAttackTarget(controller, index, payload, out victim);
        else if (route && ValidTarget(index, routeTarget, payload, out victim) && _stances.AllowsAutomaticTarget(index, victim, payload) &&
            (_stances[droneOrders.Stance].CanPursue || InWeaponRange(index, victim, payload.Range, payload)))
            attack = routeTarget;
        else if (droneOrders.ActiveOrder.Kind == UnitActionKind.Attack &&
            _indices.TryGetValue(droneOrders.ActiveOrder.Target, out victim))
            attack = droneOrders.ActiveOrder.Target;
        WorldPosition aim = default;
        bool valid = !manual && EscortContactPoint(controller, payload, out aim);
        if (attack != default)
        {
            aim = _entityHandles[victim].Get<SpatialState>().Position;
            long range = manual || designator is null ? EscortProfile(controller)!.Radius : DesignationRange(controller, designator.Range);
            valid = DistanceSquared(anchor, aim) <= range * range;
        }
        long orderTick = manual ? droneOrders.OrderStarted : order.OrderStarted;
        bool sustained = route || !manual && order.ActiveOrder.Kind is (UnitActionKind.AttackMove or UnitActionKind.AttackContact);
        if (sortie.Phase is SortiePhase.AttackPass or SortiePhase.ExitPass && (!valid || sortie.OrderTick != orderTick))
            sortie.Phase = SortiePhase.Returning;
        if (sortie.Phase == SortiePhase.Returning && flight.Ammo == droneType.Flight!.Ammo)
            sortie.Phase = SortiePhase.Ready;
        if (sortie.Phase == SortiePhase.Returning && DistanceSquared(position, servicePoint) <= 512L * 512)
        {
            sortie.Phase = SortiePhase.Reloading;
            sortie.ReadyTick = 0;
        }
        if (sortie.Phase == SortiePhase.Reloading)
        {
            if (DistanceSquared(position, servicePoint) > 1024L * 1024)
            { sortie.Phase = SortiePhase.Returning; sortie.ReadyTick = 0; }
            else if (EscortOrderSource(controller).Get<MotionState>().Moving || !AtEscortReloadAltitude(drone, position)) sortie.ReadyTick = 0;
            else
            {
                if (sortie.ReadyTick == 0) sortie.ReadyTick = Tick + EscortProfile(controller)!.ReloadTicks;
                if (Tick >= sortie.ReadyTick)
                {
                    sortie.Phase = SortiePhase.Ready;
                    sortie.ReadyTick = 0;
                    flight.Ammo = droneType.Flight!.Ammo;
                    if (manual && droneOrders.ActiveOrder.Kind == UnitActionKind.Attack)
                        droneOrders.HasOrder = valid = false;
                    if (route)
                    {
                        if (droneOrders.ActiveOrder.Kind == UnitActionKind.AttackMove) _orders.Combat.ResumeAttackMove(index);
                        else if (droneOrders.ActiveOrder.Kind == UnitActionKind.Patrol)
                            _orders.Patrol.AdvancePatrol(index, droneOrders.ActiveOrder.PatrolPoint, arrived: false);
                        else droneOrders.LastAnchor = null;
                        return;
                    }
                }
            }
        }
        if (sortie.Phase == SortiePhase.Ready && flight.Ammo > 0 && valid && (sustained || sortie.OrderTick != orderTick))
        {
            sortie.OrderTick = orderTick;
            sortie.Phase = SortiePhase.AttackPass;
        }
        if (sortie.Phase == SortiePhase.ExitPass && DistanceSquared(position, sortie.Exit) <= 384L * 384)
            sortie.Phase = SortiePhase.AttackPass;
        if (sortie.Phase == SortiePhase.AttackPass)
        {
            droneOrders.CombatTarget = attack;
            goal = aim;
        }
        else if (sortie.Phase == SortiePhase.ExitPass) goal = sortie.Exit;
        else if (sortie.Phase is SortiePhase.Returning or SortiePhase.Reloading) goal = servicePoint;
        else if (manual && droneOrders.ActiveOrder.Kind == UnitActionKind.Move) goal = droneOrders.ActiveOrder.Position;
        else if (manual && droneOrders.ActiveOrder.Kind == UnitActionKind.HoldPosition) goal = position;
        if (route && sortie.Phase == SortiePhase.ExitPass)
            droneOrders.CombatTarget = attack;
        MoveEscort(index, goal, sortie.Phase == SortiePhase.AttackPass);
    }

    private void EscortGrenadeReleased(EntityId droneId, WorldPosition target, WorldPosition position, int remaining)
    {
        var sortie = _escortSorties[droneId];
        if (remaining == 0) { sortie.Phase = SortiePhase.Returning; return; }
        var type = TypeOf(_entityHandles[_indices[droneId]]);
        int heading = AirMovement.Heading((long)target.X - position.X, (long)target.Y - position.Y);
        var exit = Exit(heading + 96);
        if (DistanceSquared(exit, target) < 3072L * 3072) exit = Exit(heading - 256);
        if (DistanceSquared(exit, target) < 3072L * 3072) exit = Exit(heading + 256);
        if (DistanceSquared(exit, target) < 3072L * 3072) exit = Exit(heading + 512);
        sortie.Exit = exit;
        sortie.Phase = SortiePhase.ExitPass;

        WorldPosition Exit(int direction)
        {
            var vector = AirMovement.Direction(direction);
            return ClampEscortPoint(target with { X = target.X + vector.X / 16, Y = target.Y + vector.Y / 16 }, type);
        }
    }

    private void WriteEscortSorties(BinaryWriter writer)
    {
        writer.Write(_escortSorties.Count);
        foreach (var (drone, sortie) in _escortSorties.OrderBy(pair => pair.Key.Value))
        {
            writer.Write(drone.Value); writer.Write((int)sortie.Phase);
            writer.Write(sortie.OrderTick); writer.Write(sortie.ReadyTick);
            writer.Write(sortie.Exit.X); writer.Write(sortie.Exit.Y); writer.Write(sortie.Exit.Elevation);
        }
    }

    private void RestoreEscortSorties(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        int expected = _droneControllers.Values.Count(link => EscortProfile(_entityHandles[_indices[link.Controller]])!.ReloadTicks != 0);
        if (count != expected) throw new InvalidDataException("Invalid drone sortie count.");
        uint previous = 0;
        for (int i = 0; i < count; i++)
        {
            var id = new EntityId(reader.ReadUInt32());
            var phase = (SortiePhase)reader.ReadInt32();
            long order = reader.ReadInt64(), ready = reader.ReadInt64();
            var exit = new WorldPosition(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            if (id.Value <= previous || !Enum.IsDefined(phase) || order < 0 || order > Tick || ready < 0 || ready > Tick + 1000000 ||
                !_droneControllers.TryGetValue(id, out var link) || EscortProfile(_entityHandles[_indices[link.Controller]])!.ReloadTicks == 0 ||
                !_escortSorties.TryAdd(id, new() { Phase = phase, OrderTick = order, ReadyTick = ready, Exit = exit }))
                throw new InvalidDataException("Invalid drone sortie state.");
            previous = id.Value;
        }
    }
}
