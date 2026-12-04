using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private sealed class EscortState(int count)
    {
        public readonly EntityId[] Drones = new EntityId[count];
        public int NextSlot;
    }

    private readonly SortedDictionary<uint, EscortState> _escorts = new();
    private readonly Dictionary<EntityId, (EntityId Controller, int Slot)> _droneControllers = new();
    private readonly SortedSet<uint> _lostEscortControllers = [];
    private readonly Dictionary<int, int> _escortTypes = new();
    private bool _escortsNeedDeployment;

    private void CompileEscortTypes()
    {
        for (int i = 0; i < _types.Length; i++)
        {
            if (_types[i].DroneEscort is not { } escort) continue;
            int drone = Array.FindIndex(_types, type => type.Id == escort.Unit);
            if (drone < 0 || !escort.CanUse(_types[drone]))
                throw new ArgumentException($"{_types[i].Id} requires a dedicated hover escort with one damage weapon.");
            _escortTypes.Add(i, drone);
        }
    }

    private void DeployEscorts()
    {
        if (!_escortsNeedDeployment) return;
        _escortsNeedDeployment = false;
        foreach (var (value, state) in _escorts)
        {
            StepCancellation.ThrowIfCancellationRequested();
            if (state.NextSlot == state.Drones.Length) continue;
            var id = new EntityId(value);
            var controller = _entityHandles[_indices[id]];
            uint owner = controller.Get<OwnershipState>().Owner;
            if (owner == 0) continue;
            if (IsConstructing(controller) || !IsOnMap(controller)) { _escortsNeedDeployment = true; continue; }
            int type = _escortTypes[controller.Get<EntityIdentity>().Type];
            var droneType = _types[type];
            if (Width < 2 * droneType.Body.HalfWidth || Depth < 2 * droneType.Body.HalfHeight) continue;
            InitializeFlightTerrain();
            while (state.NextSlot < state.Drones.Length)
            {
                int slot = state.NextSlot;
                var point = EscortPosition(controller, droneType, slot);
                point = point with { Elevation = FlightCruiseAt(point, droneType) };
                if (!FlightPlacementAllowed(droneType, point, owner)) break;
                var drone = Spawn(type, point, owner);
                state.Drones[slot] = drone;
                state.NextSlot++;
                _droneControllers.Add(drone, (id, slot));
                EmitEvent(new(Tick, WorldEventKind.Spawned, drone, point, type, Owner: owner));
            }
            _escortsNeedDeployment |= state.NextSlot < state.Drones.Length;
        }
    }

    private WorldPosition EscortPosition(Entity controller, UnitDefinition drone, int slot)
    {
        var center = controller.Get<SpatialState>().Position;
        var (x, y) = slot switch { 0 => (-1024, 0), 1 => (512, -896), _ => (512, 896) };
        return new(Math.Clamp(center.X + x, drone.Body.HalfWidth, Width - drone.Body.HalfWidth),
            Math.Clamp(center.Y + y, drone.Body.HalfHeight, Depth - drone.Body.HalfHeight), center.Elevation);
    }

    private void RemoveEscortLinks(EntityId id, bool wreck, bool removingController = true)
    {
        if (_droneControllers.Remove(id, out var link))
            _escorts[link.Controller.Value].Drones[link.Slot] = default;
        if (!_escorts.TryGetValue(id.Value, out var state)) return;
        foreach (var drone in state.Drones)
            if (drone != default) DestroyIndex(_indices[drone], wreck);
        if (removingController) _escorts.Remove(id.Value);
        else state.NextSlot = state.Drones.Length;
    }

    private bool EscortActive(Entity controller) => !_lostEscortControllers.Contains(controller.Get<EntityIdentity>().Id.Value) &&
        IsOnMap(controller) && !IsConstructing(controller);

    private bool InEscortRadius(Entity controller, WorldPosition point)
    {
        long radius = TypeOf(controller).DroneEscort!.Radius;
        return DistanceSquared(controller.Get<SpatialState>().Position, point) <= radius * radius;
    }

    private bool CanEscortAttack(Entity controller, EntityId target)
    {
        if (!_escorts.TryGetValue(controller.Get<EntityIdentity>().Id.Value, out var state) || !EscortActive(controller) ||
            !_indices.TryGetValue(target, out int victim) || !InEscortRadius(controller, _entityHandles[victim].Get<SpatialState>().Position)) return false;
        foreach (var drone in state.Drones)
            if (drone != default && ValidTarget(_indices[drone], target, TypeOf(_entityHandles[_indices[drone]]).Weapon!, out _, explicitOrder: true))
                return true;
        return false;
    }

    private EntityId EscortAttackTarget(Entity controller, int drone, WeaponDefinition weapon, out int victim)
    {
        var orders = controller.Get<OrderState>();
        var target = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Attack ? orders.ActiveOrder.Target : default;
        if (ValidTarget(drone, target, weapon, out victim, explicitOrder: true) &&
            InEscortRadius(controller, _entityHandles[victim].Get<SpatialState>().Position)) return target;
        victim = -1;
        return default;
    }

    private void UpdateEscortOrder(int index, EntityId controllerId, int slot)
    {
        var drone = _entityHandles[index];
        var controller = _entityHandles[_indices[controllerId]];
        ref var orders = ref drone.Get<OrderState>();
        if (!EscortActive(controller))
        {
            Halt(index);
            orders.CombatTarget = default;
            orders.OrderPhase = OrderPhase.Idle;
            return;
        }

        var type = TypeOf(drone);
        var position = drone.Get<SpatialState>().Position;
        var goal = EscortPosition(controller, type, slot);
        bool engaging = false;
        if (InEscortRadius(controller, position) && EscortAttackTarget(controller, index, type.Weapon!, out int victim) is { Value: not 0 } target)
        {
            orders.CombatTarget = target;
            engaging = InWeaponRange(index, victim, type.Weapon!.Range, type.Weapon);
            goal = _entityHandles[victim].Get<SpatialState>().Position;
        }

        ref var motion = ref drone.Get<MotionState>();
        int tolerance = motion.Moving ? 160 : 384;
        if (engaging || DistanceSquared(position, goal) <= (long)tolerance * tolerance) Halt(index);
        else SetTarget(index, goal);
        orders.OrderPhase = motion.Moving ? OrderPhase.Moving : engaging ? OrderPhase.Engaging : OrderPhase.Idle;
    }

    private int EscortWeaponTarget(int index, EntityId controllerId, WeaponDefinition weapon, EntityId previous)
    {
        var drone = _entityHandles[index];
        var controller = _entityHandles[_indices[controllerId]];
        if (!EscortActive(controller) || !InEscortRadius(controller, drone.Get<SpatialState>().Position)) return -1;
        if (EscortAttackTarget(controller, index, weapon, out int victim) != default)
            return InWeaponRange(index, victim, weapon.Range, weapon) ? victim : -1;
        if (ValidTarget(index, previous, weapon, out victim) && InWeaponRange(index, victim, weapon.Range, weapon) &&
            InEscortRadius(controller, _entityHandles[victim].Get<SpatialState>().Position)) return victim;
        return (Tick + drone.Get<EntityIdentity>().Id.Value) % 4 == 0 ? AcquireWeaponTarget(index, weapon, withinEscort: controllerId) : -1;
    }

    private void WriteEscorts(BinaryWriter writer)
    {
        writer.Write(_escorts.Count);
        foreach (var (id, state) in _escorts)
        {
            writer.Write(id); writer.Write(state.NextSlot);
            foreach (var drone in state.Drones) writer.Write(drone.Value);
        }
    }

    private void RestoreEscorts(BinaryReader reader)
    {
        if (reader.ReadInt32() != _escorts.Count) throw new InvalidDataException("Invalid escort controller count.");
        _escortsNeedDeployment = true;
        foreach (var (id, state) in _escorts)
        {
            if (reader.ReadUInt32() != id) throw new InvalidDataException("Invalid escort controller ID.");
            state.NextSlot = reader.ReadInt32();
            if ((uint)state.NextSlot > state.Drones.Length) throw new InvalidDataException("Invalid escort slot.");
            var controller = _entityHandles[_indices[new(id)]];
            for (int slot = 0; slot < state.Drones.Length; slot++)
            {
                var drone = new EntityId(reader.ReadUInt32());
                if (drone == default) continue;
                if (slot >= state.NextSlot || !TryGetEntity(drone, out var actor) ||
                    actor.Get<EntityIdentity>().Type != _escortTypes[controller.Get<EntityIdentity>().Type] ||
                    actor.Get<OwnershipState>().Owner != controller.Get<OwnershipState>().Owner || !_droneControllers.TryAdd(drone, (new(id), slot)))
                    throw new InvalidDataException("Invalid attached drone.");
                state.Drones[slot] = drone;
            }
        }
    }
}
