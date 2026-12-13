using Frent;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private sealed class EscortState(int count)
    {
        public readonly EntityId[] Drones = new EntityId[count];
        public long[]? Replacements;
        public int NextSlot;
    }

    private readonly SortedDictionary<uint, EscortState> _escorts = new();
    private readonly Dictionary<EntityId, (EntityId Controller, int Slot)> _droneControllers = new();
    private readonly SortedSet<uint> _lostEscortControllers = [];
    private readonly SortedSet<(long Due, uint Controller, int Slot)> _escortReplacements = [];
    private readonly Dictionary<string, int> _escortTypes = new(StringComparer.Ordinal);
    private bool _escortsNeedDeployment;

    private DroneEscortDefinition? EscortProfile(Entity controller) => TypeOf(controller).EscortFor(CompletedUpgrade(controller));

    private void CompileEscortTypes()
    {
        foreach (var controller in _types)
        foreach (var escort in controller.Upgrades.Select(u => u.DroneEscort).Prepend(controller.DroneEscort).OfType<DroneEscortDefinition>())
        {
            int drone = Array.FindIndex(_types, type => type.Id == escort.Unit);
            if (drone < 0 || !escort.CanUse(_types[drone]))
                throw new ArgumentException($"{controller.Id} requires an escort matching {escort.Role}.");
            _escortTypes.TryAdd(escort.Unit, drone);
        }
    }

    private Entity EscortOrderSource(Entity controller) =>
        _transport?.CarrierOf(controller) is { Value: > 0 } carrier ? _entityHandles[_indices[carrier]] : controller;

    private WorldPosition EscortPosition(Entity controller) => EscortOrderSource(controller).Get<SpatialState>().Position;

    private void UpdateTransitEscorts(Entity traveller, bool arrived)
    {
        if (_escorts.Count == 0) return;
        Update(traveller);
        if (_transport is { } transport)
            foreach (var passenger in transport.Passengers(traveller))
                Update(_entityHandles[_indices[passenger]]);

        void Update(Entity controller)
        {
            if (!_escorts.TryGetValue(controller.Get<EntityIdentity>().Id.Value, out var escorts)) return;
            for (int slot = 0; slot < escorts.Drones.Length; slot++)
            {
                var id = escorts.Drones[slot];
                if (id == default || IsDockedDrone(id)) continue;
                int index = _indices[id];
                var drone = _entityHandles[index];
                var flight = drone.Get<FlightState>();
                ref var spatial = ref drone.Get<SpatialState>();
                if (arrived)
                {
                    var type = TypeOf(drone);
                    var point = EscortPatrolPoint(controller, type, slot);
                    spatial = new(point with { Elevation = FlightCruiseAt(point, type) });
                    flight.Phase = Airborne(drone) ? FlightPhase.Flying : FlightPhase.Landed;
                    _motionIndexDirty = true;
                }
                else spatial.Previous = spatial.Position;
                flight.Speed = 0;
                flight.MovementRequested = false;
                Halt(index);
                ClearAutomaticAim(index);
                ref var orders = ref drone.Get<OrderState>();
                orders.CombatTarget = default;
                orders.DefenseOrigin = orders.LastAnchor = null;
                if (_escortSorties.TryGetValue(id, out var sortie) && sortie.Phase != SortiePhase.Ready)
                {
                    sortie.Phase = SortiePhase.Returning;
                    sortie.ReadyTick = 0;
                    sortie.Exit = default;
                }
            }
        }
    }

    private void DeployEscorts()
    {
        while (_escortReplacements.Count != 0 && _escortReplacements.Min.Due <= Tick)
        {
            StepCancellation.ThrowIfCancellationRequested();
            var entry = _escortReplacements.Min;
            _escortReplacements.Remove(entry);
            var state = _escorts[entry.Controller];
            state.Replacements![entry.Slot] = 0;
            var controller = _entityHandles[_indices[new(entry.Controller)]];
            if (!TryDeployEscort(controller, state, entry.Slot))
                ScheduleEscortReplacement(entry.Controller, state, entry.Slot, Tick + 1);
        }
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
            if (!EscortActive(controller)) { _escortsNeedDeployment = true; continue; }
            while (state.NextSlot < state.Drones.Length)
            {
                if (!TryDeployEscort(controller, state, state.NextSlot)) break;
                state.NextSlot++;
            }
            _escortsNeedDeployment |= state.NextSlot < state.Drones.Length;
        }
    }

    private bool TryDeployEscort(Entity controller, EscortState state, int slot)
    {
        uint owner = controller.Get<OwnershipState>().Owner;
        if (owner == 0 || !EscortActive(controller)) return false;
        var identity = controller.Get<EntityIdentity>();
        var profile = EscortProfile(controller)!;
        bool onboard = profile.Deployment != DroneDeployment.Airborne;
        int type = _escortTypes[profile.Unit];
        var droneType = _types[type];
        if (Width < 2 * droneType.Body.HalfWidth || Depth < 2 * droneType.Body.HalfHeight) return false;
        InitializeFlightTerrain();
        var point = onboard ? EscortPosition(controller) : EscortPatrolPoint(controller, droneType, slot);
        if (!onboard)
        {
            point = point with { Elevation = FlightCruiseAt(point, droneType) };
            if (!FlightPlacementAllowed(droneType, point, owner)) return false;
        }
        var drone = Spawn(type, point, owner);
        state.Drones[slot] = drone;
        _droneControllers.Add(drone, (identity.Id, slot));
        if (profile.ReloadTicks != 0) _escortSorties.Add(drone, new());
        if (onboard)
        {
            int index = _indices[drone];
            DockDrone(index, _entityHandles[index], point, profile.ReloadTicks);
        }
        EmitEvent(new(Tick, WorldEventKind.Spawned, drone, point, type, Owner: owner));
        return true;
    }

    private void ScheduleEscortReplacement(uint controller, EscortState state, int slot, long due)
    {
        state.Replacements ??= new long[state.Drones.Length];
        state.Replacements[slot] = due;
        _escortReplacements.Add((due, controller, slot));
    }

    private WorldPosition ClampEscortPoint(WorldPosition point, UnitDefinition drone) => new(
        Math.Clamp(point.X, drone.Body.HalfWidth, Width - drone.Body.HalfWidth),
        Math.Clamp(point.Y, drone.Body.HalfHeight, Depth - drone.Body.HalfHeight), point.Elevation);

    private WorldPosition EscortPatrolPoint(Entity controller, UnitDefinition drone, int slot)
    {
        const int steps = 8, hold = 10, travel = 26, legTicks = hold + travel;
        long phase = Tick + slot * (steps * legTicks / 3);
        int heading = (int)(phase / legTicks % steps) * (1024 / steps);
        int t = Math.Max(0, (int)(phase % legTicks) - hold);
        int blended = t * t * (3 * travel - 2 * t);
        var a = AirMovement.Direction(heading);
        var b = AirMovement.Direction(heading + 1024 / steps);
        int radius = Math.Min(1792, EscortProfile(controller)!.Radius / 2);
        long scale = travel * travel * travel;
        var center = EscortPosition(controller);
        return ClampEscortPoint(center with
        {
            X = center.X + (int)((a.X * scale + (b.X - (long)a.X) * blended) * radius / (65536 * scale)),
            Y = center.Y + (int)((a.Y * scale + (b.Y - (long)a.Y) * blended) * radius / (65536 * scale))
        }, drone);
    }

    private void RemoveEscortLinks(EntityId id, bool wreck, bool removingController = true)
    {
        _patrollingDroneCarriers.Remove(id.Value);
        DetachEscort(id);
        _escortSorties.Remove(id);
        if (!_escorts.TryGetValue(id.Value, out var state)) return;
        foreach (var drone in state.Drones)
            if (drone != default) DestroyIndex(_indices[drone], wreck);
        if (state.Replacements is { } replacements)
        {
            for (int slot = 0; slot < replacements.Length; slot++)
                if (replacements[slot] != 0) _escortReplacements.Remove((replacements[slot], id.Value, slot));
            state.Replacements = null;
        }
        if (removingController) _escorts.Remove(id.Value);
        else
        {
            state.NextSlot = state.Drones.Length;
            var controller = _entityHandles[_indices[id]];
            if (controller.Get<OwnershipState>().Owner != 0 && EscortProfile(controller)!.RespawnTicks is > 0 and var ticks)
                for (int slot = 0; slot < state.Drones.Length; slot++)
                    ScheduleEscortReplacement(id.Value, state, slot, Tick + ticks);
        }
    }

    private bool EscortActive(Entity controller)
    {
        if (_lostEscortControllers.Contains(controller.Get<EntityIdentity>().Id.Value) || IsConstructing(controller)) return false;
        var source = EscortOrderSource(controller);
        return IsOnMap(source) && (source == controller ||
            _transport!.AllowsPassengerFire(source) && DesignationMount(controller) is not null && !IsConstructing(source) &&
            AreAllied(source.Get<OwnershipState>().Owner, controller.Get<OwnershipState>().Owner));
    }

    private static bool IsAmbushDrone(UnitDefinition type) => type.Weapon?.ConsumesSource == true && type.GuardRadius is > 0 &&
        type.Flight is { Mode: FlightMode.Hover };

    private void DetachEscort(EntityId id)
    {
        if (!_droneControllers.Remove(id, out var link)) return;
        _dockedDrones.Remove(id);
        var state = _escorts[link.Controller.Value];
        state.Drones[link.Slot] = default;
        var controller = _entityHandles[_indices[link.Controller]];
        if (controller.Get<OwnershipState>().Owner != 0 && EscortProfile(controller)!.RespawnTicks is > 0 and var ticks)
            ScheduleEscortReplacement(link.Controller.Value, state, link.Slot, Tick + ticks);
    }

    private bool InEscortRadius(Entity controller, WorldPosition point)
    {
        long radius = EscortProfile(controller)!.Radius;
        return DistanceSquared(EscortPosition(controller), point) <= radius * radius;
    }

    private int DesignationRange(Entity controller, int range) => Math.Min(range, EscortProfile(controller)!.Radius);

    private int OrderDesignationRange(int index, WeaponDefinition designator, EntityId target = default, bool explicitOrder = true)
    {
        var source = _entityHandles[index];
        int range = DesignationRangeFor(index, source, designator, target, explicitOrder: explicitOrder);
        if (_transport is { } transport)
            foreach (var passenger in transport.FiringPassengers(source))
                range = Math.Max(range, DesignationRangeFor(index, _entityHandles[_indices[passenger]], designator, target, explicitOrder: explicitOrder));
        return range;
    }

    private int DesignationRangeFor(int index, Entity controller, WeaponDefinition designator,
        EntityId target = default, ContactKnowledge? contact = null, bool explicitOrder = true)
    {
        if (EscortDesignationWeapon(controller) is not { } payload || DesignationMount(controller) != designator ||
            target != default && !ValidTarget(index, target, payload, out _, explicitOrder: explicitOrder) ||
            contact is { } mark && !CanDesignateContact(payload, mark)) return 0;
        return DesignationRange(controller, designator.Range);
    }

    private static readonly TargetCategories DroneAirTarget = new(["air"]);

    private static bool CanDesignateContact(WeaponDefinition payload, ContactKnowledge mark) =>
        mark.Class != ContactClass.Munition && payload.CanAttackContact(mark.Level) &&
        (mark.Class != ContactClass.Aircraft || payload.CanTarget(DroneAirTarget));

    private WeaponDefinition? EscortDesignationWeapon(Entity controller, bool requireDeployed = false)
    {
        var identity = controller.Get<EntityIdentity>();
        if (!_escorts.TryGetValue(identity.Id.Value, out var escorts) ||
            EscortProfile(controller) is not { Role: DroneEscortRole.Combat } profile || !EscortActive(controller)) return null;
        if ((requireDeployed || escorts.NextSlot == escorts.Drones.Length) && !Array.Exists(escorts.Drones, id => id != default)) return null;
        return _types[_escortTypes[profile.Unit]].Weapon;
    }

    private WeaponDefinition? DesignationMount(Entity controller)
    {
        var type = TypeOf(controller);
        int enabled = ActiveMounts(controller);
        bool stored = EscortOrderSource(controller) != controller;
        for (int i = 0; i < type.Weapons.Count; i++)
            if ((enabled & (1 << i)) != 0 && (!stored || type.Weapons[i].FireFromTransport) &&
                type.Weapons[i].Weapon.Effect == WeaponEffect.Designate) return type.Weapons[i].Weapon;
        return null;
    }

    private bool EscortOrderAllowed(int index, UnitOrder order)
    {
        var drone = _entityHandles[index];
        if (!_droneControllers.TryGetValue(drone.Get<EntityIdentity>().Id, out var link)) return true;
        var controller = _entityHandles[_indices[link.Controller]];
        if (EscortProfile(controller)!.Role != DroneEscortRole.Combat) return false;
        if (order.Kind == UnitActionKind.ReturnToBase)
            return TypeOf(drone).Flight!.ServiceType == "rotorcraft" &&
                TryGetEntity(order.Target, out var ship) && TypeOf(ship).Movable && CompatibleAirbase(drone, ship);
        if (!EscortActive(controller) || !InEscortRadius(controller, drone.Get<SpatialState>().Position)) return false;
        if (_escortSorties.TryGetValue(drone.Get<EntityIdentity>().Id, out var sortie) &&
            (drone.Get<FlightState>().Ammo == 0 || sortie.Phase is SortiePhase.Returning or SortiePhase.Reloading)) return false;
        return EscortOrderInRange(index, controller, order);
    }

    private static bool IsEscortRoute(UnitActionKind kind) =>
        kind is UnitActionKind.AttackMove or UnitActionKind.Defend or UnitActionKind.Follow or UnitActionKind.Patrol;

    private bool EscortOrderInRange(int index, Entity controller, UnitOrder order)
    {
        return order.Kind switch
        {
            UnitActionKind.Move or UnitActionKind.AttackMove => InEscortRadius(controller, order.Position),
            UnitActionKind.Patrol => InEscortRadius(controller, order.Position) &&
                (order.PatrolRoute?.All(point => InEscortRadius(controller, point)) ?? true),
            UnitActionKind.Land => IsAmbushDrone(TypeOf(_entityHandles[index])) && InEscortRadius(controller, order.Position),
            UnitActionKind.Defend when order.Target == default => InEscortRadius(controller, order.Position),
            UnitActionKind.Attack or UnitActionKind.Defend or UnitActionKind.Follow =>
                CanTrackAnchor(index, order.Target, out int target) && InEscortRadius(controller, _entityHandles[target].Get<SpatialState>().Position),
            UnitActionKind.Stop or UnitActionKind.HoldPosition => true,
            _ => false
        };
    }

    private void UpdateEscortRouteOrder(int index, WeaponDefinition? weapon)
    {
        var drone = _entityHandles[index];
        ref var orders = ref drone.Get<OrderState>();
        if (orders.ActiveOrder.Kind == UnitActionKind.Patrol) { UpdatePatrolOrder(index); return; }
        if (orders.ActiveOrder.Kind is UnitActionKind.Defend or UnitActionKind.Follow) { UpdateAnchorOrder(index, weapon); return; }

        var position = drone.Get<SpatialState>().Position;
        bool pursue = _stances[orders.Stance].CanPursue;
        int victim = -1;
        if (weapon is not null && _stances[orders.Stance].Automatic)
        {
            int range = RouteGuardRadius(index, weapon);
            if (!ValidTarget(index, orders.CombatTarget, weapon, out victim) || !AllowsAutomaticTarget(index, victim, weapon) ||
                !(pursue ? WithinAnchor(victim, orders.DefenseOrigin ?? position, range) :
                    InWeaponRange(index, victim, weapon.Range, weapon)))
            {
                victim = orders.OrderStarted == Tick || (Tick + drone.Get<EntityIdentity>().Id.Value) % 4 == 0
                    ? AcquireWeaponTarget(index, weapon, range, guard: pursue, automatic: true) : -1;
                orders.DefenseOrigin = victim >= 0 && _stances[orders.Stance].Anchored ? position : null;
            }
        }
        if (victim >= 0)
        {
            orders.CombatTarget = _entityHandles[victim].Get<EntityIdentity>().Id;
            EngageAutomatic(index, victim, weapon!, pursue, keepMoving: !pursue);
            return;
        }
        if (orders.CombatTarget != default) ClearAutomaticAim(index);
        orders.CombatTarget = default;
        if (DistanceSquared(position, orders.ActiveOrder.Position) == 0)
        {
            orders.HasOrder = false;
            Halt(index);
            orders.OrderPhase = OrderPhase.Idle;
        }
        else ResumeAttackMove(index);
    }

    private bool CanEscortAttack(Entity controller, EntityId target)
    {
        if (!_escorts.TryGetValue(controller.Get<EntityIdentity>().Id.Value, out var state) || !EscortActive(controller) ||
            !_indices.TryGetValue(target, out int victim) || !InEscortRadius(controller, _entityHandles[victim].Get<SpatialState>().Position)) return false;
        foreach (var drone in state.Drones)
            if (drone != default && TypeOf(_entityHandles[_indices[drone]]).Weapon is { } weapon &&
                ValidTarget(_indices[drone], target, weapon, out _, explicitOrder: true))
                return true;
        return false;
    }

    private EntityId EscortAttackTarget(Entity controller, int drone, WeaponDefinition weapon, out int victim)
    {
        var orders = EscortOrderSource(controller).Get<OrderState>();
        var target = !orders.HasOrder ? default : orders.ActiveOrder.Kind switch
        {
            UnitActionKind.Attack => orders.ActiveOrder.Target,
            UnitActionKind.AttackMove when DesignationMount(controller) is not null => orders.CombatTarget,
            _ => default
        };
        if (ValidTarget(drone, target, weapon, out victim, explicitOrder: orders.ActiveOrder.Kind == UnitActionKind.Attack) &&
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
        if (type.Flight!.Mode == FlightMode.ForwardFlight)
        {
            UpdateScoutOrbit(index, controller, type);
            return;
        }
        var position = drone.Get<SpatialState>().Position;
        var goal = EscortPatrolPoint(controller, type, slot);
        if (EscortProfile(controller)!.Role != DroneEscortRole.Combat)
        {
            if (!orders.HasOrder && (!drone.Has<TruckState>() || !drone.Get<TruckState>().Automatic)) MoveEscort(index, goal, false);
            return;
        }
        if (_escortSorties.TryGetValue(drone.Get<EntityIdentity>().Id, out var sortie))
        {
            UpdateEscortSortie(index, controller, type, sortie, goal);
            return;
        }
        var weapon = type.Weapon!;
        if (!InEscortRadius(controller, position) || !orders.HasOrder && orders.OrderPhase == OrderPhase.Approaching &&
            DistanceSquared(position, goal) > 512L * 512)
        {
            orders.HasOrder = false;
            orders.PendingOrders?.Clear();
            orders.CombatTarget = default;
            MoveEscort(index, goal, false);
            orders.OrderPhase = OrderPhase.Approaching;
            return;
        }

        if (orders.HasOrder && IsEscortRoute(orders.ActiveOrder.Kind) && !EscortOrderInRange(index, controller, orders.ActiveOrder))
            orders.PendingOrders?.Clear();
        if (orders.HasOrder && (!EscortOrderInRange(index, controller, orders.ActiveOrder) ||
            orders.ActiveOrder.Kind == UnitActionKind.Attack && !ValidTarget(index, orders.ActiveOrder.Target, weapon, out _, explicitOrder: true) ||
            orders.ActiveOrder.Kind == UnitActionKind.Move && orders.PendingOrders is { Count: > 0 } &&
                DistanceSquared(position, orders.ActiveOrder.Position) == 0)) orders.HasOrder = false;
        while (!orders.HasOrder && orders.PendingOrders is { Count: > 0 }) StartOrder(index, orders.PendingOrders.Dequeue());
        if (orders.HasOrder && IsEscortRoute(orders.ActiveOrder.Kind))
        {
            UpdateEscortRouteOrder(index, weapon);
            return;
        }
        if (TryEscortContact(index, controllerId, weapon, out var mark))
        {
            orders.CombatTarget = default;
            MoveEscort(index, ContactInRange(index, mark, weapon, out _) ? position : mark, true);
            return;
        }
        var controllerOrders = EscortOrderSource(controller).Get<OrderState>();
        bool manualMove = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Move;
        bool kamikaze = IsAmbushDrone(type);
        var ambushPoint = manualMove && kamikaze ? orders.ActiveOrder.Position : (WorldPosition?)null;
        bool holding = manualMove && !kamikaze || (orders.HasOrder ? orders.ActiveOrder.Kind == UnitActionKind.HoldPosition :
            !kamikaze && controllerOrders.HasOrder && controllerOrders.ActiveOrder.Kind == UnitActionKind.HoldPosition);
        int victim = -1;
        bool explicitTarget = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Attack
            ? ValidTarget(index, orders.ActiveOrder.Target, weapon, out victim, explicitOrder: true)
            : !holding && EscortAttackTarget(controller, index, weapon, out victim) != default;
        if (!explicitTarget)
        {
            var guardCenter = ambushPoint ?? (kamikaze ? position : (WorldPosition?)null);
            bool pursue = !holding && _stances[orders.Stance].CanPursue;
            int range = Math.Min(EscortProfile(controller)!.Radius, type.GuardRadius ?? weapon.AcquireRange);
            if (holding) range = EscortProfile(controller)!.Radius;
            if (!ValidTarget(index, orders.CombatTarget, weapon, out victim) ||
                !AllowsAutomaticTarget(index, victim, weapon) ||
                DistanceSquared(guardCenter ?? EscortPosition(controller), _entityHandles[victim].Get<SpatialState>().Position) > (long)range * range ||
                !InEscortRadius(controller, _entityHandles[victim].Get<SpatialState>().Position) ||
                !pursue && !InWeaponRange(index, victim, weapon.Range, weapon))
                victim = (Tick + drone.Get<EntityIdentity>().Id.Value) % 4 == 0
                    ? AcquireWeaponTarget(index, weapon, range, guard: pursue, escort: controllerId, guardCenter: guardCenter, automatic: true) : -1;
        }

        orders.CombatTarget = victim < 0 ? default : _entityHandles[victim].Get<EntityIdentity>().Id;
        if (victim >= 0 && !holding)
            goal = InWeaponRange(index, victim, weapon.Range, weapon) ? position : AimPoint(index, victim);
        else if (holding) goal = manualMove ? orders.ActiveOrder.Position : position;
        else if (ambushPoint is { } location) goal = location;
        MoveEscort(index, goal, victim >= 0);
    }

    private void UpdateScoutOrbit(int index, Entity controller, UnitDefinition type)
    {
        var drone = _entityHandles[index];
        var position = drone.Get<SpatialState>().Position;
        ref var orders = ref drone.Get<OrderState>();
        var anchor = EscortPosition(controller);
        int leash = EscortProfile(controller)!.Radius;
        bool recall = !InEscortRadius(controller, position) || orders.HasOrder &&
            !EscortOrderInRange(index, controller, orders.ActiveOrder);
        if (recall)
        {
            orders.HasOrder = false;
            orders.PendingOrders?.Clear();
        }
        while (!orders.HasOrder && orders.PendingOrders is { Count: > 0 }) StartOrder(index, orders.PendingOrders.Dequeue());
        if (orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Patrol)
        {
            UpdatePatrolOrder(index);
            return;
        }
        bool manual = orders.HasOrder && orders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.HoldPosition or UnitActionKind.Defend or UnitActionKind.Follow;
        int radius = manual ? 960 : Math.Min(3328, leash / 2);
        var center = manual ? orders.ActiveOrder.Position : anchor;
        if (manual && orders.ActiveOrder.Target != default && TryGetEntity(orders.ActiveOrder.Target, out var ward))
            center = ward.Get<SpatialState>().Position;
        int reach = leash - radius - 128;
        if (DistanceSquared(center, anchor) > (long)reach * reach)
        {
            var offset = AirMovement.Direction(AirMovement.Heading((long)center.X - anchor.X, (long)center.Y - anchor.Y));
            center = anchor with { X = anchor.X + (int)((long)offset.X * reach / 65536), Y = anchor.Y + (int)((long)offset.Y * reach / 65536) };
        }
        int margin = radius + type.Flight!.Speed * 180 / type.Flight.TurnRate + 1024;
        if (Width >= 2 * margin && Depth >= 2 * margin)
        {
            var safe = new WorldPosition(Math.Clamp(center.X, margin, Width - margin), Math.Clamp(center.Y, margin, Depth - margin));
            if (DistanceSquared(safe, anchor) <= (long)reach * reach) center = safe;
        }
        int bearing = AirMovement.Heading((long)position.X - center.X, (long)position.Y - center.Y);
        var direction = AirMovement.Direction(bearing + 96);
        var goal = ClampEscortPoint(center with { X = center.X + direction.X * radius / 65536, Y = center.Y + direction.Y * radius / 65536 }, type);
        MoveEscort(index, recall ? anchor : goal, false);
        if (recall) orders.OrderPhase = OrderPhase.Approaching;
    }

    private void MoveEscort(int index, WorldPosition goal, bool engaging)
    {
        var drone = _entityHandles[index];
        if (DistanceSquared(drone.Get<SpatialState>().Position, goal) == 0) Halt(index);
        else SetTarget(index, goal);
        drone.Get<OrderState>().OrderPhase = drone.Get<MotionState>().Moving ? OrderPhase.Moving : engaging ? OrderPhase.Engaging : OrderPhase.Idle;
    }

    private int EscortWeaponTarget(int index, EntityId controllerId, WeaponDefinition weapon)
    {
        var drone = _entityHandles[index];
        var controller = _entityHandles[_indices[controllerId]];
        if (!EscortActive(controller) || !InEscortRadius(controller, drone.Get<SpatialState>().Position)) return -1;
        var ownOrder = drone.Get<OrderState>();
        var desired = ownOrder.CombatTarget;
        if (_escortSorties.TryGetValue(drone.Get<EntityIdentity>().Id, out var sortie) && sortie.Phase != SortiePhase.AttackPass) return -1;
        if (!ValidTarget(index, desired, weapon, out int victim, explicitOrder: true) || !InWeaponRange(index, victim, weapon.Range, weapon)) return -1;
        var target = _entityHandles[victim].Get<SpatialState>().Position;
        if (!InEscortRadius(controller, target)) return -1;
        var order = EscortOrderSource(controller).Get<OrderState>();
        long guard = TypeOf(drone).GuardRadius ?? weapon.AcquireRange;
        return sortie is not null || IsAmbushDrone(TypeOf(drone)) ||
            ownOrder.HasOrder && (IsEscortRoute(ownOrder.ActiveOrder.Kind) ||
                    ownOrder.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.HoldPosition ||
                    ownOrder.ActiveOrder.Kind == UnitActionKind.Attack && ownOrder.ActiveOrder.Target == desired) ||
            order.HasOrder && (order.ActiveOrder.Kind == UnitActionKind.HoldPosition ||
            order.ActiveOrder.Kind == UnitActionKind.AttackMove && order.CombatTarget == desired ||
            order.ActiveOrder.Kind == UnitActionKind.Attack && order.ActiveOrder.Target == desired) ||
            DistanceSquared(EscortPosition(controller), target) <= guard * guard ? victim : -1;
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
                    actor.Get<EntityIdentity>().Type != _escortTypes[EscortProfile(controller)!.Unit] ||
                    actor.Get<OwnershipState>().Owner != controller.Get<OwnershipState>().Owner || !_droneControllers.TryAdd(drone, (new(id), slot)))
                    throw new InvalidDataException("Invalid attached drone.");
                state.Drones[slot] = drone;
            }
        }
    }

    private void WriteEscortReplacements(BinaryWriter writer)
    {
        writer.Write(_escortReplacements.Count);
        foreach (var (due, controller, slot) in _escortReplacements)
        {
            writer.Write(due); writer.Write(controller); writer.Write(slot);
        }
    }

    private void RestoreEscortReplacements(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 1 || count > 3L * _escorts.Count) throw new InvalidDataException("Invalid drone replacement count.");
        (long, uint, int) previous = default;
        for (int i = 0; i < count; i++)
        {
            var entry = (Due: reader.ReadInt64(), Controller: reader.ReadUInt32(), Slot: reader.ReadInt32());
            if (entry.CompareTo(previous) <= 0 || entry.Due <= Tick ||
                !_escorts.TryGetValue(entry.Controller, out var state) || (uint)entry.Slot >= state.NextSlot ||
                state.Drones[entry.Slot] != default || (state.Replacements?[entry.Slot] ?? 0) != 0 ||
                !TryGetEntity(new(entry.Controller), out var controller) || controller.Get<OwnershipState>().Owner == 0 ||
                EscortProfile(controller)!.RespawnTicks is not (> 0 and var ticks) || entry.Due - Tick > ticks)
                throw new InvalidDataException("Invalid drone replacement.");
            ScheduleEscortReplacement(entry.Controller, state, entry.Slot, entry.Due);
            previous = entry;
        }
    }
}
