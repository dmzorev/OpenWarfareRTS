using Frent;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Core;

public readonly record struct TransitLink(EntityId Endpoint, WorldPosition From, WorldPosition To);
public readonly record struct TransitEndpointPose(string? Network, TransitKind Kind, bool Open);
public readonly record struct TransitPose(EntityId Exit, long ArrivalTick)
{
    public bool Active => ArrivalTick != 0;
}

public sealed partial class SimulationWorld
{
    private readonly record struct TransitEndpoint(EntityId Id, string Network, TransitDefinition Rules, uint Owner, WorldPosition Center, WorldPosition Approach);
    private readonly record struct Journey(EntityId Entry, EntityId Exit, WorldPosition Approach, long Arrival, long Duration,
        int Topology, int Terrain, bool StopAfter = false);
    private readonly SortedSet<uint> _transitEndpoints = [];
    private readonly Dictionary<EntityId, string> _transitOverrides = [];
    private readonly Dictionary<EntityId, long> _closedTransit = [];
    private readonly SortedDictionary<uint, Journey> _journeys = [];
    private readonly List<uint> _transitWork = [];
    private int _transitTopology;

    /// <summary>Overrides the definition's network for one authored endpoint before the first tick.</summary>
    public void SetInitialTransitNetwork(EntityId endpoint, string network)
    {
        ThrowIfDisposed();
        if (Tick != 0 || !IsTransitEndpoint(endpoint) || !TransitDefinition.ValidNetwork(network))
            throw new ArgumentException("A transit override requires an initial endpoint and a valid network.");
        _transitOverrides[endpoint] = network;
        _transitTopology++;
    }

    /// <summary>Global route links derived from the live transit endpoints, not zone gates.</summary>
    public TransitPortalLink[] GlobalTransitLinks(uint viewer = 0, int unitType = -1)
    {
        ThrowIfDisposed();
        if (_navigation is null) return [];
        var result = new List<TransitPortalLink>();
        var endpoints = new List<TransitEndpoint>();
        foreach (uint value in _transitEndpoints)
        {
            var id = new EntityId(value);
            if (!TransitEndpointOpen(id)) continue;
            var endpoint = ReadTransitEndpoint(id);
            if (viewer != 0 && !TransitAccess(endpoint, viewer)) continue;
            if (unitType >= 0 && TryTransitApproach(unitType, endpoint, out var approach)) endpoint = endpoint with { Approach = approach };
            endpoints.Add(endpoint);
        }
        for (int a = 0; a < endpoints.Count; a++)
            for (int b = 0; b < endpoints.Count; b++)
            {
                if (a == b || !SameTransitNetwork(endpoints[a], endpoints[b])) continue;
                var from = endpoints[a]; var to = endpoints[b];
                int entry = _navigation.Grid.CellAt(from.Approach == default ? from.Center : from.Approach);
                int exit = _navigation.Grid.CellAt(to.Approach == default ? to.Center : to.Approach);
                int type = _entityHandles[_indices[from.Id]].Get<EntityIdentity>().Type;
                long duration = TravelTicks(from, to, TransitUnitSpeed(type));
                result.Add(new(from.Owner, from.Network, entry, exit, Math.Max(1, duration) * TransitRouting.TransitTimeScale));
            }
        return result.ToArray();
    }

    /// <summary>Visible active connections of an endpoint. Viewer zero gives the full diagnostic view.</summary>
    public TransitLink[] TransitLinks(EntityId endpoint, uint viewer = 0)
    {
        ThrowIfDisposed();
        if (!TransitEndpointOpen(endpoint) || viewer != 0 && !IsVisible(viewer, endpoint)) return [];
        var from = ReadTransitEndpoint(endpoint);
        if (viewer != 0 && from.Rules.Kind == TransitKind.Portal && from.Owner != viewer) return [];
        var links = new List<TransitLink>();
        foreach (uint other in _transitEndpoints)
        {
            EntityId id = new(other);
            if (id == endpoint || !TransitEndpointOpen(id) || viewer != 0 && !IsVisible(viewer, id)) continue;
            var to = ReadTransitEndpoint(id);
            if (SameTransitNetwork(from, to)) links.Add(new(id, from.Center, to.Center));
        }
        return links.ToArray();
    }

