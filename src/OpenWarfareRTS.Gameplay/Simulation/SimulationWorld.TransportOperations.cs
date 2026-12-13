using Frent;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Transport;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    // Orders, spatial indexing and ordinary targeting share this presence check.
    private bool IsOnMap(Entity entity) => _transport?.IsStored(entity) != true &&
        (_journeys.Count == 0 || !InTransit(entity.Get<EntityIdentity>().Id)) &&
        (_dockedDrones.Count == 0 || !IsDockedDrone(entity.Get<EntityIdentity>().Id));

    IEnumerable<Entity> ITransportWorld.Recipients(WorldCommand command) => _orders.Recipients(command).Select(index => _entityHandles[index]);
    bool ITransportWorld.TryGetEntity(EntityId id, out Entity entity) => TryGetEntity(id, out entity);
    Entity ITransportWorld.GetEntity(EntityId id) => _entityHandles[_indices[id]];
    UnitDefinition ITransportWorld.TypeOf(Entity entity) => TypeOf(entity);
    TransportDefinition? ITransportWorld.TransportOf(Entity entity) => TypeOf(entity).TransportFor(CompletedUpgrade(entity));
    bool ITransportWorld.IsUnderConstruction(Entity entity) => (ReadLocalConditions(entity) & GameplayConditions.Constructing) != 0;
    bool ITransportWorld.CanBePickedUp(Entity entity) =>
        IsOnMap(entity) && ReadTransformation(entity.Get<EntityIdentity>().Id).Phase == TransformationPhase.None && !UpgradeImmobilizes(entity);
    CargoApproach ITransportWorld.PrepareCargoTransfer(Entity carrier, WorldPosition ground, BodyShape cargoBody, CargoTransferPlan plan)
    {
        var type = TypeOf(carrier);
        var body = type.Body;
        var state = carrier.Get<FlightState>();
        var here = carrier.Get<SpatialState>().Position;
        var over = new WorldPosition(Math.Clamp(ground.X, body.HalfWidth, Width - body.HalfWidth),
            Math.Clamp(ground.Y, body.HalfHeight, Depth - body.HalfHeight));
        int range = type.Transport!.UnloadDistance;
        int index = _indices[carrier.Get<EntityIdentity>().Id];
        if (type.Flight!.Mode == FlightMode.ForwardFlight && plan.Motion == CargoMotion.Parachute)
        {
            if (carrier.Get<OrderState>().OrderPhase == OrderPhase.Engaging) return CargoApproach.Ready;
            if (Airborne(carrier) && DistanceSquared(here, over) <= 768L * 768)
            {
                state.WorkAnchor = here;
                Halt(index);
                return CargoApproach.Ready;
            }
            SetTarget(index, over);
            if (state.Phase == FlightPhase.Landed) carrier.Get<MotionState>().Moving = true;
            return CargoApproach.Approaching;
        }
        bool landing = plan.Motion == CargoMotion.Landing;
        if (landing)
        {
            int radius = (int)Math.Min(8192, (long)range + Math.Max(body.HalfWidth + cargoBody.HalfWidth, body.HalfHeight + cargoBody.HalfHeight) * 2);
            var avoid = new WorldBox(ground.X - cargoBody.HalfWidth, ground.Y - cargoBody.HalfHeight,
                ground.X + cargoBody.HalfWidth, ground.Y + cargoBody.HalfHeight);
            EnsureMotionIndex();
            var currentGround = GroundPosition(here, 0);
            if (ValidLandingSite(currentGround)) over = currentGround;
            else if (ValidLandingSite(state.LandingPoint)) over = state.LandingPoint;
            else if (!TryFindExitPlacement(carrier.Get<EntityIdentity>().Type, ground, radius, out over, avoid: avoid,
                cargoCarrier: carrier.Get<EntityIdentity>().Id) ||
                !ValidLandingSite(over)) return CargoApproach.Blocked;
            state.LandingPoint = over;

            bool ValidLandingSite(WorldPosition site) =>
                ObjectGeometry.Squared(site, ground) <= (long)radius * radius &&
                !BodyGeometry.SweptBox(site, site, avoid, body) && BoardingSiteClear(carrier, site);
        }
        else if (ObjectGeometry.Squared(over, ground) > (long)range * range) return CargoApproach.Blocked;

        const int alignment = 48;
        bool tracking = plan.Motion == CargoMotion.LowHover && carrier.Get<OrderState>().ActiveOrder.Kind == UnitActionKind.Pickup;
        int approachTolerance = landing ? 0 : tracking ? Math.Max(alignment, Math.Min(range, 384)) : alignment;
        if (state.Phase == FlightPhase.TakingOff || state.Phase == FlightPhase.Landed && !landing ||
            ObjectGeometry.Squared(here, over) > (long)approachTolerance * approachTolerance)
        {
            if (!SetTarget(index, over)) return CargoApproach.Blocked;
            if (state.Phase == FlightPhase.CargoTransfer) state.Phase = FlightPhase.TakingOff;
            carrier.Get<MotionState>().Moving = true; // Start a vertical takeoff even if already over the target.
            return CargoApproach.Approaching;
        }

        int height = plan.Motion switch
        {
            CargoMotion.Landing => over.Elevation,
            CargoMotion.LowHover => Math.Max(ground.Elevation, GroundHeight(here)) + plan.Clearance,
            _ => FlightCruiseAt(here, type)
        };
        var transferPoint = (tracking ? over : here) with { Elevation = height };
        if (!landing && FlightRelief.HasRelief && FlightRelief.Peak(here, transferPoint, body) + type.Flight!.HalfHeight > height)
            return CargoApproach.Blocked;
        Halt(index);
        state.Phase = FlightPhase.CargoTransfer;
        if (here == transferPoint) return CargoApproach.Ready;
        bool hadGroundContact = GroundContact(carrier);
        bool reached = PreciseFlightMove(carrier, transferPoint, type.Flight!.Speed, verticalSpeed: plan.VerticalSpeed);
        if (hadGroundContact != GroundContact(carrier)) _motionIndexDirty = true;
        return reached && here.Elevation == height ? CargoApproach.Ready : CargoApproach.Approaching;
    }

    bool ITransportWorld.CargoWorkComplete(Entity carrier, int ticks)
    {
        var state = carrier.Get<FlightState>();
        ref var orders = ref carrier.Get<OrderState>();
        if (orders.OrderPhase != OrderPhase.Engaging)
        {
            orders.OrderPhase = OrderPhase.Engaging;
            state.WorkStart = Tick;
        }
        return Tick - state.WorkStart >= ticks;
    }

    void ITransportWorld.FinishCargoTransfer(Entity carrier) => FinishCargoTransfer(carrier);

    private void FinishCargoTransfer(Entity carrier)
    {
        var state = carrier.Get<FlightState>();
        if (state.Phase != FlightPhase.CargoTransfer) return;
        var here = carrier.Get<SpatialState>().Position;
        state.Phase = here.Elevation == GroundHeight(here) ? FlightPhase.Landed :
            here.Elevation >= FlightCruiseAt(here, TypeOf(carrier)) ? FlightPhase.Hovering : FlightPhase.TakingOff;
        state.LandingPoint = default;
        state.WorkStart = 0;
    }
    bool ITransportWorld.CanBoardTransport(Entity carrier) => !IsAircraft(carrier) ||
        carrier.Get<FlightState>().Phase is FlightPhase.Landed or FlightPhase.Servicing;
    bool ITransportWorld.CanRequestBoarding(Entity carrier) => !IsAircraft(carrier) ||
        carrier.Get<FlightState>().Phase is FlightPhase.Landed or FlightPhase.Servicing ||
        TypeOf(carrier).Flight!.Mode == FlightMode.Hover;
    bool ITransportWorld.BoardingRequestCurrent(Entity passenger, Entity carrier) => !IsAircraft(carrier) ||
        passenger.Get<OrderState>().ActiveOrder.BoardingRevision == carrier.Get<FlightState>().BoardingRevision;
    bool ITransportWorld.PrepareBoardingLanding(Entity passenger, Entity carrier, int range, out WorldPosition approach) =>
        PrepareBoardingLanding(passenger, carrier, range, out approach);
    bool ITransportWorld.ApproachTransport(Entity passenger, Entity carrier, int range, WorldPosition goal)
    {
        if (_navigation is { } map && IsAircraft(carrier) && carrier.Get<FlightState>().Base != default)
        {
            var flight = carrier.Get<FlightState>();
            var site = flight.ReturnRequested ? flight.LandingPoint : carrier.Get<SpatialState>().Position;
            if (BoardingApproach(passenger, carrier, site, range, out var dock, passThrough: true))
            { GroundMovement.SetTarget(passenger, dock, map); return true; }
        }
        return SetTarget(_indices[passenger.Get<EntityIdentity>().Id], goal);
    }
    bool ITransportWorld.PrepareUnloadLanding(Entity carrier, WorldPosition destination)
    {
        if (!IsAircraft(carrier) || carrier.Get<FlightState>().Phase == FlightPhase.Landed) return true;
        var f = carrier.Get<FlightState>();
        f.LandRequested = true; f.LandingPoint = GroundPosition(destination, 0);
        carrier.Get<MotionState>().Moving = true;
        return false;
    }

    void ITransportWorld.IssueOrder(EntityId actor, UnitOrder order, bool queued) => _orders.IssueOrder(_indices[actor], order, queued);
    bool ITransportWorld.TrySetTarget(EntityId actor, WorldPosition position) => SetTarget(_indices[actor], position);
    void ITransportWorld.Halt(EntityId actor) => Halt(_indices[actor]);
    void ITransportWorld.ChangeOwner(EntityId actor, uint owner) => ChangeOwner(_indices[actor], owner);
    void ITransportWorld.RemoveEntity(EntityId actor) => DestroyIndex(_indices[actor], wreck: false);

    void ITransportWorld.EnsureMotionIndex() => EnsureMotionIndex();
    bool ITransportWorld.TryFindExitPlacement(int type, WorldPosition origin, int radius, out WorldPosition exit, UnitDefinition? carrier,
        EntityId cargoCarrier) => TryFindExitPlacement(type, origin, radius, out exit, carrier, cargoCarrier: cargoCarrier);

    void ITransportWorld.PassengerBoarded(EntityId actor)
    {
        int index = _indices[actor];
        var entity = _entityHandles[index];
        if (entity.Has<TruckState>())
        {
            ref var truck = ref entity.Get<TruckState>();
            truck.Station = default;
            truck.Arrival = 0;
        }
        _capture?.Reset(entity);
        CancelWindups(index);
        _motionIndexDirty = true;
    }

    void ITransportWorld.PlacePassenger(EntityId actor, WorldPosition exit, FacingDirection? facing)
    {
        int index = _indices[actor];
        var entity = _entityHandles[index];
        entity.Get<SpatialState>() = new(exit);
        GroundMovement.SetStranded(entity, false);
        if (facing is { } heading)
        {
            ref var presentation = ref entity.Get<PresentationState>();
            presentation.BodyFacing = presentation.PreviousBodyFacing = presentation.WeaponFacing = presentation.PreviousWeaponFacing = heading;
        }
        Halt(index);
        (_motion ?? _combatIndex)?.Add(actor, exit, TypeOf(entity).Body);
        CancelWindups(index);
    }

    void ITransportWorld.Emit(WorldEvent value) => EmitEvent(value);
}
