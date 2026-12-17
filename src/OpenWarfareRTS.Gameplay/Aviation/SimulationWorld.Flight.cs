using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly SortedSet<EntityId> _aircraft = new(Comparer<EntityId>.Create((a, b) => a.Value.CompareTo(b.Value)));
    private readonly SortedSet<EntityId> _airbases = new(Comparer<EntityId>.Create((a, b) => a.Value.CompareTo(b.Value)));
    private readonly Dictionary<(EntityId Base, int Slot), EntityId> _airSlots = new();
    private readonly Dictionary<EntityId, EntityId> _runways = new();
    private readonly List<EntityId> _flightCandidates = [];
    internal const int FlightGroundContactHeight = 512;
    private MotionIndex? _airIndex;

    private EntityId[]? _flightOrder;
    private EntityId[] FlightOrder() => _flightOrder ??= _aircraft.ToArray();
    private EntityId[] _serviceOrder = [];
    private Comparison<EntityId>? _serviceComparison;

    public bool TryGetFlight(EntityId id, out FlightSnapshot snapshot)
    {
        ThrowIfDisposed(); snapshot = default;
        if (!TryGetEntity(id, out var actor) || !actor.Has<FlightState>()) return false;
        var f = actor.Get<FlightState>();
        snapshot = f.Snapshot(!IsDockedDrone(id) && Airborne(actor)); return true;
    }

    private bool IsAircraft(Entity actor) => actor.Has<FlightState>();
    private bool Airborne(Entity actor) => IsAircraft(actor) && !OnMobileAirbase(actor) &&
        actor.Get<SpatialState>().Position.Elevation > GroundHeight(actor.Get<SpatialState>().Position) + 256;
    private bool GroundContact(Entity actor) => !IsAircraft(actor) || actor.Get<FlightState>().Delivery == null && !OnMobileAirbase(actor) &&
        actor.Get<SpatialState>().Position.Elevation <= GroundHeight(actor.Get<SpatialState>().Position) + FlightGroundContactHeight;
    private bool OnMobileAirbase(Entity actor) => actor.Get<FlightState>() is
        { Phase: FlightPhase.Servicing or FlightPhase.Landed, Base: var id } &&
        id != default && TryGetEntity(id, out var host) && TypeOf(host).Movable;
    private int GroundHeight(WorldPosition point) => GroundPosition(point, 0).Elevation;
    private TargetCategories CategoriesOf(Entity actor) => IsSubmerged(actor) ? TargetCategories.Submerged :
        Airborne(actor) ? TypeOf(actor).AirborneCategories(actor.Get<FlightState>().Descent) : TypeOf(actor).TargetCategories;
    private bool FlightPlacementAllowed(UnitDefinition type, WorldPosition point, uint owner)
    {
        InitializeFlightTerrain();
        if (point.X < type.Body.HalfWidth || point.Y < type.Body.HalfHeight || point.X > Width - type.Body.HalfWidth || point.Y > Depth - type.Body.HalfHeight) return false;
        if (point.Elevation > GroundHeight(point) + 256)
            return !FlightRelief.HasRelief || point.Elevation - type.Flight!.HalfHeight >= FlightRelief.Peak(point, point, type.Body);
        if (!FlightSupportClear(point, type.Body)) return false;
        EntityId ignored = default;
        foreach (var baseId in _airbases)
        {
            var provider = _entityHandles[_indices[baseId]]; var definition = TypeOf(provider).Airbase!;
            if (provider.Get<OwnershipState>().Owner != owner || IsConstructing(provider) ||
                !HasEquipment(provider, definition.RequiredEquipment) || !definition.Accepts.Contains(type.Flight!.ServiceType) || type.Flight.NeedsRunway && !definition.RunwayStart.HasValue) continue;
            for (int slot = 0; slot < definition.Slots.Count; slot++)
                if (BasePoint(provider, definition.Slots[slot]) == point && !_airSlots.ContainsKey((baseId, slot))) { ignored = baseId; break; }
            if (ignored.Value != 0) break;
        }
        if (ignored.Value == 0 && point.Elevation != GroundHeight(point)) return false;
        if (ignored.Value == 0 && _navigation is not null && !TerrainGeometry.CanStop(_navigation.Grid, point, type.Body, type.Locomotor)) return false;
        if (ignored.Value == 0 && type.Flight!.NeedsRunway) return false;
        (_combatIndex ?? _motion)?.Query(point, point, Math.Max(type.Body.HalfWidth, type.Body.HalfHeight), _flightCandidates);
        foreach (var id in _flightCandidates)
        {
            if (id == ignored || !TryGetEntity(id, out var other) || !GroundContact(other)) continue;
            var p = other.Get<SpatialState>().Position; var otherType = TypeOf(other);
            if (otherType.Footprint is { } footprint)
            {
                foreach (var cell in footprint.Cells) if (BodyGeometry.SweptBox(point, point, footprint.Bounds(cell, p), type.Body)) return false;
            }
            else if (BodyGeometry.Overlap(point, point, type.Body, p, p, otherType.Body)) return false;
        }
        return true;
    }
    private bool WeaponAccepts(WeaponDefinition weapon, Entity actor) => weapon.CanTarget(CategoriesOf(actor)) &&
        (weapon.RequiredTerrain is not byte terrain || OnWeaponTerrain(actor, terrain));
    private bool FlightCanFire(Entity actor)
    {
        if (!IsAircraft(actor)) return true;
        var f = actor.Get<FlightState>();
        return f.Phase is FlightPhase.Flying or FlightPhase.Hovering or FlightPhase.Loitering &&
            !f.ReturnRequested;
    }

    private bool FlightFiringArc(Entity actor, WorldPosition target)
    {
        if (!IsAircraft(actor)) return true;
        var d = AirMovement.Direction(actor.Get<FlightState>().Heading); var p = actor.Get<SpatialState>().Position;
        long x = (long)target.X - p.X, y = (long)target.Y - p.Y;
        if (x == 0 && y == 0) return TypeOf(actor).Flight!.Mode == FlightMode.Hover;
        long dot = x * d.X + y * d.Y;
        long cross = x * d.Y - y * d.X;
        return dot > 0 && Math.Abs(cross) <= dot;
    }

    private void InitializeFlight(Entity actor, UnitDefinition type, EntityId id)
    {
        if (type.Flight is { } definition)
        {
            var position = actor.Get<SpatialState>().Position;
            actor.Add(new FlightState {
                Phase = position.Elevation > GroundHeight(position) + 256 ? FlightPhase.Flying : FlightPhase.Landed });
            foreach (var baseId in _airbases)
            {
                var provider = _entityHandles[_indices[baseId]]; var airbase = TypeOf(provider).Airbase!;
                if (!CompatibleAirbase(actor, provider)) continue;
                for (int slot = 0; slot < airbase.Slots.Count; slot++)
                    if (BasePoint(provider, airbase.Slots[slot]) == position && !_airSlots.ContainsKey((baseId, slot)))
                    {
                        var f = actor.Get<FlightState>(); f.Base = baseId; f.Slot = slot; f.LandingPoint = position;
                        _airSlots[(baseId, slot)] = id;
                        break;
                    }
                if (actor.Get<FlightState>().Base.Value != 0) break;
            }
            _aircraft.Add(id); _flightOrder = null;
        }
        if (type.Airbase is not null) _airbases.Add(id);
    }

    private bool TryProduceAircraft(Entity producer, int type, out EntityId created)
    {
        created = default;
        var flight = _types[type].Flight!; var airbase = TypeOf(producer).Airbase;
        if (airbase is null || !airbase.Accepts.Contains(flight.ServiceType) || flight.NeedsRunway && !airbase.RunwayStart.HasValue) return false;
        InitializeFlightTerrain();
        var baseId = producer.Get<EntityIdentity>().Id;
        for (int slot = 0; slot < airbase.Slots.Count; slot++)
        {
            if (_airSlots.ContainsKey((baseId, slot))) continue;
            var point = BasePoint(producer, airbase.Slots[slot]);
            var body = _types[type].Body;
            if (point.X < body.HalfWidth || point.Y < body.HalfHeight || point.X > Width - body.HalfWidth || point.Y > Depth - body.HalfHeight ||
                !FlightSupportClear(point, body)) continue;
            (_combatIndex ?? _motion)!.Query(point, point, Math.Max(_types[type].Body.HalfWidth, _types[type].Body.HalfHeight), _flightCandidates);
            bool occupied = false;
            foreach (var otherId in _flightCandidates)
            {
                if (otherId == baseId || !TryGetEntity(otherId, out var other) || !GroundContact(other)) continue;
                var otherType = TypeOf(other); var p = other.Get<SpatialState>().Position;
                if (otherType.Footprint is { } footprint)
                {
                    foreach (var cell in footprint.Cells)
                        occupied |= BodyGeometry.SweptBox(point, point, footprint.Bounds(cell, p), _types[type].Body);
                }
                else occupied |= BodyGeometry.Overlap(point, point, _types[type].Body, p, p, otherType.Body);
            }
            if (occupied) continue;
            created = Spawn(type, point, producer.Get<OwnershipState>().Owner);
            var f = _entityHandles[_indices[created]].Get<FlightState>(); f.Base = baseId; f.Slot = slot; f.LandingPoint = point;
            _airSlots[(baseId, slot)] = created;
            return true;
        }
        return false;
    }

    private void ReleaseAirAssignment(EntityId id, FlightState f, bool force = false)
    {
        if (f.RunwayReserved && _runways.GetValueOrDefault(f.Base) == id) _runways.Remove(f.Base);
        f.RunwayReserved = false;
        if (!force && TryGetEntity(f.Base, out var provider) && TypeOf(provider).Airbase?.KeepsParking == true) return;
        if (_airSlots.GetValueOrDefault((f.Base, f.Slot)) == id) _airSlots.Remove((f.Base, f.Slot));
        f.Base = default; f.Slot = -1;
    }

    private void BeforeFlightOrder(Entity actor, bool preserveBoarding = false)
    {
        if (!IsAircraft(actor)) return;
        if (!preserveBoarding) CancelBoardingRequests(actor);
        actor.Get<FlightState>().WorkTarget = default;
        var f = actor.Get<FlightState>();
        ReleaseAirAssignment(actor.Get<EntityIdentity>().Id, f);
        f.ReturnRequested = f.LandRequested = false; f.ExitPoint = default;
        if (actor.Has<AmmoServiceState>()) actor.Get<AmmoServiceState>().ReloadWork = 0;
        f.ServiceResume = null;
        if (f.Phase == FlightPhase.CargoTransfer) FinishCargoTransfer(actor);
        if (f.Phase is FlightPhase.Approaching or FlightPhase.Landing) f.Phase = FlightPhase.TakingOff;
        if (f.Phase is FlightPhase.Taxiing or FlightPhase.RunwayTakeoff or FlightPhase.RunwayLanding)
            f.Phase = GroundContact(actor) ? FlightPhase.Landed : FlightPhase.TakingOff;
        if (f.Phase == FlightPhase.Servicing) f.Phase = FlightPhase.Landed;
    }

    private bool StartFlightOrder(Entity actor, UnitOrder order)
    {
        if (!IsAircraft(actor)) return false;
        var f = actor.Get<FlightState>(); var definition = TypeOf(actor).Flight!;
        if (order.Kind == UnitActionKind.Land && definition.NeedsRunway) return false;
        var body = TypeOf(actor).Body;
        if (order.Kind == UnitActionKind.Land && (order.Position.X < body.HalfWidth || order.Position.Y < body.HalfHeight ||
            order.Position.X > Width - body.HalfWidth || order.Position.Y > Depth - body.HalfHeight)) return false;
        if (order.Kind == UnitActionKind.Land && order.Target != default && !IsBoardingPassenger(order.Target, actor)) return false;
        if (order.Kind == UnitActionKind.Land && _navigation is not null &&
            (!TerrainGeometry.CanStop(_navigation.Grid, order.Position, TypeOf(actor).Body, TypeOf(actor).Locomotor) ||
                !FlightSupportClear(GroundPosition(order.Position, 0), TypeOf(actor).Body))) return false;
        if (order.Kind == UnitActionKind.ReturnToBase && order.Target.Value != 0 &&
            (!TryGetEntity(order.Target, out var provider) || !CompatibleAirbase(actor, provider))) return false;
        BeforeFlightOrder(actor, preserveBoarding: order.Kind == UnitActionKind.Land && order.Target != default);
        f.RequestTick = Tick; f.RetryTick = 0;
        f.ReturnRequested = order.Kind == UnitActionKind.ReturnToBase;
        if (f.ReturnRequested && definition.Mode == FlightMode.Hover && order.Target == default)
            f.ServiceResume = actor.Get<SpatialState>().Position;
        f.LandRequested = order.Kind == UnitActionKind.Land;
        if (f.LandRequested) f.LandingPoint = GroundPosition(order.Position, 0);
        if (f.ReturnRequested && order.Target.Value != 0 && f.Base != order.Target) ReleaseAirAssignment(actor.Get<EntityIdentity>().Id, f, true);
        actor.Get<MotionState>().Moving = true;
        return true;
    }

    private void RequestAirService(Entity actor, bool resume)
    {
        var flight = actor.Get<FlightState>();
        if (flight.ReturnRequested) return;
        if (!resume) _orders.ReplaceWithAutomaticWork(_indices[actor.Get<EntityIdentity>().Id]);
        var orders = actor.Get<OrderState>();
        var position = actor.Get<SpatialState>().Position;
        bool forward = TypeOf(actor).Flight!.Mode == FlightMode.ForwardFlight;
        flight.ServiceResume = !resume ? null : forward ? orders.ActiveOrder.Kind switch
        {
            UnitActionKind.AttackMove or UnitActionKind.Patrol or UnitActionKind.ForceFire => orders.ActiveOrder.Position,
            UnitActionKind.Move when actor.Get<MotionState>().Target != default => actor.Get<MotionState>().Target,
            _ => position
        } : position;
        flight.ReturnRequested = true;
        flight.RequestTick = Tick;
    }

    private bool CompatibleAirbase(Entity actor, Entity provider)
    {
        var flight = TypeOf(actor).Flight!; var airbase = TypeOf(provider).Airbase;
        return airbase is not null && actor.Get<OwnershipState>().Owner == provider.Get<OwnershipState>().Owner &&
            !IsConstructing(provider) && HasEquipment(provider, airbase.RequiredEquipment) && airbase.Accepts.Contains(flight.ServiceType) &&
            (!flight.NeedsRunway || airbase.RunwayStart.HasValue);
    }

    private void DetachAirbase(EntityId baseId)
    {
        foreach (var id in FlightOrder())
        {
            var actor = _entityHandles[_indices[id]]; var f = actor.Get<FlightState>();
            if (f.Base != baseId) continue;
            ReleaseAirAssignment(id, f, true);
            if (f.Phase == FlightPhase.Servicing) f.Phase = FlightPhase.Landed;
            else if (f.Phase is FlightPhase.Taxiing or FlightPhase.RunwayTakeoff or FlightPhase.RunwayLanding or FlightPhase.Landing or FlightPhase.Approaching)
                f.Phase = GroundContact(actor) ? FlightPhase.Landed : FlightPhase.TakingOff;
        }
    }

    private WorldPosition BasePoint(Entity provider, WorldPosition offset)
    {
        var p = provider.Get<SpatialState>().Position;
        var rotated = RotationOf(provider) switch { 1 => new WorldPosition(-offset.Y, offset.X), 2 => new(-offset.X, -offset.Y), 3 => new(offset.Y, -offset.X), _ => offset };
        if (TypeOf(provider).Movable)
        {
            var facing = provider.Get<PresentationState>().BodyFacing;
            int angle = AirMovement.Heading(facing.X, facing.Y);
            var right = AirMovement.Direction(angle + 256);
            var forward = AirMovement.Direction(angle);
            rotated = new((int)(((long)right.X * offset.X - (long)forward.X * offset.Y) / 65536),
                (int)(((long)right.Y * offset.X - (long)forward.Y * offset.Y) / 65536));
        }
        return new(p.X + rotated.X, p.Y + rotated.Y, p.Elevation + offset.Elevation);
    }

    private bool PointOnAirbase(Entity provider, WorldPosition point)
    {
        var type = TypeOf(provider); var center = provider.Get<SpatialState>().Position;
        if (type.Footprint is not { } footprint)
            return type.Airbase!.Slots.Any(slot => DistanceSquared(BasePoint(provider, slot), point) <= 512L * 512);
        foreach (var cell in footprint.Cells)
        {
            var box = type.Footprint.Bounds(cell, center);
            if (point.X >= box.MinX && point.X <= box.MaxX && point.Y >= box.MinY && point.Y <= box.MaxY) return true;
        }
        return false;
    }

    private bool AssignAirbase(Entity actor)
    {
        var f = actor.Get<FlightState>(); var id = actor.Get<EntityIdentity>().Id;
        if (f.Base.Value != 0 && TryGetEntity(f.Base, out var home) && CompatibleAirbase(actor, home)) return true;
        ReleaseAirAssignment(id, f, true);
        if (Tick < f.RetryTick) return false;
        f.RetryTick = Tick + 25;
        var p = actor.Get<SpatialState>().Position;
        EntityId best = default; int slot = -1; long distance = long.MaxValue;
        var requested = actor.Get<OrderState>().ActiveOrder;
        foreach (var baseId in _airbases)
        {
            if (requested.Kind == UnitActionKind.ReturnToBase && requested.Target.Value != 0 && baseId != requested.Target &&
                TryGetEntity(requested.Target, out var specified) && CompatibleAirbase(actor, specified)) continue;
            var provider = _entityHandles[_indices[baseId]];
            if (!CompatibleAirbase(actor, provider)) continue;
            if (TypeOf(actor).Flight!.NeedsRunway && actor.Get<FlightState>().Phase == FlightPhase.Landed &&
                !PointOnAirbase(provider, actor.Get<SpatialState>().Position)) continue;
            var definition = TypeOf(provider).Airbase!;
            for (int s = 0; s < definition.Slots.Count; s++)
            {
                if (_airSlots.ContainsKey((baseId, s))) continue;
                var point = BasePoint(provider, definition.Slots[s]);
                if (!FlightSupportClear(point, TypeOf(actor).Body)) continue;
                long d = DistanceSquared(p, point);
                if (d >= distance) continue;
                distance = d; best = baseId; slot = s;
            }
        }
        if (slot < 0) return false;
        f.Base = best; f.Slot = slot; _airSlots[(best, slot)] = id;
        f.LandingPoint = BasePoint(_entityHandles[_indices[best]], TypeOf(_entityHandles[_indices[best]]).Airbase!.Slots[slot]);
        return true;
    }

    private bool ReserveRunway(EntityId id, FlightState f)
    {
        if (_runways.TryGetValue(f.Base, out var other) && other != id) return false;
        _runways[f.Base] = id; f.RunwayReserved = true; return true;
    }

    // Suppress only during the ground pass. Orders and published poses retain the aircraft's real motion state.
    private void SuspendAirMovement()
    {
        foreach (var id in FlightOrder())
        {
            var actor = _entityHandles[_indices[id]]; var f = actor.Get<FlightState>();
            f.MovementRequested = actor.Get<MotionState>().Moving; actor.Get<MotionState>().Moving = false;
        }
    }

    private void UpdateFlights()
    {
        if (_aircraft.Count == 0) return;
        var ids = FlightOrder();
        _airIndex ??= new(1024); _airIndex.Clear(ids.Length);
        foreach (var id in ids)
        {
            if (InTransit(id) || IsDockedDrone(id)) continue;
            var actor = _entityHandles[_indices[id]];
            _airIndex.Add(id, actor.Get<SpatialState>().Previous, TypeOf(actor).Body);
        }
        bool hasRequests = false;
        foreach (var id in ids)
        {
            var f = _entityHandles[_indices[id]].Get<FlightState>();
            if (f.ReturnRequested || f.LandRequested) { hasRequests = true; break; }
        }
        if (hasRequests)
        {
            if (_serviceOrder.Length < ids.Length) Array.Resize(ref _serviceOrder, ids.Length);
            ids.CopyTo(_serviceOrder, 0);
            _serviceComparison ??= (a, b) =>
            {
                var af = _entityHandles[_indices[a]].Get<FlightState>(); var bf = _entityHandles[_indices[b]].Get<FlightState>();
                long at = af.ReturnRequested || af.LandRequested ? af.RequestTick : long.MaxValue;
                long bt = bf.ReturnRequested || bf.LandRequested ? bf.RequestTick : long.MaxValue;
                int compare = at.CompareTo(bt); return compare != 0 ? compare : a.Value.CompareTo(b.Value);
            };
            _serviceOrder.AsSpan(0, ids.Length).Sort(_serviceComparison);
        }
        foreach (var id in hasRequests ? _serviceOrder.AsSpan(0, ids.Length) : ids.AsSpan())
        {
            StepCancellation.ThrowIfCancellationRequested();
            if (InTransit(id) || IsDockedDrone(id)) continue;
            var actor = _entityHandles[_indices[id]]; var f = actor.Get<FlightState>();
            if (f.Delivery is { } delivery)
            {
                FlyDelivery(actor, f, delivery);
                continue;
            }
            ref var motion = ref actor.Get<MotionState>(); motion.Moving = f.MovementRequested;
            if (!f.ReturnRequested && _droneControllers.TryGetValue(id, out var escort))
            {
                if (_mechanics.Orbits != null && FlyOrbitalSupplyDrone(_indices[id], escort.Controller, escort.Slot)) continue;
                if (ReturnDroneToHangar(_indices[id], escort.Controller)) continue;
                UpdateEscortOrder(_indices[id], escort.Controller, escort.Slot);
            }
            var definition = TypeOf(actor).Flight!;
            if (f.Base.Value != 0 && (!TryGetEntity(f.Base, out var host) || !CompatibleAirbase(actor, host)))
            {
                ReleaseAirAssignment(id, f, true);
                if (f.Phase is FlightPhase.Landing or FlightPhase.Approaching or FlightPhase.Taxiing or FlightPhase.RunwayLanding or FlightPhase.RunwayTakeoff)
                    f.Phase = FlightPhase.TakingOff;
                if (f.Phase == FlightPhase.Servicing) f.Phase = FlightPhase.Landed;
            }
            ref var orders = ref actor.Get<OrderState>();
            if (f.LandRequested && orders.ActiveOrder.Kind == UnitActionKind.Land && orders.ActiveOrder.Target != default &&
                !IsBoardingPassenger(orders.ActiveOrder.Target, actor))
            {
                BeforeFlightOrder(actor, preserveBoarding: true);
                orders.HasOrder = false;
                Halt(_indices[id]);
            }
            bool go = motion.Moving || definition.Mode == FlightMode.ForwardFlight && orders.HasOrder &&
                orders.ActiveOrder.Kind is UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.AttackContact or UnitActionKind.ForceFire;
            if (f.ReturnRequested)
            {
                if (!AssignAirbase(actor))
                {
                    if (f.Phase is FlightPhase.Landed or FlightPhase.Servicing) motion.Moving = false;
                    else FlyAircraft(actor, motion.Target, false);
                    continue;
                }
                var provider = _entityHandles[_indices[f.Base]];
                var oldLandingPoint = f.LandingPoint;
                f.LandingPoint = BasePoint(provider, TypeOf(provider).Airbase!.Slots[f.Slot]);
                if (TypeOf(provider).Movable &&
                    f.Phase is FlightPhase.Landing or FlightPhase.Servicing or FlightPhase.Landed &&
                    DistanceSquared(actor.Get<SpatialState>().Position, oldLandingPoint) == 0)
                {
                    var current = actor.Get<SpatialState>().Position;
                    actor.Get<SpatialState>().Position = f.LandingPoint with
                    { Elevation = current.Elevation + f.LandingPoint.Elevation - oldLandingPoint.Elevation };
                }
            }
            if (f.Phase is FlightPhase.Landed or FlightPhase.Servicing)
            {
                if (f.ReturnRequested && actor.Get<SpatialState>().Position == f.LandingPoint)
                { f.Phase = FlightPhase.Servicing; motion.Moving = false; continue; }
                if (f.ReturnRequested) go = true;
                if (!go && !f.LandRequested) { motion.Moving = false; continue; }
                if (f.LandRequested && DistanceSquared(actor.Get<SpatialState>().Position, f.LandingPoint) == 0)
                { f.LandRequested = false; orders.HasOrder = false; motion.Moving = false; continue; }
                if (definition.NeedsRunway)
                {
                    if (!AssignAirbase(actor) || !ReserveRunway(id, f)) { motion.Moving = true; continue; }
                    f.Phase = FlightPhase.Taxiing; f.TaxiToParking = false;
                }
                else f.Phase = FlightPhase.TakingOff;
            }
            if (f.Phase == FlightPhase.Taxiing)
            {
                var provider = _entityHandles[_indices[f.Base]]; var airbase = TypeOf(provider).Airbase!;
                var start = BasePoint(provider, airbase.RunwayStart!.Value);
                var point = f.TaxiToParking ? BasePoint(provider, airbase.Slots[f.Slot]) : start;
                if (PreciseFlightMove(actor, point, definition.Speed / 2))
                {
                    if (f.TaxiToParking) { f.Phase = FlightPhase.Servicing; ReleaseRunway(id, f); }
                    else f.Phase = FlightPhase.RunwayTakeoff;
                }
                motion.Moving = true; continue;
            }
            if (f.Phase == FlightPhase.RunwayTakeoff)
            {
                var provider = _entityHandles[_indices[f.Base]]; var end = BasePoint(provider, TypeOf(provider).Airbase!.RunwayEnd!.Value);
                var liftOff = end with { Elevation = end.Elevation + Math.Min(768, definition.CruiseAltitude) };
                if (PreciseFlightMove(actor, liftOff, definition.Speed, synchronize: true))
                {
                    f.Phase = FlightPhase.Flying;
                    f.Speed = definition.MinimumSpeed;
                    ReleaseAirAssignment(id, f);
                }
                motion.Moving = true; continue;
            }
            if (f.Phase == FlightPhase.TakingOff)
            {
                ref var position = ref actor.Get<SpatialState>(); int height = FlightCruiseAt(position.Position, TypeOf(actor));
                position.Position = position.Position with { Elevation = AirMovement.Approach(position.Position.Elevation, height, definition.VerticalSpeed) };
                if (position.Position.Elevation == height) { f.Phase = FlightPhase.Flying; if (!f.ReturnRequested) ReleaseAirAssignment(id, f); }
                motion.Moving = true; continue;
            }
            if (f.Phase == FlightPhase.CargoTransfer)
            {
                f.Speed = 0;
                motion.Moving = false;
                continue;
            }
            if (f.ReturnRequested || f.LandRequested)
            {
                if (definition.NeedsRunway && f.ReturnRequested)
                {
                    UpdateRunwayReturn(actor, id, f, definition);
                    motion.Moving = true; continue;
                }
                if (DistanceSquared(actor.Get<SpatialState>().Position, f.LandingPoint) > 0)
                { f.Phase = FlightPhase.Approaching; FlyAircraft(actor, f.LandingPoint, true); motion.Moving = true; continue; }
                f.Phase = FlightPhase.Landing;
                var current = actor.Get<SpatialState>().Position;
                var next = current with { Elevation = AirMovement.Approach(current.Elevation, f.LandingPoint.Elevation, definition.VerticalSpeed) };
                if (LandingClear(actor, current, next, f.Base)) actor.Get<SpatialState>().Position = next;
                else
                {
                    int waitHeight = GroundHeight(current) + 512;
                    if (FlightRelief.HasRelief)
                        waitHeight = Math.Max(waitHeight, FlightRelief.Peak(current, current, TypeOf(actor).Body) + definition.HalfHeight);
                    actor.Get<SpatialState>().Position = current with { Elevation = AirMovement.Approach(current.Elevation, waitHeight, definition.VerticalSpeed) };
                    f.Phase = FlightPhase.Approaching;
                }
                if (actor.Get<SpatialState>().Position == f.LandingPoint)
                {
                    f.Speed = 0; f.LandRequested = false; motion.Moving = false;
                    f.Phase = f.ReturnRequested ? FlightPhase.Servicing : FlightPhase.Landed;
                    if (!f.ReturnRequested && orders.ActiveOrder.Kind != UnitActionKind.UnloadAt) orders.HasOrder = false;
                }
                continue;
            }
            if (!UpdateAirWork(actor)) FlyAircraft(actor, motion.Target, go);
        }
        RebuildMotionIndex();
    }

    private void ReleaseRunway(EntityId id, FlightState f)
    {
        if (_runways.GetValueOrDefault(f.Base) == id) _runways.Remove(f.Base);
        f.RunwayReserved = false;
    }

    private void UpdateRunwayReturn(Entity actor, EntityId id, FlightState f, FlightDefinition flight)
    {
        var provider = _entityHandles[_indices[f.Base]];
        var airbase = TypeOf(provider).Airbase!;
        var start = BasePoint(provider, airbase.RunwayStart!.Value);
        var end = BasePoint(provider, airbase.RunwayEnd!.Value);
        if (airbase.ReverseLanding) (start, end) = (end, start);
        if (f.Phase == FlightPhase.RunwayLanding)
        {
            if (PreciseFlightMove(actor, end, flight.Speed, synchronize: true))
            {
                f.Phase = FlightPhase.Taxiing;
                f.TaxiToParking = true;
            }
            return;
        }

        if (_runways.TryGetValue(f.Base, out var occupant) && occupant != id)
        {
            FlyAircraft(actor, start, false);
            return;
        }

        var p = actor.Get<SpatialState>().Position;
        var entry = AirMovement.RunwayEntry(start, end, TypeOf(actor).Body, flight.Motion, Width, Depth);
        entry = entry with { Elevation = !FlightRelief.HasRelief
            ? AirMovement.Approach(p.Elevation, start.Elevation + flight.CruiseAltitude, flight.VerticalSpeed)
            : FlightCruiseAt(entry, TypeOf(actor)) };
        f.Phase = FlightPhase.Approaching;
        if (!PreciseFlightMove(actor, entry, flight.Speed, followRelief: true) || !ReserveRunway(id, f)) return;
        f.Phase = FlightPhase.RunwayLanding;
    }

    private bool PreciseFlightMove(Entity actor, WorldPosition target, int speed, bool synchronize = false, bool followRelief = false,
        int? verticalSpeed = null)
    {
        var p = actor.Get<SpatialState>().Position; var f = actor.Get<FlightState>();
        int vertical = verticalSpeed ?? TypeOf(actor).Flight!.VerticalSpeed;
        var next = AirMovement.PreciseStep(p, target, speed, vertical, synchronize);
        if (followRelief && FlightRelief.HasRelief) next = FollowFlightRelief(p, next, TypeOf(actor));
        if (!LandingClear(actor, p, next, f.Base)) return false;
        if (p.X != next.X || p.Y != next.Y) FaceFlight(actor, f, AirMovement.Heading(target.X - p.X, target.Y - p.Y));
        actor.Get<SpatialState>().Position = next;
        return next == target;
    }

    private static void FaceFlight(Entity actor, FlightState f, int heading)
    {
        f.Heading = heading;
        actor.Get<PresentationState>().BodyFacing = AirMovement.Direction(heading);
    }

    private bool LandingClear(Entity actor, WorldPosition from, WorldPosition to, EntityId provider)
    {
        var type = TypeOf(actor);
        if (FlightRelief.HasRelief && Math.Min(from.Elevation, to.Elevation) < FlightRelief.Peak(from, to, type.Body))
            return false;
        if (Math.Min(from.Elevation, to.Elevation) > GroundHeight(to) + 512) return true;
        var id = actor.Get<EntityIdentity>().Id;
        if (provider.Value == 0 && _navigation is not null && !TerrainGeometry.CanStop(_navigation.Grid, to, type.Body, type.Locomotor)) return false;
        (_combatIndex ?? _motion)?.Query(from, to, Math.Max(type.Body.HalfWidth, type.Body.HalfHeight), _flightCandidates);
        foreach (var otherId in _flightCandidates)
        {
            if (otherId == id || otherId == provider || !_indices.TryGetValue(otherId, out int index)) continue;
            var other = _entityHandles[index]; if (!GroundContact(other)) continue;
            var otherType = TypeOf(other); var position = other.Get<SpatialState>();
            if (otherType.Footprint is { } footprint)
            {
                foreach (var cell in footprint.Cells)
                    if (BodyGeometry.SweptBox(from, to, footprint.Bounds(cell, position.Position), type.Body)) return false;
            }
            else if (BodyGeometry.Overlap(from, to, type.Body, position.Previous, position.Position, otherType.Body)) return false;
        }
        return _construction?.SiteMovementClear(from, to, type.Body) != false;
    }

    private void FlyAircraft(Entity actor, WorldPosition target, bool go, int? boardingAltitude = null)
    {
        var type = TypeOf(actor); var definition = type.Flight!; var f = actor.Get<FlightState>();
        var p = actor.Get<SpatialState>().Position;
        ref var motion = ref actor.Get<MotionState>(); var orders = actor.Get<OrderState>();
        bool forward = definition.Mode == FlightMode.ForwardFlight;
        WorldPosition? strike = null;
        if (forward && !f.ReturnRequested && !f.LandRequested &&
            orders.CombatTarget.Value != 0 && TryGetEntity(orders.CombatTarget, out var enemy))
        {
            var ep = enemy.Get<SpatialState>().Position;
            if (definition.AttackAltitude.HasValue && !Airborne(enemy)) strike = ep;
            target = AirMovement.AttackPassTarget(p, ep, f.Heading, ref f.ExitPoint);
            go = true;
        }
        else if (forward && !f.ReturnRequested && !f.LandRequested && orders.HasOrder &&
            orders.ActiveOrder.Kind == UnitActionKind.AttackContact &&
            TryGetContact(actor.Get<OwnershipState>().Owner, orders.ActiveOrder.ContactId, out var contact))
        {
            strike = contact.Position;
            target = AirMovement.AttackPassTarget(p, contact.Position, f.Heading, ref f.ExitPoint);
            go = true;
        }
        else if (definition.AttackAltitude.HasValue && !f.ReturnRequested && !f.LandRequested &&
            orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.ForceFire)
            strike = orders.ActiveOrder.Position;
        WorldPosition? aim = !forward && !go && orders.CombatTarget.Value != 0 && TryGetEntity(orders.CombatTarget, out var aimed)
            ? aimed.Get<SpatialState>().Position : null;
        var separation = AirSeparation(actor);
        var flight = definition.Motion;
        // Move the set point, not the pose. Relief avoidance may temporarily lift the aircraft
        // without reversing a mode change or cancelling the current horizontal order.
        if (type.AltitudeSpan > 0)
        {
            f.Descent = AirMovement.Approach(f.Descent, f.LowerFlight ? type.AltitudeSpan : 0, flight.VerticalSpeed);
            flight = flight with { CruiseAltitude = flight.CruiseAltitude - f.Descent };
        }
        // Change only the requested clearance. Relief following still controls the actual descent and pull-up.
        if (definition.AttackAltitude is int dive && strike is { } point && f.ExitPoint == default &&
            FlightFiringArc(actor, point))
        {
            long distance = DistanceSquared(p, point);
            int range = _stances.CombatRange(_indices[actor.Get<EntityIdentity>().Id]);
            if (distance > 1536L * 1536 && distance <= (long)range * range)
                flight = flight with { CruiseAltitude = dive };
        }
        if (boardingAltitude is { } altitude)
        {
            separation = default;
            flight = flight with { CruiseAltitude = altitude };
        }
        else if (_escortSorties.TryGetValue(actor.Get<EntityIdentity>().Id, out var sortie) && sortie.Phase == SortiePhase.Reloading)
            flight = flight with { CruiseAltitude = EscortReloadAltitude };
        if (OrderTraits.IsAmbushDrone(type) && !f.ReturnRequested && !f.LandRequested &&
            !(orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.HoldPosition))
        {
            bool hasTarget = TryGetEntity(orders.CombatTarget, out var victim);
            var link = _droneControllers.GetValueOrDefault(actor.Get<EntityIdentity>().Id);
            WorldPosition impact = hasTarget ? TargetContact(_indices[orders.CombatTarget], p) : default;
            if ((hasTarget || link.Controller != default &&
                TryEscortContact(_indices[actor.Get<EntityIdentity>().Id], link.Controller, type.Weapon!, out impact)) &&
                DistanceSquared(p, impact) <= 4096L * 4096)
            {
                target = impact;
                aim = impact;
                go = DistanceSquared(p, impact) != 0;
                separation = default;
                int clearance = hasTarget && !Airborne(victim) ? 0 : impact.Elevation - GroundHeight(impact);
                flight = flight with
                {
                    Speed = flight.Speed * 2,
                    Acceleration = Math.Max(flight.Acceleration * 2, flight.Speed / 2),
                    VerticalSpeed = flight.VerticalSpeed * 2,
                    LookaheadRadius = 0,
                    CruiseAltitude = Math.Max(FlightGroundContactHeight + 64, clearance)
                };
            }
        }
        var next = AirMovement.Step(p, target, go, aim, flight, type.Body, Width, Depth,
            separation, ref f.Heading, ref f.Speed);
        next = FlightRelief.Follow(p, next, type.Body, flight, FlightGroundContactHeight);
        actor.Get<SpatialState>().Position = next;
        motion.Moving = go && !AirMovement.Reached(p, next, target, forward, f.Speed);
        f.Phase = go ? FlightPhase.Flying : forward ? FlightPhase.Loitering : FlightPhase.Hovering;
        actor.Get<PresentationState>().BodyFacing = AirMovement.Direction(f.Heading);
    }

    private FacingDirection AirSeparation(Entity actor)
    {
        var f = actor.Get<FlightState>();
        if (f.ReturnRequested || f.LandRequested || f.WorkingTick == Tick) return default;
        return AirMovement.Separation(_airIndex!, actor.Get<SpatialState>().Previous, actor.Get<EntityIdentity>().Id, _flightCandidates);
    }

    private void AdvanceAirService()
    {
        foreach (var id in FlightOrder())
        {
            var actor = _entityHandles[_indices[id]]; var f = actor.Get<FlightState>();
            if (f.Phase != FlightPhase.Servicing || InTransit(id) || !TryGetEntity(f.Base, out var provider) || !CompatibleAirbase(actor, provider)) continue;
            if ((ReadConditions(TypeOf(provider), provider.Get<OwnershipState>().Owner) & GameplayConditions.LowPower) != 0) continue;
            var definition = TypeOf(actor).Flight!; var service = TypeOf(provider).Airbase!;
            bool ready = ReloadAtStation(actor, service.ReloadTicks);
            ref var health = ref actor.Get<HealthState>();
            int before = health.Current; health.Current = Math.Min(TypeOf(actor).MaxHealth, health.Current + service.RepairPerTick);
            if (health.Current != before)
            {
                if (TypeOf(provider).Veterancy is { } veterancy)
                    provider.Get<ExperienceState>().Earn(veterancy, ExperienceSource.Healing, health.Current - before);
                EmitEvent(new(Tick, WorldEventKind.Repaired, id, actor.Get<SpatialState>().Position, actor.Get<EntityIdentity>().Type, Amount: health.Current - before));
            }
            if (ready && (service.RepairPerTick == 0 || health.Current == TypeOf(actor).MaxHealth))
            {
                f.ReturnRequested = false; f.Phase = FlightPhase.Landed; f.ExitPoint = default;
                ref var orders = ref actor.Get<OrderState>();
                bool explicitReturn = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.ReturnToBase;
                var destination = f.ServiceResume;
                f.ServiceResume = null;
                if (explicitReturn && definition.Mode == FlightMode.Hover && destination is null)
                {
                    var center = provider.Get<SpatialState>().Position;
                    int offset = (TypeOf(provider).Footprint?.HalfWidth ?? TypeOf(provider).Body.HalfWidth) + 768;
                    int x = center.X + offset < Width - TypeOf(actor).Body.HalfWidth ? center.X + offset : center.X - offset;
                    destination = center with { X = x };
                }
                if (destination is { } resume)
                {
                    if (orders.HasOrder && !explicitReturn && orders.ActiveOrder.Kind != UnitActionKind.Move)
                        orders.SuspendedOrder = orders.ActiveOrder;
                    SetTarget(_indices[id], resume);
                    orders.ActiveOrder = new(UnitActionKind.Move, resume);
                    orders.HasOrder = true;
                    orders.CombatTarget = default;
                    orders.OrderPhase = OrderPhase.Moving;
                    f.Phase = definition.Mode == FlightMode.Hover ? FlightPhase.TakingOff : FlightPhase.Landed;
                    actor.Get<MotionState>().Moving = true;
                }
                else
                {
                    if (explicitReturn) orders.HasOrder = false;
                    actor.Get<MotionState>().Moving = false;
                }
            }
        }
    }
}
