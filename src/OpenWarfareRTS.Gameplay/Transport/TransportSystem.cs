using Frent;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Core.Transport;

internal sealed partial class TransportSystem(ITransportWorld world, ITransportMechanic mechanic, IEnumerable<UnitDefinition> types,
    IReadOnlyList<GameplayRegistration<ICargoTransferMode>> registrations)
{
    private readonly ITransportWorld _world = world;
    private readonly ITransportMechanic _mechanic = mechanic;
    private readonly Dictionary<string, (CargoTransferPlan? Loading, CargoTransferPlan? Unloading)> _transfers = CompileTransfers(types, registrations);
    private int _storedCount;
    internal bool HasStoredActors => _storedCount != 0;
    internal EntityId CarrierOf(Entity actor) => HasStoredActors ? _mechanic.CarrierOf(actor) : default;
    internal bool IsStored(Entity actor) => CarrierOf(actor).Value != 0;
    internal bool HasPassengers(Entity actor) => !Passengers(actor).IsEmpty;
    internal ReadOnlySpan<EntityId> Passengers(Entity actor) => HasStoredActors ? _mechanic.Passengers(actor) : [];
    internal bool AllowsPassengerFire(Entity carrier) => _world.TransportOf(carrier) is { FireFromInside: true };
    internal ReadOnlySpan<EntityId> FiringPassengers(Entity carrier) => HasStoredActors && AllowsPassengerFire(carrier) ? Passengers(carrier) : [];

    private TransportParticipant ParticipantOf(Entity entity)
        => new(entity, entity.Get<EntityIdentity>().Id, _world.TypeOf(entity), entity.Get<OwnershipState>().Owner, _world.TransportOf(entity));

    internal void Initialize(Entity actor, UnitDefinition type) => _mechanic.Initialize(actor, type);

    private static Dictionary<string, (CargoTransferPlan?, CargoTransferPlan?)> CompileTransfers(IEnumerable<UnitDefinition> types,
        IReadOnlyList<GameplayRegistration<ICargoTransferMode>> registrations)
    {
        var custom = new Dictionary<string, ICargoTransferMode>(StringComparer.Ordinal);
        foreach (var registration in registrations)
        {
            if (BuiltInMotion(registration.Id) is not null || !custom.TryAdd(registration.Id, registration.Create()))
                throw new ArgumentException($"Duplicate cargo transfer mode '{registration.Id}'.");
        }
        var result = new Dictionary<string, (CargoTransferPlan?, CargoTransferPlan?)>(StringComparer.Ordinal);
        foreach (var type in types)
            if (type.Transport is { } cargo && (cargo.UsesPickupOrder || cargo.UsesUnloadTransfer))
                result.Add(type.Id, (cargo.UsesPickupOrder ? Compile(type, cargo.Loading, true) : null,
                    cargo.UsesUnloadTransfer ? Compile(type, cargo.Unloading, false) : null));
        return result;

        CargoTransferPlan Compile(UnitDefinition type, CargoTransferSettings? settings, bool loading)
        {
            settings ??= new("instant");
            CargoTransferPlan plan;
            if (BuiltInMotion(settings.Mode) is { } motion)
            {
                int speed = settings.VerticalSpeed ?? (motion == CargoMotion.Parachute ? 96 : type.Flight!.VerticalSpeed);
                int ticks = settings.Ticks ?? (motion == CargoMotion.Parachute ?
                    (type.Flight!.CruiseAltitude + speed - 1) / speed : 0);
                plan = new(motion, ticks, speed);
            }
            else if (custom.TryGetValue(settings.Mode, out var mode))
                plan = mode.Plan(new(type, loading, settings));
            else throw new ArgumentException($"Unit '{type.Id}' uses unknown cargo transfer mode '{settings.Mode}'.");
            if (!Enum.IsDefined(plan.Motion) || plan.VerticalSpeed is < 1 or > 1024 || plan.Ticks is < 0 or > 2500 ||
                plan.Motion == CargoMotion.Parachute && (loading || plan.Ticks == 0) ||
                plan.Motion == CargoMotion.LowHover && (plan.Clearance <= SimulationWorld.FlightGroundContactHeight || plan.Clearance >= type.Flight!.CruiseAltitude))
                throw new ArgumentException($"Unit '{type.Id}' has an invalid cargo transfer plan for '{settings.Mode}'.");
            return plan;
        }
    }

    private static CargoMotion? BuiltInMotion(string mode) => mode switch
    {
        "instant" => CargoMotion.Immediate,
        "low-hover" => CargoMotion.LowHover,
        "landing" => CargoMotion.Landing,
        "parachute" => CargoMotion.Parachute,
        _ => null
    };

    internal CargoDescent CargoDrop(Entity carrier, EntityId passenger, OrderState orders, FlightState flight)
    {
        if (!orders.HasOrder || orders.ActiveOrder.Kind != UnitActionKind.UnloadAt || orders.OrderPhase != OrderPhase.Engaging ||
            !_transfers.TryGetValue(_world.TypeOf(carrier).Id, out var transfer) || transfer.Unloading is not { Motion: CargoMotion.Parachute } plan ||
            orders.ActiveOrder.Target != default && orders.ActiveOrder.Target != passenger)
            return default;
        bool forward = _world.TypeOf(carrier).Flight?.Mode == FlightMode.ForwardFlight;
        var passengers = Passengers(carrier);
        if (!forward && passengers[0] != passenger && orders.ActiveOrder.Target == default) return default;
        var point = orders.ActiveOrder.Position;
        int slot = passengers.IndexOf(passenger);
        if (forward && passengers.Length > 1)
            point = point with { X = point.X + (slot % 3 - 1) * 500, Y = point.Y + (slot / 3) * 480 };
        return new(flight.WorkStart, plan.Ticks, point, forward ? flight.WorkAnchor : null);
    }

    internal static void Apply(TransportSystem? system, ITransportWorld world, WorldCommand command)
    {
        var recipients = world.Recipients(command);
        if (command.Kind == CommandKind.Unload)
        {
            if (system is not null)
                foreach (var carrier in recipients)
                {
                    if (!system.HasPassengers(carrier) ||
                        command.TargetEntity != default && !system.Passengers(carrier).Contains(command.TargetEntity)) continue;
                    bool matchingType = command.TargetEntity != default && command.Amount == int.MaxValue;
                    if (world.TransportOf(carrier) is not { UsesUnloadTransfer: true } && world.CanBoardTransport(carrier))
                        system.Unload(carrier, command.TargetEntity, matchingType: matchingType);
                    else
                        world.IssueOrder(carrier.Get<EntityIdentity>().Id,
                            new(UnitActionKind.UnloadAt, carrier.Get<SpatialState>().Position, command.TargetEntity, Group: matchingType), command.Queued);
                }
            return;
        }

        var action = command.Kind switch
        {
            CommandKind.Enter => UnitActionKind.Enter,
            CommandKind.Pickup => UnitActionKind.Pickup,
            _ => UnitActionKind.UnloadAt
        };
        foreach (var actor in recipients)
            if (command.ContactId == 0 || command.Issuer == 0 || command.Issuer == actor.Get<OwnershipState>().Owner)
                world.IssueOrder(actor.Get<EntityIdentity>().Id, new(action, command.Position, command.TargetEntity)
                    { ContactId = command.ContactId }, command.Queued);
    }

    internal bool CanStartOrder(Entity actor, UnitOrder order) => order.Kind switch
    {
        UnitActionKind.Enter => CanEnter(actor, order.Target, out _),
        UnitActionKind.Pickup => CanPickup(actor, order.Target, out _),
        UnitActionKind.UnloadAt => HasPassengers(actor) && (order.Target == default || Passengers(actor).Contains(order.Target)),
        _ => true
    };

    internal bool CanBoardAtRally(Entity actor, EntityId target) =>
        CanEnter(actor, target, out var carrier) && _mechanic.HasRoom(ParticipantOf(actor), ParticipantOf(carrier));

    internal bool PrepareUnloadOrder(Entity carrier, WorldPosition destination)
    {
        var id = carrier.Get<EntityIdentity>().Id;
        int distance = _world.TypeOf(carrier).Transport!.UnloadDistance;
        if (distance < 0) { _world.Halt(id); return true; }
        return ObjectGeometry.Squared(carrier.Get<SpatialState>().Position, destination) <= (long)distance * distance ||
            _world.TrySetTarget(id, destination);
    }

    private bool CanEnter(Entity actor, EntityId id, out Entity carrier)
    {
        carrier = default;
        if (_world.TypeOf(actor).Passenger is null || HasPassengers(actor) ||
            !_world.TryGetEntity(id, out carrier) || actor.Get<EntityIdentity>().Id == id) return false;
        if (IsStored(carrier) || _world.IsUnderConstruction(carrier) || !_world.CanRequestBoarding(carrier) ||
            _world.TransportOf(carrier) is not { UsesPickupOrder: false }) return false;
        var passenger = ParticipantOf(actor);
        var host = ParticipantOf(carrier);
        return passenger.Owner != 0 && (passenger.Owner == host.Owner || host.Owner == 0 && !host.Type.Movable) &&
            _mechanic.Accepts(passenger, host);
    }

    private bool CanPickup(Entity carrier, EntityId target, out Entity actor)
    {
        actor = default;
        if (_world.TransportOf(carrier) is not { UsesPickupOrder: true } || HasPassengers(carrier) ||
            !_world.TryGetEntity(target, out actor) || actor == carrier || IsStored(actor) || HasPassengers(actor) ||
            _world.IsUnderConstruction(actor) || !_world.CanBePickedUp(actor) ||
            _world.TypeOf(actor).Passenger is null) return false;
        var passenger = ParticipantOf(actor);
        var host = ParticipantOf(carrier);
        return passenger.Owner != 0 && passenger.Owner == host.Owner && _mechanic.Accepts(passenger, host) && _mechanic.HasRoom(passenger, host);
    }

    internal void UpdatePickup(Entity carrier, UnitOrder order)
    {
        var id = carrier.Get<EntityIdentity>().Id;
        if (!CanPickup(carrier, order.Target, out var actor))
        {
            FinishTransportOrder(carrier);
            _world.FinishCargoTransfer(carrier);
            _world.Emit(new(_world.Tick, WorldEventKind.InvalidOrder, id, TargetEntity: order.Target));
            return;
        }
        var plan = _transfers[_world.TypeOf(carrier).Id].Loading!.Value;
        var approach = _world.PrepareCargoTransfer(carrier, actor.Get<SpatialState>().Position, _world.TypeOf(actor).Body, plan);
        if (approach == CargoApproach.Blocked)
        {
            FinishTransportOrder(carrier);
            _world.FinishCargoTransfer(carrier);
            _world.Emit(new(_world.Tick, WorldEventKind.NoRoute, id, TargetEntity: order.Target));
            return;
        }
        if (approach != CargoApproach.Ready)
        {
            carrier.Get<OrderState>().OrderPhase = OrderPhase.Approaching;
            return;
        }
        if (!_world.CargoWorkComplete(carrier, plan.Ticks)) return;

        FinishTransportOrder(carrier);
        _world.FinishCargoTransfer(carrier);
        FinishTransportOrder(actor);
        ref var orders = ref actor.Get<OrderState>();
        orders.SuspendedOrder = null;
        orders.CombatTarget = default;
        ref var presentation = ref actor.Get<PresentationState>();
        presentation.HasAim = false;
        presentation.AimEntity = default;
        Board(ParticipantOf(actor), ParticipantOf(carrier), carrier.Get<SpatialState>().Position);
    }

    internal void UpdateEnter(Entity actor, UnitOrder order)
    {
        var identity = actor.Get<EntityIdentity>();
        if (!CanEnter(actor, order.Target, out var carrier))
        {
            FinishTransportOrder(actor);
            _world.Emit(new(_world.Tick, WorldEventKind.InvalidOrder, identity.Id, TargetEntity: order.Target));
            return;
        }

        var carrierPosition = carrier.Get<SpatialState>().Position;
        if (!_world.BoardingRequestCurrent(actor, carrier)) { FinishTransportOrder(actor); return; }
        var position = actor.Get<SpatialState>().Position;
        var passenger = ParticipantOf(actor);
        var host = ParticipantOf(carrier);
        int range = _mechanic.BoardingRange(passenger, host);
        if (range < 0) throw new InvalidOperationException("Transport boarding range cannot be negative.");
        ref var orders = ref actor.Get<OrderState>();
        if (!_world.CanBoardTransport(carrier))
        {
            if (!_mechanic.HasRoom(passenger, host))
            {
                FinishTransportOrder(actor);
                _world.Emit(new(_world.Tick, WorldEventKind.TransportFull, identity.Id, TargetEntity: order.Target));
                return;
            }
            if (!_world.PrepareBoardingLanding(actor, carrier, range, out var approach))
            { _world.Halt(identity.Id); orders.OrderPhase = OrderPhase.Waiting; return; }
            if (!actor.Get<MotionState>().Moving || actor.Get<MotionState>().Target != approach)
                _world.ApproachTransport(actor, carrier, range, approach);
            orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
            return; // Boarding is possible only after touchdown, even if already within horizontal range.
        }
        if (ObjectGeometry.DistanceSquared(passenger.Type, position, host.Type, carrierPosition, out _, out _) > (long)range * range)
        {
            bool newGoal = orders.OrderPhase != OrderPhase.Approaching ||
                orders.ActiveOrder.Position != carrierPosition && (!actor.Get<MotionState>().Moving || (_world.Tick + identity.Id.Value) % 8 == 0);
            if (newGoal)
            {
                // Aim at the nearest face; terrain resolution chooses a legal stop beside a footprint.
                var approach = ObjectGeometry.ClosestPoint(host.Type, carrierPosition, position);
                orders.ActiveOrder = order with { Position = carrierPosition };
                if (!_world.ApproachTransport(actor, carrier, range, approach)) { FinishTransportOrder(actor); return; }
                orders.OrderPhase = OrderPhase.Approaching;
            }
            if (!actor.Get<MotionState>().Moving) FinishTransportOrder(actor);
            return;
        }

        FinishTransportOrder(actor);
        if (!_mechanic.HasRoom(passenger, host))
        {
            _world.Emit(new(_world.Tick, WorldEventKind.TransportFull, identity.Id, TargetEntity: order.Target));
            return;
        }

        Board(passenger, host, carrierPosition);
    }

    private void Board(TransportParticipant passenger, TransportParticipant host, WorldPosition position)
    {
        bool claimedNeutral = host.Owner == 0;
        if (claimedNeutral) _world.ChangeOwner(host.Id, passenger.Owner);
        passenger.Entity.Get<OrderState>().PendingOrders?.Clear();
        _mechanic.Board(passenger, host, claimedNeutral);
        _storedCount++;
        _world.PassengerBoarded(passenger.Id);
        _world.Emit(new(_world.Tick, WorldEventKind.EnteredTransport, passenger.Id, position,
            passenger.Entity.Get<EntityIdentity>().Type, TargetEntity: host.Id, Owner: passenger.Owner));
    }

    private void FinishTransportOrder(Entity actor)
    {
        ref var orders = ref actor.Get<OrderState>();
        orders.HasOrder = false;
        orders.OrderPhase = OrderPhase.Idle;
        _world.Halt(actor.Get<EntityIdentity>().Id);
    }

    internal void UpdateUnload(Entity carrier, UnitOrder order)
    {
        var destination = order.Position;
        var transport = _world.TransportOf(carrier)!;
        if (!HasPassengers(carrier) || order.Target != default && !Passengers(carrier).Contains(order.Target))
        {
            FinishTransportOrder(carrier);
            if (transport.UsesUnloadTransfer) _world.FinishCargoTransfer(carrier);
            return;
        }
        if (transport.UsesUnloadTransfer)
        {
            UpdateConfiguredUnload(carrier, destination, order.Target, order.Group);
            return;
        }
        if (!_world.PrepareUnloadLanding(carrier, destination)) return;
        int distance = transport.UnloadDistance;
        if (distance < 0 || ObjectGeometry.Squared(carrier.Get<SpatialState>().Position, destination) <= (long)distance * distance)
        {
            FinishTransportOrder(carrier);
            Unload(carrier, order.Target, destination, order.Group);
        }
        else if (!carrier.Get<MotionState>().Moving)
        {
            FinishTransportOrder(carrier);
            _world.Emit(new(_world.Tick, WorldEventKind.NoRoute, carrier.Get<EntityIdentity>().Id, destination));
        }
    }

    private void UpdateConfiguredUnload(Entity carrier, WorldPosition destination, EntityId requested, bool matchingType)
    {
        var passengers = Passengers(carrier);
        var actor = _world.GetEntity(requested == default ? passengers[0] : requested);
        int cargoType = matchingType ? actor.Get<EntityIdentity>().Type : -1;
        var identity = actor.Get<EntityIdentity>();
        var host = carrier.Get<EntityIdentity>().Id;
        _world.EnsureMotionIndex();
        var drop = destination with { Elevation = 0 };
        bool hasExit = _world.TryFindExitPlacement(identity.Type, drop, 0, out var exit, null, host);
        var plan = _transfers[_world.TypeOf(carrier).Id].Unloading!.Value;
        var approach = hasExit ? _world.PrepareCargoTransfer(carrier, exit, _world.TypeOf(actor).Body, plan) : CargoApproach.Blocked;
        if (approach == CargoApproach.Approaching)
        {
            carrier.Get<OrderState>().OrderPhase = OrderPhase.Approaching;
            return;
        }
        if (approach == CargoApproach.Ready && !_world.CargoWorkComplete(carrier, plan.Ticks)) return;

        FinishTransportOrder(carrier);
        _world.FinishCargoTransfer(carrier);
        if (approach == CargoApproach.Blocked)
        {
            _world.Emit(new(_world.Tick, WorldEventKind.UnloadBlocked, identity.Id, drop, identity.Type, TargetEntity: host));
            return;
        }
        // Only exterior loads inherit the heading of the aircraft on release.
        FacingDirection? facing = _world.TransportOf(carrier)!.External ? carrier.Get<PresentationState>().BodyFacing : null;
        do
        {
            Disembark(actor, host, exit, facing);
            if (requested != default && !matchingType) return;
            EntityId next = default;
            foreach (var id in Passengers(carrier))
                if (cargoType < 0 || _world.GetEntity(id).Get<EntityIdentity>().Type == cargoType)
                {
                    next = id;
                    break;
                }
            if (next == default) return;
            actor = _world.GetEntity(next);
            identity = actor.Get<EntityIdentity>();
            _world.EnsureMotionIndex();
        }
        while (_world.TryFindExitPlacement(identity.Type, drop, 3072, out exit, null, host));
        _world.Emit(new(_world.Tick, WorldEventKind.UnloadBlocked, identity.Id, drop, identity.Type, TargetEntity: host));
    }

    private void Unload(Entity carrier, EntityId passenger, WorldPosition? destination = null, bool matchingType = false)
    {
        if (IsStored(carrier) || !HasPassengers(carrier)) return;
        int cargoType = matchingType ? _world.GetEntity(passenger).Get<EntityIdentity>().Type : -1;
        _world.EnsureMotionIndex();
        var position = carrier.Get<SpatialState>().Position;
        var type = _world.TypeOf(carrier);
        int radius = Math.Max(type.Footprint?.HalfWidth ?? type.Body.HalfWidth, type.Footprint?.HalfHeight ?? type.Body.HalfHeight) + 3072;
        for (int i = 0; ;)
        {
            var occupants = Passengers(carrier);
            if (i >= occupants.Length) break;
            var id = occupants[i];
            if (passenger != default && !matchingType && id != passenger) { i++; continue; }
            var actor = _world.GetEntity(id);
            int unitType = actor.Get<EntityIdentity>().Type;
            if (cargoType >= 0 && unitType != cargoType) { i++; continue; }
            if (!_world.TryFindExitPlacement(unitType, position, radius, out var exit, type))
            {
                _world.Emit(new(_world.Tick, WorldEventKind.UnloadBlocked, id, position, unitType, TargetEntity: carrier.Get<EntityIdentity>().Id));
                i++;
                continue;
            }
            Disembark(actor, carrier.Get<EntityIdentity>().Id, exit, destination: destination);
        }
    }

    private void Disembark(Entity actor, EntityId carrier, WorldPosition exit, FacingDirection? facing = null, WorldPosition? destination = null)
    {
        var identity = actor.Get<EntityIdentity>();
        DetachPassenger(actor);
        _world.PlacePassenger(identity.Id, exit, facing);
        if (destination is { } goal) _world.IssueOrder(identity.Id, new(UnitActionKind.Move, goal), false);
        _world.Emit(new(_world.Tick, WorldEventKind.Unloaded, identity.Id, exit, identity.Type,
            TargetEntity: carrier, Owner: actor.Get<OwnershipState>().Owner));
    }

    private void DetachPassenger(Entity actor)
    {
        var id = CarrierOf(actor);
        if (id.Value == 0) return;
        bool returnNeutral = _mechanic.Detach(ParticipantOf(actor), ParticipantOf(_world.GetEntity(id)));
        _storedCount--;
        if (returnNeutral) _world.ChangeOwner(id, 0);
    }

    internal void RemovePassengers(Entity carrier)
    {
        if (!HasPassengers(carrier)) return;
        _mechanic.SuppressNeutralReturn(carrier);
        var occupants = Passengers(carrier);
        while (!occupants.IsEmpty)
        {
            _world.RemoveEntity(occupants[^1]);
            occupants = Passengers(carrier);
        }
    }

    internal bool BeforeRemove(Entity entity, bool wreck)
    {
        if (IsStored(entity)) { DetachPassenger(entity); wreck = false; }
        RemovePassengers(entity);
        return wreck;
    }

    internal static EntityId Project(TransportSystem? system, Entity entity, UnitDefinition type, ref uint visualStates, out SpatialState spatial)
    {
        if (type.Transport is not null && type.States.Contains("garrisoned"))
        {
            uint mask = type.StateMask("garrisoned");
            visualStates = system?.HasPassengers(entity) == true ? visualStates | mask : visualStates & ~mask;
        }

        var carrier = system?.CarrierOf(entity) ?? default;
        spatial = (carrier.Value != 0 ? system!._world.GetEntity(carrier) : entity).Get<SpatialState>();
        return carrier;
    }

    internal static void WriteEntityState(TransportSystem? system, BinaryWriter writer, Entity actor)
    {
        writer.Write(system?.CarrierOf(actor).Value ?? 0u);
        system?._mechanic.WriteEntityState(writer, actor);
    }

    internal void WriteState(BinaryWriter writer) => _mechanic.WriteState(writer);
}
