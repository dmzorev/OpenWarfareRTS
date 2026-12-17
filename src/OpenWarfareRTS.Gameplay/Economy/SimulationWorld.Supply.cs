using Frent;
using OpenWarfareRTS.Core.Construction;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int DockRange = 1536;
    private const int NearbySupplyRange = 4 * WorldPosition.UnitsPerCell;

    private struct TruckState(bool automatic)
    {
        public bool Automatic = automatic, Returning;
        public EntityId Mine, Depot, Station;
        public int Cargo;
        public long Arrival;
    }

    private struct MineState(int remaining)
    {
        public int Remaining = remaining;
    }

    private struct ContainerState
    {
        public int Production, Loading;
        public EntityId Loader;
        public long Expires;
    }

    private readonly Dictionary<int, int> _supplyDrops = [];
    private readonly SortedSet<uint> _containerSources = [];
    private readonly List<EntityId> _expiredCargo = [];

    private void CompileSupplyDrops()
    {
        for (int i = 0; i < _types.Length; i++)
        {
            if (_types[i].Supply?.Lane is { } lane)
            {
                var stamp = _types[i].Footprint ?? throw new ArgumentException($"Missing footprint for {_types[i].Id}.");
                int row = (stamp.HalfHeight + lane.OffsetY) / stamp.CellSize;
                if (Math.Abs((long)lane.PickupX) >= stamp.HalfWidth - stamp.CellSize / 2 ||
                    Math.Abs((long)lane.OffsetY) > stamp.HalfHeight - stamp.CellSize / 2 ||
                    stamp.Cells.Count(c => c.Y == row && c.Navigation.Traverse == true) != stamp.Width)
                    throw new ArgumentException($"Missing through lane for {_types[i].Id}.");
            }
            if (_types[i].Supply is not { DropUnit: { } unit } truck) continue;
            int index = Array.FindIndex(_types, t => t.Id == unit);
            if (index < 0 || _types[index].Footprint != null ||
                _types[index].Supply?.Container is not { LifetimeTicks: > 0 } cargo || cargo.Size < truck.Capacity)
                throw new ArgumentException($"Missing or incompatible cargo {unit} for {_types[i].Id}.");
            _supplyDrops.Add(i, index);
        }
    }

    private (int Type, WorldPosition Position, int Amount) SupplyLoss(Entity actor)
    {
        int type = actor.Get<EntityIdentity>().Type;
        if (!_supplyDrops.TryGetValue(type, out int cargoType) || !IsOnMap(actor) || actor.Get<TruckState>().Cargo == 0)
            return default;
        var origin = actor.Get<SpatialState>().Position;
        // Put the load beside the wreck. Keep the original point in a narrow passage.
        ReadOnlySpan<(int X, int Y)> offsets = [(0, 1), (1, 0), (0, -1), (-1, 0)];
        int margin = Math.Max(_types[type].Body.HalfWidth, _types[type].Body.HalfHeight);
        foreach (var (x, y) in offsets)
        {
            var p = origin with { X = origin.X + x * WorldPosition.UnitsPerCell, Y = origin.Y + y * WorldPosition.UnitsPerCell };
            if (p.X < margin || p.Y < margin || p.X > Width - margin || p.Y > Depth - margin ||
                !StopAllowed(type, p) || _navigation != null &&
                !TerrainGeometry.Clear(GroundGrid(origin), origin, p, _types[type].Body, _types[type].Locomotor)) continue;
            return (cargoType, p, actor.Get<TruckState>().Cargo);
        }
        return (cargoType, origin, actor.Get<TruckState>().Cargo);
    }

    private void DropSupply(int type, WorldPosition position, int amount)
    {
        var cargo = SpawnFromRule(type, position, 0);
        _entityHandles[_indices[cargo]].Get<MineState>().Remaining = amount;
    }

    private readonly SortedSet<uint> _supplyMines = [], _supplyDepots = [];
    private readonly SortedDictionary<uint, (EntityId Truck, long Arrival)> _supplyDocks = new();
    // Sorted once on membership changes. Iterating SortedSet allocates a stack every tick.
    private readonly List<uint> _laneDepots = [];
    private readonly List<WorldPosition> _dockPoints = [];

    private void InitializeSupply(Entity actor, EntityId id, UnitDefinition type)
    {
        switch (type.Supply?.Role)
        {
            case SupplyRole.Truck:
                actor.Add(new TruckState(type.Abilities.Any(a => a.Kind == AbilityKind.Harvest && a.AutoCast)));
                break;
            case SupplyRole.Mine:
                actor.Add(new MineState(type.Supply.InitialAmount));
                _supplyMines.Add(id.Value);
                if (type.Supply.Container is { } spec)
                {
                    _containerSources.Add(id.Value);
                    actor.Add(new ContainerState { Expires = spec.LifetimeTicks > 0 ? Tick + spec.LifetimeTicks : 0 });
                }
                break;
            case SupplyRole.Depot:
                _supplyDepots.Add(id.Value);
                if (type.Supply.Lane != null)
                {
                    _laneDepots.Insert(~_laneDepots.BinarySearch(id.Value), id.Value);
                    actor.Add(new LaneState());
                }
                break;
        }
    }

    private void RemoveSupply(Entity actor, EntityIdentity identity)
    {
        switch (_types[identity.Type].Supply?.Role)
        {
            case SupplyRole.Mine:
                _supplyMines.Remove(identity.Id.Value);
                _containerSources.Remove(identity.Id.Value);
                break;
            case SupplyRole.Depot:
                _supplyDepots.Remove(identity.Id.Value);
                if (actor.Has<LaneState>()) _laneDepots.Remove(identity.Id.Value);
                break;
        }
    }

    private bool ApplyHarvest(int index, WorldCommand command)
    {
        var actor = _entityHandles[index];
        ref var truck = ref actor.Get<TruckState>();
        if (command.Kind == CommandKind.SetAutoCast)
        {
            truck.Automatic = command.Enabled;
            if (!truck.Automatic && !actor.Get<OrderState>().HasOrder) Halt(index);
        }
        else
        {
            if (!TryGetEntity(command.TargetEntity, out var station)) return false;
            uint owner = actor.Get<OwnershipState>().Owner;
            uint stationOwner = station.Get<OwnershipState>().Owner;
            switch (TypeOf(station).Supply?.Role)
            {
                case SupplyRole.Mine when (stationOwner == 0 || stationOwner == owner) && station.Get<MineState>().Remaining > 0
                    && MineEnabled(station) && CanCarryContainer(actor, station):
                    truck.Mine = command.TargetEntity;
                    break;
                case SupplyRole.Depot when stationOwner == owner && TypeOf(actor).DroneEscort?.Role != DroneEscortRole.Supply:
                    truck.Depot = command.TargetEntity;
                    break;
                default:
                    return false;
            }
            _orders.ReplaceWithAutomaticWork(index);
            truck.Automatic = true;
        }
        truck.Station = default;
        truck.Arrival = 0;
        return true;
    }

    private bool CanCarryContainer(Entity actor, Entity source) =>
        !source.Has<ContainerState>() || Math.Min(source.Get<MineState>().Remaining, TypeOf(source).Supply!.Container!.Size)
            <= TypeOf(actor).Supply!.Capacity;

    private bool MineEnabled(Entity station) =>
        _mechanics.Orbits?.Surface is not { } surface || TypeOf(station).Id != surface.Unit ||
        HasEquipment(station, surface.MineEquipment);

    private bool TrySupplyStation(EntityId id, uint owner, bool returning, out Entity station, EntityId mobileDepot = default)
    {
        if (!TryGetEntity(id, out station) || IsConstructing(station)) return false;
        uint stationOwner = station.Get<OwnershipState>().Owner;
        if (returning)
            return stationOwner == owner &&
                (mobileDepot == default ? TypeOf(station).Supply?.Role == SupplyRole.Depot : id == mobileDepot && IsOnMap(station));
        return station.Has<MineState>() && (stationOwner == 0 || stationOwner == owner) &&
            station.Get<MineState>().Remaining > 0 && MineEnabled(station) &&
            (!IsUpgrading(station) || _mechanics.Orbits?.Surface?.Unit == TypeOf(station).Id);
    }

    private EntityId NearestSupplyStation(Entity actor, uint owner, bool returning, long maxDistance = long.MaxValue)
    {
        var best = default(EntityId);
        long distance = long.MaxValue;
        var identity = actor.Get<EntityIdentity>();
        var position = actor.Get<SpatialState>().Position;
        foreach (uint value in returning ? _supplyDepots : _supplyMines)
        {
            var id = new EntityId(value);
            if (!TrySupplyStation(id, owner, returning, out var station)) continue;
            if (!returning && (!CanCarryContainer(actor, station) ||
                station.Has<ContainerState>() && station.Get<ContainerState>().Expires != 0 && !IsVisible(owner, id))) continue;
            long candidate = ActorDistanceSquared(actor, station);
            if (candidate > maxDistance || candidate >= distance) continue;
            if (returning && station.Has<LaneState>() && !IsAircraft(actor))
            {
                if (!LaneReachable(actor, station)) continue;
            }
            else if (TypeOf(actor).Flight is null && (candidate > (long)DockRange * DockRange || !StopAllowed(identity.Type, position)))
            {
                bool reachable = false;
                foreach (var point in SupplyExits(actor, station))
                    if (CanApproachSupply(identity.Type, position, point)) { reachable = true; break; }
                if (!reachable) continue;
            }
            distance = candidate;
            best = id;
        }
        return best;
    }

    private long ActorDistanceSquared(Entity actor, Entity station)
    {
        long planar = ObjectGeometry.DistanceSquared(TypeOf(actor), actor.Get<SpatialState>().Position,
            TypeOf(station), station.Get<SpatialState>().Position, out var from, out var to);
        long dz = _mechanics.SpatialMovement ? (long)from.Elevation - to.Elevation : 0;
        return planar + dz * dz;
    }

    private IEnumerable<WorldPosition> SupplyExits(Entity actor, Entity station)
    {
        var type = TypeOf(station);
        var site = station.Get<SpatialState>().Position;
        var exits = ConstructionGeometry.Exits(type.Footprint?.HalfWidth ?? type.Body.HalfWidth,
            type.Footprint?.HalfHeight ?? type.Body.HalfHeight, site,
            actor.Get<SpatialState>().Position, TypeOf(actor).Body, Width, Depth);
        return _mechanics.SpatialMovement ? exits.Select(point => point with { Elevation = site.Elevation }) : exits;
    }

    private bool DepletedSupply(EntityId id) => id != default &&
        (!TryGetEntity(id, out var source) || source.Has<MineState>() && source.Get<MineState>().Remaining == 0);

    private bool CanApproachSupply(int type, WorldPosition from, WorldPosition point) =>
        StopAllowed(type, point) && (_navigation is null || CanReach(type, from, point, StepCancellation));

    private void ApproachFootprint(int index, Entity station)
    {
        var actor = _entityHandles[index];
        if (actor.Get<MotionState>().Moving) return;
        var identity = actor.Get<EntityIdentity>();
        if ((Tick + identity.Id.Value) % 4 != 0) return;
        var position = actor.Get<SpatialState>().Position;
        _dockPoints.Clear();
        _dockPoints.AddRange(SupplyExits(actor, station));
        _dockPoints.Sort((a, b) =>
        {
            int order = ObjectGeometry.Squared(position, a).CompareTo(ObjectGeometry.Squared(position, b));
            if (order != 0) return order;
            order = a.X.CompareTo(b.X);
            return order != 0 ? order : a.Y.CompareTo(b.Y);
        });
        foreach (var point in _dockPoints)
            if (CanApproachSupply(identity.Type, position, point) && SetTarget(index, point) && actor.Get<MotionState>().Moving)
                return;
    }

    private void BeginSupplyOrders() => _supplyDocks.Clear();

    private void UpdateSupplyOrder(int index, EntityId assignedMine = default, EntityId mobileDepot = default)
    {
        var actor = _entityHandles[index];
        ref var truck = ref actor.Get<TruckState>();
        ref var orders = ref actor.Get<OrderState>();
        uint owner = actor.Get<OwnershipState>().Owner;
        if (!truck.Automatic || owner == 0 || orders.HasOrder)
        {
            truck.Station = default;
            truck.Arrival = 0;
            return;
        }

        if (mobileDepot != default)
        {
            truck.Mine = assignedMine;
            if (assignedMine == default && truck.Cargo > 0) truck.Returning = true;
            var destination = truck.Returning ? mobileDepot : assignedMine;
            if (truck.Station != destination)
            {
                truck.Station = destination;
                truck.Arrival = 0;
            }
        }
        // An empty truck remains committed to the exit after its handoff.
        if (mobileDepot == default && !truck.Returning && truck.Station != default &&
            TryGetEntity(truck.Station, out var leaving) && leaving.Has<LaneState>() &&
            leaving.Get<OwnershipState>().Owner == owner && ContinueLaneExit(index, leaving))
        {
            orders.OrderPhase = OrderPhase.Approaching;
            return;
        }
        if (!TrySupplyStation(truck.Station, owner, truck.Returning, out var station, mobileDepot))
        {
            Halt(index);
            truck.Arrival = 0;
            if (mobileDepot != default)
            {
                if (truck.Cargo > 0 && !truck.Returning)
                {
                    truck.Returning = true;
                    truck.Station = mobileDepot;
                }
                orders.OrderPhase = OrderPhase.Waiting;
                return;
            }
            var next = default(EntityId);
            if (!truck.Returning && truck.Station != default && truck.Cargo > 0)
            {
                if (DepletedSupply(truck.Station))
                    next = NearestSupplyStation(actor, owner, false, (long)NearbySupplyRange * NearbySupplyRange);
                truck.Returning = next == default;
            }
            if (DepletedSupply(truck.Mine)) truck.Mine = default;
            var pin = truck.Returning ? truck.Depot : truck.Mine;
            // An explicitly assigned station survives ownership changes and temporary outages.
            if (pin != default && !TryGetEntity(pin, out _))
            {
                if (truck.Returning) truck.Depot = default;
                else truck.Mine = default;
                pin = default;
            }
            truck.Station = next != default ? next : pin != default ? pin : NearestSupplyStation(actor, owner, truck.Returning);
            if (!TrySupplyStation(truck.Station, owner, truck.Returning, out station))
            {
                orders.OrderPhase = OrderPhase.Waiting;
                return;
            }
        }
        if (truck.Returning && mobileDepot == default && station.Has<LaneState>() && !IsAircraft(actor))
        {
            DriveThrough(index, station);
            return;
        }
        bool orbitalDrone = mobileDepot != default && _mechanics.Orbits != null;
        if ((!orbitalDrone && !PrepareAirWork(actor, station.Get<SpatialState>().Position)) ||
            ActorDistanceSquared(actor, station) > (long)DockRange * DockRange ||
            !StopAllowed(actor.Get<EntityIdentity>().Type, actor.Get<SpatialState>().Position))
        {
            truck.Arrival = 0;
            if (!IsAircraft(actor)) ApproachFootprint(index, station);
            orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
            return;
        }

        Halt(index);
        if (truck.Arrival == 0) truck.Arrival = Tick;
        orders.OrderPhase = OrderPhase.Waiting;
        if (!_supplyDocks.TryGetValue(truck.Station.Value, out var dock) || truck.Arrival < dock.Arrival)
            _supplyDocks[truck.Station.Value] = (actor.Get<EntityIdentity>().Id, truck.Arrival);
    }

    // A package remains part of the mine stock until the handoff. No second
    // package can be started or reserved while the output slot is occupied.
    private void AdvanceContainers()
    {
        _expiredCargo.Clear();
        foreach (uint value in _containerSources)
        {
            var id = new EntityId(value);
            var station = _entityHandles[_indices[id]];
            ref var box = ref station.Get<ContainerState>();
            if (box.Expires != 0 && Tick >= box.Expires)
            {
                _expiredCargo.Add(id);
                continue;
            }
            bool active = station.Get<MineState>().Remaining > 0 && !IsConstructing(station) && !IsUpgrading(station);
            if (active && box.Production < TypeOf(station).Supply!.Container!.ProductionTicks) box.Production++;
            if (box.Loader == default) continue;
            if (active && _supplyDocks.TryGetValue(value, out var dock) && dock.Truck == box.Loader &&
                TryGetEntity(dock.Truck, out var loader) && IsOnMap(loader) &&
                TrySupplyStation(id, loader.Get<OwnershipState>().Owner, false, out _)) continue;
            box.Loader = default;
            box.Loading = 0;
        }
        foreach (var id in _expiredCargo) DestroyIndex(_indices[id], wreck: false);
    }

    private void AdvanceSupply()
    {
        AdvanceLanes();
        if (_containerSources.Count == 0 && _supplyDocks.Count == 0) return;
        AdvanceContainers();
        bool removedSource = _expiredCargo.Count != 0;
        foreach (var (id, dock) in _supplyDocks)
        {
            if (!TryGetEntity(dock.Truck, out var actor) || !IsOnMap(actor) || IsConstructing(actor)) continue;
            ref var truck = ref actor.Get<TruckState>();
            uint owner = actor.Get<OwnershipState>().Owner;
            var host = UtilityDroneController(dock.Truck);
            var mobileDepot = host == default ? default : host.Get<EntityIdentity>().Id;
            if (mobileDepot != default && Offline(mobileDepot)) continue;
            if (owner == 0 || !TrySupplyStation(new(id), owner, truck.Returning, out var station, mobileDepot)) continue;
            actor.Get<OrderState>().OrderPhase = OrderPhase.Engaging;
            if (truck.Returning)
            {
                int transfer = TypeOf(actor).Supply!.DropUnit != null ? truck.Cargo : Math.Min(4, truck.Cargo);
                _economy.Credit(owner, transfer);
                truck.Cargo -= transfer;
                if (truck.Cargo > 0) continue;
                if (transfer > 0) ExperienceState.CompleteWork(actor, AbilityKind.Harvest);
                SwitchSupplyLeg(ref truck);
            }
            else
            {
                ref var mine = ref station.Get<MineState>();
                int capacity = TypeOf(actor).Supply!.Capacity;
                if (TypeOf(station).Supply!.Container is { } spec)
                {
                    ref var box = ref station.Get<ContainerState>();
                    if (box.Production < spec.ProductionTicks)
                    {
                        actor.Get<OrderState>().OrderPhase = OrderPhase.Waiting;
                        continue;
                    }
                    int amount = Math.Min(spec.Size, mine.Remaining);
                    if (capacity - truck.Cargo < amount)
                    {
                        if (truck.Cargo > 0) SwitchSupplyLeg(ref truck);
                        continue;
                    }
                    box.Loader = dock.Truck;
                    if (++box.Loading < spec.LoadTicks) continue;
                    mine.Remaining -= amount;
                    truck.Cargo += amount;
                    box = default;
                    SwitchSupplyLeg(ref truck);
                }
                else
                {
                    int rate = station.Get<OwnershipState>().Owner == 0 ? 1 : 2;
                    int transfer = Math.Min(rate, Math.Min(mine.Remaining, capacity - truck.Cargo));
                    mine.Remaining -= transfer;
                    truck.Cargo += transfer;
                    if (truck.Cargo == capacity) SwitchSupplyLeg(ref truck);
                }
                if (mine.Remaining == 0 && TypeOf(station).Supply!.RemoveWhenEmpty)
                {
                    DestroyIndex(_indices[new(id)], wreck: false);
                    removedSource = true;
                }
            }
        }
        if (removedSource) RebuildMotionIndex();
    }

    private static void SwitchSupplyLeg(ref TruckState truck)
    {
        truck.Returning = !truck.Returning;
        truck.Station = default;
        truck.Arrival = 0;
    }

    internal bool TryGetSupplySource(EntityId id, out SupplySourcePose pose)
    {
        if (!TryGetEntity(id, out var source) || !source.Has<MineState>())
        {
            pose = default;
            return false;
        }
        pose = new(id, source.Get<EntityIdentity>().Type, source.Get<SpatialState>().Position,
            source.Get<MineState>().Remaining, TypeOf(source).Supply!.Capacity);
        return true;
    }

    internal void CopySupplySources(List<SupplySourcePose> destination)
    {
        destination.Clear();
        foreach (uint value in _supplyMines)
        {
            var id = new EntityId(value);
            var source = _entityHandles[_indices[id]];
            destination.Add(new(id, source.Get<EntityIdentity>().Type, source.Get<SpatialState>().Position,
                source.Get<MineState>().Remaining, TypeOf(source).Supply!.Capacity));
        }
    }

    internal int ReplenishSupply(EntityId id, int amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (!TryGetEntity(id, out var source) || !source.Has<MineState>()) return 0;
        ref int stock = ref source.Get<MineState>().Remaining;
        int added = Math.Min(amount, TypeOf(source).Supply!.Capacity - stock);
        stock += added;
        return added;
    }

    internal bool TrySpawnSupplySource(int unitType, WorldPosition position, out EntityId created)
    {
        ValidateType(unitType);
        var type = _types[unitType];
        if (type.Supply?.Role != SupplyRole.Mine || type.Footprint is not null)
            throw new ArgumentException("A spawned supply source must be a mine without a footprint.", nameof(unitType));
        created = default;
        var probe = type.Body.Kind == BodyKind.None ? BodyShape.Circle(16) : type.Body;
        if (position.X < probe.HalfWidth || position.X > Width - probe.HalfWidth ||
            position.Y < probe.HalfHeight || position.Y > Depth - probe.HalfHeight || !StopAllowed(unitType, position) ||
            (_motion ?? _combatIndex) is { } index && !index.ClearPlacement(position, out _, probe)) return false;
        created = SpawnFromRule(unitType, GroundPosition(position, position.Elevation), 0);
        return true;
    }

    private SupplyPose ReadSupply(Entity actor, UnitDefinition type, ref uint states)
    {
        if (actor.Has<TruckState>())
        {
            var truck = actor.Get<TruckState>();
            if (truck.Cargo > 0 && type.States.Contains("loaded")) states |= type.StateMask("loaded");
            int capacity = type.DroneEscort?.Role == DroneEscortRole.Supply ? 0 : type.Supply!.Capacity;
            return new(truck.Cargo, capacity, truck.Automatic, truck.Mine, truck.Depot, truck.Station);
        }
        if (actor.Has<LaneState>())
        {
            var lane = actor.Get<LaneState>();
            if (lane.LastTruck == default || Tick - lane.Started >= type.Supply!.Lane!.CycleTicks) return default;
            return new SupplyPose { Delivery = new(lane.LastTruck, lane.Started, lane.LastDirection) };
        }
        if (!actor.Has<MineState>()) return default;
        var box = actor.Has<ContainerState>() ? actor.Get<ContainerState>() : default;
        return new(actor.Get<MineState>().Remaining, type.Supply!.Capacity, false, default, default, default)
            { Container = new(box.Production, box.Loader, box.Loading) };
    }

    private static void WriteSupply(BinaryWriter writer, Entity actor)
    {
        if (actor.Has<TruckState>())
        {
            var truck = actor.Get<TruckState>();
            writer.Write(truck.Automatic); writer.Write(truck.Returning); writer.Write(truck.Cargo);
            writer.Write(truck.Mine.Value); writer.Write(truck.Depot.Value); writer.Write(truck.Station.Value); writer.Write(truck.Arrival);
        }
        else if (actor.Has<LaneState>())
        {
            var lane = actor.Get<LaneState>();
            writer.Write(lane.Active.Value); writer.Write(lane.Direction); writer.Write(lane.Admitted);
            writer.Write(lane.LastTruck.Value); writer.Write(lane.Started); writer.Write(lane.LastDirection);
        }
        else if (actor.Has<MineState>())
        {
            writer.Write(actor.Get<MineState>().Remaining);
            if (actor.Has<ContainerState>())
            {
                var box = actor.Get<ContainerState>();
                writer.Write(box.Production); writer.Write(box.Loader.Value); writer.Write(box.Loading); writer.Write(box.Expires);
            }
        }
    }
}
