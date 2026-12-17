using Frent;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly HashSet<EntityId> _dockedDrones = [];
    private readonly SortedSet<uint> _patrollingDroneCarriers = [];

    private bool HasDroneHangarState => _dockedDrones.Count != 0 || _patrollingDroneCarriers.Count != 0;
    private bool IsDockedDrone(EntityId id) => _dockedDrones.Count != 0 && _dockedDrones.Contains(id);

    private bool DroneDeploymentNeeded(int index, Entity host)
    {
        if (!EscortActive(host) || UpgradeImmobilizes(host)) return false;
        var drone = _entityHandles[index];
        var sortie = _escortSorties.GetValueOrDefault(drone.Get<EntityIdentity>().Id);
        if (sortie?.Phase is SortiePhase.Returning or SortiePhase.Reloading) return false;
        if (_patrollingDroneCarriers.Contains(host.Get<EntityIdentity>().Id.Value)) return true;

        var orders = host.Get<OrderState>();
        switch (EscortProfile(host)!.Role)
        {
            case DroneEscortRole.Engineering:
                return orders.HasOrder && orders.OrderPhase == OrderPhase.Engaging &&
                    IsEngineeringDroneOrder(host, orders.ActiveOrder);
            case DroneEscortRole.Supply:
                var supply = host.Get<TruckState>();
                return !orders.HasOrder && (supply.Automatic && supply.Station != default || drone.Get<TruckState>().Cargo > 0);
            default:
                var source = EscortOrderSource(host).Get<OrderState>();
                var weapon = TypeOf(drone).Weapon!;
                if (sortie is not null)
                {
                    if (sortie.Phase != SortiePhase.Ready) return true;
                    if (source.ActiveOrder.Kind == UnitActionKind.Attack && sortie.OrderTick == source.OrderStarted &&
                        !drone.Get<OrderState>().HasOrder) return false;
                }
                return drone.Get<OrderState>().HasOrder || EscortAttackTarget(host, index, weapon, out _) != default ||
                    EscortContactPoint(host, weapon, out _);
        }
    }

    private void UpdateDockedDrone(int index, Entity host)
    {
        var drone = _entityHandles[index];
        var id = drone.Get<EntityIdentity>().Id;
        if (_escortSorties.TryGetValue(id, out var sortie) && sortie.Phase == SortiePhase.Reloading)
        {
            if (Tick < sortie.ReadyTick) return;
            drone.Get<AmmoState>().RefillAll();
            sortie.Phase = SortiePhase.Ready;
            sortie.ReadyTick = 0;
        }
        if (!DroneDeploymentNeeded(index, host)) return;

        var type = TypeOf(drone);
        var point = ClampEscortPoint(EscortPosition(host), type);
        bool orbital = CurrentOrbits != null && EscortProfile(host)!.Role == DroneEscortRole.Supply;
        if (!orbital)
        {
            int altitude = Math.Max(EscortReloadAltitude, point.Elevation - GroundHeight(point) + 128);
            var launchFlight = type.Flight!.Motion with { CruiseAltitude = altitude };
            point = point with { Elevation = FlightRelief.CruiseAt(point, type.Body, launchFlight) };
            if (!FlightPlacementAllowed(type, point, drone.Get<OwnershipState>().Owner)) return;
        }

        _dockedDrones.Remove(id);
        drone.Get<SpatialState>() = new(point);
        drone.Get<FlightState>().Phase = orbital ? FlightPhase.Flying : FlightPhase.TakingOff;
        _motionIndexDirty = true;
    }

    // Signed orbital lanes have no terrain cruise floor. Supply and cargo still use the normal dock scheduler.
    private bool FlyOrbitalSupplyDrone(int index, EntityId carrier, int slot)
    {
        var host = _entityHandles[_indices[carrier]];
        var profile = EscortProfile(host)!;
        if (profile.Role != DroneEscortRole.Supply) return false;
        var drone = _entityHandles[index];
        var type = TypeOf(drone);
        var point = EscortPosition(host);
        bool returning = !DroneDeploymentNeeded(index, host);
        if (!returning && TryGetEntity(drone.Get<TruckState>().Station, out var station) && station != host)
        {
            point = station.Get<SpatialState>().Position;
            int lane = (2 * slot + 1 - profile.Count) * 1024 / profile.Count;
            point = ClampEscortPoint(point with { X = point.X + lane, Y = point.Y - lane }, type);
        }
        ref var spatial = ref drone.Get<SpatialState>();
        spatial.Position = CurrentOrbits!.Step(spatial.Position, point, type.Flight!.Speed);
        if (returning && spatial.Position == point && profile.Deployment != DroneDeployment.Airborne)
            DockDrone(index, drone, point, profile.ReloadTicks);
        return true;
    }

    private bool ReturnDroneToHangar(int index, EntityId carrier)
    {
        var host = _entityHandles[_indices[carrier]];
        var escort = EscortProfile(host)!;
        if (escort.Deployment == DroneDeployment.Airborne || DroneDeploymentNeeded(index, host)) return false;
        if (!IsOnMap(EscortOrderSource(host))) return false;

        var drone = _entityHandles[index];
        var type = TypeOf(drone);
        var point = ClampEscortPoint(EscortPosition(host), type);
        var position = drone.Get<SpatialState>().Position;
        bool near = DistanceSquared(position, point) <= 768L * 768;
        if (near)
        {
            int altitude = Math.Max(EscortReloadAltitude, point.Elevation - GroundHeight(point) + 128);
            var lowFlight = type.Flight!.Motion with { CruiseAltitude = altitude };
            int approach = FlightRelief.CruiseAt(position, type.Body, lowFlight);
            if (DistanceSquared(position, point) <= 256L * 256 && Math.Abs(position.Elevation - approach) <= lowFlight.VerticalSpeed)
                DockDrone(index, drone, point, escort.ReloadTicks);
            else
                Approach(point, altitude);
        }
        else Approach(point, null);
        return true;

        void Approach(WorldPosition goal, int? altitude)
        {
            ref var orders = ref drone.Get<OrderState>();
            orders.CombatTarget = default;
            orders.OrderPhase = OrderPhase.Approaching;
            FlyAircraft(drone, goal, DistanceSquared(position, goal) != 0, altitude);
        }
    }

    private void DockDrone(int index, Entity drone, WorldPosition point, int reloadTicks)
    {
        ref var orders = ref drone.Get<OrderState>();
        FinishDroneWork(index, ref orders);
        orders.PendingOrders?.Clear();
        CancelWindups(index);
        var flight = drone.Get<FlightState>();
        flight.Phase = FlightPhase.Landed;
        flight.Speed = 0;
        flight.MovementRequested = false;
        flight.WorkTarget = default;
        drone.Get<SpatialState>() = new(point);
        var id = drone.Get<EntityIdentity>().Id;
        if (_escortSorties.TryGetValue(id, out var sortie))
        {
            bool needsReload = !drone.Get<AmmoState>().Full;
            sortie.Phase = needsReload ? SortiePhase.Reloading : SortiePhase.Ready;
            sortie.ReadyTick = needsReload ? Tick + reloadTicks : 0;
        }
        _dockedDrones.Add(id);
        _motionIndexDirty = true;
    }

    private void ApplyDronePatrol(WorldCommand command)
    {
        foreach (int index in _orders.Recipients(command))
        {
            var host = _entityHandles[index];
            var id = host.Get<EntityIdentity>().Id;
            if (EscortProfile(host) is not { Deployment: DroneDeployment.TogglePatrol } escort || !EscortActive(host))
            {
                EmitEvent(new(Tick, WorldEventKind.InvalidOrder, id));
                continue;
            }

            if (command.Kind == CommandKind.LaunchDrones)
            {
                _patrollingDroneCarriers.Add(id.Value);
                continue;
            }

            _patrollingDroneCarriers.Remove(id.Value);
            var orders = host.Get<OrderState>();
            if (escort.Role == DroneEscortRole.Supply)
            {
                ref var truck = ref host.Get<TruckState>();
                truck.Automatic = false;
                truck.Station = default;
                if (!orders.HasOrder) Halt(index);
            }
            else if (orders.HasOrder && (escort.Role == DroneEscortRole.Engineering
                ? IsEngineeringDroneOrder(host, orders.ActiveOrder)
                : orders.ActiveOrder.Kind is UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.AttackContact))
                _orders.IssueOrder(index, new(UnitActionKind.Stop, default), queued: false);

            if (!_escorts.TryGetValue(id.Value, out var escorts)) continue;
            foreach (var drone in escorts.Drones)
            {
                if (drone == default || IsDockedDrone(drone)) continue;
                int worker = _indices[drone];
                ref var delegated = ref _entityHandles[worker].Get<OrderState>();
                delegated.PendingOrders?.Clear();
                FinishDroneWork(worker, ref delegated);
                if (_escortSorties.TryGetValue(drone, out var sortie) && sortie.Phase != SortiePhase.Ready)
                    sortie.Phase = SortiePhase.Returning;
            }
        }
    }

    private void WriteDroneHangars(BinaryWriter writer)
    {
        writer.Write(_dockedDrones.Count);
        foreach (var drone in _dockedDrones.OrderBy(d => d.Value)) writer.Write(drone.Value);
        writer.Write(_patrollingDroneCarriers.Count);
        foreach (var carrier in _patrollingDroneCarriers) writer.Write(carrier);
    }

    private void RestoreDroneHangars(BinaryReader reader)
    {
        _dockedDrones.Clear();
        int docked = reader.ReadInt32();
        if (docked < 0 || docked > _droneControllers.Count) throw new InvalidDataException("Invalid docked drone count.");
        for (int i = 0; i < docked; i++)
        {
            EntityId drone = new(reader.ReadUInt32());
            if (!_droneControllers.TryGetValue(drone, out var link) ||
                EscortProfile(_entityHandles[_indices[link.Controller]])!.Deployment == DroneDeployment.Airborne ||
                _entityHandles[_indices[drone]].Get<FlightState>().Phase != FlightPhase.Landed || !_dockedDrones.Add(drone))
                throw new InvalidDataException("Invalid docked drone.");
        }

        _patrollingDroneCarriers.Clear();
        int patrolling = reader.ReadInt32();
        if (patrolling < 0 || patrolling > _escorts.Count) throw new InvalidDataException("Invalid patrolling drone carrier count.");
        for (int i = 0; i < patrolling; i++)
        {
            EntityId carrier = new(reader.ReadUInt32());
            if (!TryGetEntity(carrier, out var host) || EscortProfile(host)?.Deployment != DroneDeployment.TogglePatrol ||
                !_patrollingDroneCarriers.Add(carrier.Value))
                throw new InvalidDataException("Invalid patrolling drone carrier.");
        }
    }
}