    private bool IsTransitEndpoint(EntityId id) => _transitEndpoints.Contains(id.Value);
    private bool IsClosedCrossing(EntityId id) => _closedBridges.ContainsKey(id) || _closedTransit.ContainsKey(id);
    private bool IsRepairableCrossing(EntityId id) => IsBridge(id) || IsTransitEndpoint(id);
    private bool InTransit(EntityId id) => ReadTransitPose(id).Active;

    private TransitPose ReadTransitPose(EntityId id)
    {
        if (_journeys.Count == 0) return default;
        if (_droneControllers.TryGetValue(id, out var escort)) id = escort.Controller;
        if (_transport is { HasStoredActors: true } transport && TryGetEntity(id, out var actor) &&
            transport.CarrierOf(actor) is { Value: > 0 } carrier) id = carrier;
        return _journeys.TryGetValue(id.Value, out var trip) && trip.Arrival != 0
            ? new(trip.Exit, trip.Arrival) : default;
    }

    private TransitEndpointPose ReadTransitEndpointPose(EntityId id, UnitDefinition type)
    {
        if (type.Transit is not { } rules) return default;
        return new(_transitOverrides.GetValueOrDefault(id) ?? rules.Network, rules.Kind, TransitEndpointOpen(id));
    }

    private TransitEndpoint ReadTransitEndpoint(EntityId id)
    {
        var actor = _entityHandles[_indices[id]];
        var rules = TypeOf(actor).Transit!;
        return new(id, _transitOverrides.GetValueOrDefault(id) ?? rules.Network, rules,
            actor.Get<OwnershipState>().Owner, actor.Get<SpatialState>().Position, default);
    }

    private bool TransitEndpointOpen(EntityId id) => IsTransitEndpoint(id) && !_closedTransit.ContainsKey(id) &&
        TryGetEntity(id, out var entity) && !IsConstructing(entity) && entity.Get<HealthState>().Current > 0;
    private static bool SameTransitNetwork(TransitEndpoint a, TransitEndpoint b) =>
        a.Rules.Kind == b.Rules.Kind && a.Network == b.Network && a.Owner == b.Owner &&
        a.Rules.SpeedMode == b.Rules.SpeedMode && a.Rules.Speed == b.Rules.Speed;
    private static bool TransitAccess(TransitEndpoint endpoint, uint owner) => endpoint.Rules.Kind == TransitKind.Tunnel
        ? endpoint.Owner == 0 : owner != 0 && endpoint.Owner == owner;

    private void CollapseTransit(EntityId id, Entity actor)
    {
        actor.Get<HealthState>().Current = 0;
        if (_closedTransit.TryAdd(id, Tick))
        {
            _transitTopology++;
            EmitEvent(new(Tick, WorldEventKind.TransitClosed, id, actor.Get<SpatialState>().Position, actor.Get<EntityIdentity>().Type));
        }
        else _closedTransit[id] = Tick;
    }

    private void ReopenTransit(EntityId id, Entity actor)
    {
        if (!_closedTransit.Remove(id)) return;
        _transitTopology++;
        EmitEvent(new(Tick, WorldEventKind.TransitRestored, id, actor.Get<SpatialState>().Position, actor.Get<EntityIdentity>().Type));
    }

    private bool TryTransitApproach(int unitType, TransitEndpoint endpoint, out WorldPosition approach)
    {
        var building = _entityHandles[_indices[endpoint.Id]];
        var type = TypeOf(building);
        var body = _types[unitType].Body;
        int width = type.Footprint?.HalfWidth ?? type.Body.HalfWidth;
        int depth = type.Footprint?.HalfHeight ?? type.Body.HalfHeight;
        for (int side = 0; side < 4; side++)
        {
            var facing = FacingDirection.FromQuarterTurns((RotationOf(building) + side + 2) % 4);
            var p = endpoint.Center with { X = endpoint.Center.X + facing.X * (width + body.HalfWidth + 32),
                Y = endpoint.Center.Y + facing.Y * (depth + body.HalfHeight + 32) };
            if (p.X < body.HalfWidth || p.X > Width - body.HalfWidth || p.Y < body.HalfHeight || p.Y > Depth - body.HalfHeight) continue;
            p = GroundPosition(p, endpoint.Center.Elevation);
            if (StopAllowed(unitType, p)) { approach = p; return true; }
        }
        approach = default;
        return false;
    }

    private long TravelTicks(TransitEndpoint a, TransitEndpoint b, int normalSpeed)
    {
        // FixedTicks is a distance-independent passage: the same number of ticks for every pair in the network.
        if (a.Rules.SpeedMode == TransitSpeedMode.FixedTicks) return a.Rules.Speed;
        long distance = TransitDistance(a.Center, b.Center);
        long speed = a.Rules.SpeedMode switch
        {
            TransitSpeedMode.Fixed => a.Rules.Speed,
            TransitSpeedMode.Multiplier => Math.Max(1, (long)normalSpeed * a.Rules.Speed / 100),
            _ => normalSpeed
        };
        return Math.Max(1, (distance + speed - 1) / speed);
    }

    private int TransitUnitSpeed(int type) => Math.Max(1, SpeedPerTick * _types[type].Locomotor.Rules[0].Speed / 1024);

    private static long TransitDistance(WorldPosition a, WorldPosition b)
    {
        long square = DistanceSquared(a, b) + ((long)a.Elevation - b.Elevation) * ((long)a.Elevation - b.Elevation);
        long distance = (long)SquareRoot((ulong)square);
        return distance * distance == square ? distance : distance + 1;
    }

    private bool TransitMove(int index, WorldPosition goal, out bool waiting)
    {
        waiting = false;
        var actor = _entityHandles[index];
        var identity = actor.Get<EntityIdentity>();
        if (_navigation is null || _transitEndpoints.Count < 2 || IsAircraft(actor)) return false;
        var from = actor.Get<SpatialState>().Position;
        if (!StopAllowed(identity.Type, goal)) return false;
        uint owner = actor.Get<OwnershipState>().Owner;
        var route = FindTransitRoute(identity.Type, owner, from, goal, includeClosed: false, out bool groundReachable);
        if (route.Entry != default && SetTarget(index, route.Approach))
        {
            _journeys[identity.Id.Value] = route;
            return true;
        }
        if (!groundReachable && _closedTransit.Count > 0 &&
            FindTransitRoute(identity.Type, owner, from, goal, includeClosed: true, out _).Entry != default)
        {
            Halt(index);
            _journeys[identity.Id.Value] = new(default, default, default, 0, 0, _transitTopology, _navigation.Grid.Revision);
            waiting = true;
            return true;
        }
        return false;
    }

    private void RefreshTransitPlans()
    {
        if (_journeys.Count == 0) return;
        TransitWork();
        foreach (uint id in _transitWork)
        {
            var trip = _journeys[id];
            if (trip.Arrival != 0) continue;
            int index = _indices[new(id)];
            var actor = _entityHandles[index];
            ref var orders = ref actor.Get<OrderState>();
            if (!orders.HasOrder || orders.ActiveOrder.Kind is not (UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol))
            { _journeys.Remove(id); continue; }
            if (!orders.ActiveOrder.GlobalRoute && orders.CombatTarget == default &&
                (trip.Topology != _transitTopology || trip.Terrain != _navigation!.Grid.Revision))
                ResumeTransitMove(index);
        }
    }

    private void ResumeTransitMove(int index)
    {
        var actor = _entityHandles[index];
        _journeys.Remove(actor.Get<EntityIdentity>().Id.Value);
        ref var orders = ref actor.Get<OrderState>();
        if (orders.ActiveOrder.Kind == UnitActionKind.Patrol)
        {
            _orders.Patrol.AdvancePatrol(index, orders.ActiveOrder.PatrolPoint, arrived: false);
            return;
        }
        if (orders.HasOrder && orders.ActiveOrder.GlobalRoute)
        {
            orders.OrderPhase = WaitForGlobalRoute(actor, orders.ActiveOrder.Position) ? OrderPhase.Waiting : OrderPhase.Idle;
            return;
        }
        if (TransitMove(index, orders.ActiveOrder.Position, out bool waiting))
        {
            orders.OrderPhase = waiting ? OrderPhase.Waiting : OrderPhase.Moving;
            return;
        }
        if (ShouldWaitForBridgeMove(index, orders.ActiveOrder.Position))
        {
            WaitForBridgeMove(index, orders.ActiveOrder.Position);
            orders.OrderPhase = OrderPhase.Waiting;
            return;
        }
        if (!SetTarget(index, orders.ActiveOrder.Position)) Halt(index);
        orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Moving : OrderPhase.Idle;
    }

    private void TransitWork()
    {
        _transitWork.Clear();
        _transitWork.AddRange(_journeys.Keys);
    }

    private void AdvanceTransit()
    {
        if (_journeys.Count == 0) return;
        TransitWork();
        foreach (uint id in _transitWork)
        {
            var trip = _journeys[id];
            if (trip.Arrival == 0 || Tick < trip.Arrival) continue;
            var identity = new EntityId(id);
            var actor = _entityHandles[_indices[identity]];
            uint owner = actor.Get<OwnershipState>().Owner;
            bool exitOpen = TransitEndpointOpen(trip.Exit) && TransitAccess(ReadTransitEndpoint(trip.Exit), owner);
            if (!exitOpen)
            {
                if (TransitEndpointOpen(trip.Entry) && TransitAccess(ReadTransitEndpoint(trip.Entry), owner))
                    _journeys[id] = trip with { Entry = trip.Exit, Exit = trip.Entry, Arrival = Tick + trip.Duration };
                continue;
            }
            var endpoint = ReadTransitEndpoint(trip.Exit);
            int type = actor.Get<EntityIdentity>().Type;
            if (!TryTransitApproach(type, endpoint, out var approach)) continue;
            EnsureMotionIndex();
            if (!TryFindExitPlacement(type, approach, 768, out var point, clearPath: true)) continue;
            _journeys.Remove(id);
            actor.Get<SpatialState>() = new(point);
            if (_types[type].Locomotor.Drive.HasValue) FaceDriveExit(actor, endpoint.Center, point);
            GroundMovement.SetStranded(actor, false);
            Halt(_indices[identity]);
            _motion!.Add(identity, point, _types[type].Body);
            _combatIndex?.Add(identity, point, _types[type].Body);
            UpdateTransitEscorts(actor, arrived: true);
            EmitEvent(new(Tick, WorldEventKind.TransitExited, identity, point, type, TargetEntity: trip.Exit, Owner: owner));
            if (trip.StopAfter)
            {
                ref var orders = ref actor.Get<OrderState>();
                orders.HasOrder = false;
                orders.OrderPhase = OrderPhase.Idle;
            }
            else ResumeTransitMove(_indices[identity]);
        }

        foreach (uint id in _transitWork)
        {
            if (!_journeys.TryGetValue(id, out var trip) || trip.Arrival != 0 || trip.Entry == default ||
                !TransitEndpointOpen(trip.Entry) || !TransitEndpointOpen(trip.Exit)) continue;
            var entity = new EntityId(id);
            int index = _indices[entity];
            var actor = _entityHandles[index];
            if (actor.Get<SpatialState>().Position != trip.Approach || actor.Get<OrderState>().CombatTarget != default ||
                ReadTransformation(entity).Phase != TransformationPhase.None) continue;
            uint owner = actor.Get<OwnershipState>().Owner;
            var entry = ReadTransitEndpoint(trip.Entry);
            if (!TransitAccess(entry, owner) || !SameTransitNetwork(entry, ReadTransitEndpoint(trip.Exit))) continue;
            _journeys[id] = trip with { Arrival = Tick + trip.Duration };
            Halt(index);
            actor.Get<OrderState>().OrderPhase = OrderPhase.Waiting;
            ((Transport.ITransportWorld)this).PassengerBoarded(entity);
            UpdateTransitEscorts(actor, arrived: false);
            EmitEvent(new(Tick, WorldEventKind.TransitEntered, entity, trip.Approach, actor.Get<EntityIdentity>().Type, TargetEntity: trip.Entry, Owner: owner));
        }
        EnsureMotionIndex();
    }

    private void StopTransit(WorldCommand command)
    {
        if (_journeys.Count == 0) return;
        if (command.Recipients is { } selected)
            foreach (var id in selected.Ids) Stop(id);
        else Stop(command.Entity);

        void Stop(EntityId id)
        {
            if (!_journeys.TryGetValue(id.Value, out var trip) || trip.Arrival == 0) return;
            _journeys[id.Value] = trip with { StopAfter = true };
            _entityHandles[_indices[id]].Get<OrderState>().PendingOrders?.Clear();
        }
    }

    private void WriteTransit(BinaryWriter writer)
    {
        if (_transitTopology == 0) return;
        writer.Write(-40);
        writer.Write(_transitTopology); writer.Write(_transitEndpoints.Count);
        foreach (uint id in _transitEndpoints)
        {
            writer.Write(id);
            writer.Write(_transitOverrides.GetValueOrDefault(new(id)) ?? "");
            writer.Write(_closedTransit.GetValueOrDefault(new(id)));
        }
        writer.Write(_journeys.Count);
        foreach (var (id, trip) in _journeys)
        {
            writer.Write(id); writer.Write(trip.Entry.Value); writer.Write(trip.Exit.Value);
            writer.Write(trip.Approach.X); writer.Write(trip.Approach.Y); writer.Write(trip.Approach.Elevation);
            writer.Write(trip.Arrival); writer.Write(trip.Duration); writer.Write(trip.Topology); writer.Write(trip.Terrain);
            writer.Write(trip.StopAfter);
        }
    }

    private void SnapshotTransit(RuntimeArchive archive)
    {
        archive.Layout<Journey>(nameof(Journey.Entry), nameof(Journey.Exit), nameof(Journey.Approach),
            nameof(Journey.Arrival), nameof(Journey.Duration), nameof(Journey.Topology), nameof(Journey.Terrain), nameof(Journey.StopAfter));
        archive.Fields(this, nameof(_transitTopology));
        int endpoints = archive.Count(_transitEndpoints.Count);
        if (_transitEndpoints.Count != endpoints) throw new InvalidDataException("Transit endpoint count mismatch.");
        if (archive.Reading) { _transitOverrides.Clear(); _closedTransit.Clear(); _journeys.Clear(); }
        foreach (uint value in _transitEndpoints)
        {
            EntityId id = new(value);
            if (archive.Value(id) != id) throw new InvalidDataException("Transit endpoint ID mismatch.");
            string network = archive.Value(_transitOverrides.GetValueOrDefault(id) ?? "");
            long closed = archive.Value(_closedTransit.GetValueOrDefault(id));
            if (!archive.Reading) continue;
            if (!string.IsNullOrEmpty(network))
            {
                if (!TransitDefinition.ValidNetwork(network)) throw new InvalidDataException("Invalid transit network.");
                _transitOverrides.Add(id, network);
            }
            if (closed is < 0 || closed > Tick) throw new InvalidDataException("Invalid transit closure tick.");
            if (closed != 0) _closedTransit.Add(id, closed);
        }
        int journeys = archive.Count(_journeys.Count);
        if (archive.Reading)
        {
            for (int i = 0; i < journeys; i++)
            {
                uint id = archive.Value<uint>();
                var trip = archive.Value<Journey>();
                if (!_indices.ContainsKey(new(id)) || trip.Arrival < 0 || trip.Duration < 0 ||
                    (trip.Arrival != 0 && (trip.Entry == default || trip.Exit == default || trip.Duration == 0)) ||
                    !_journeys.TryAdd(id, trip)) throw new InvalidDataException("Invalid transit journey.");
            }
        }
        else foreach (var (id, trip) in _journeys) { archive.Value(id); archive.Value(trip); }
    }
}
