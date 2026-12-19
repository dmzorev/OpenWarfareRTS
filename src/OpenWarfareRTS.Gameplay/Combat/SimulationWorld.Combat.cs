using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Transport;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly record struct PendingDamage(long Total, DestructionHit? Largest = null);
    private readonly Dictionary<EntityId, PendingDamage> _damage = new();
    private readonly Dictionary<EntityId, long> _healing = new();
    private readonly List<EntityId> _dead = [], _affected = [], _disabledTransports = [];
    private readonly List<EntityId> _combatCandidates = [];
    private bool ValidTarget(int index, EntityId id, WeaponDefinition weapon, out int target, bool explicitOrder = false,
        bool allowRadar = false, bool forced = false)
    {
        target = -1;
        if (!explicitOrder && !forced && weapon.Effect != WeaponEffect.Repair && IsBridge(id)) return false;
        if (weapon.Effect == WeaponEffect.Designate)
            return _indices.TryGetValue(id, out target) && OrderDesignationRange(index, weapon, id, explicitOrder) > 0 &&
                WeaponAccepts(weapon, _entityHandles[target]);
        if (!_indices.TryGetValue(id, out target) || index == target || !IsOnMap(_entityHandles[target])) return false;
        var source = _entityHandles[index];
        var systems = Systems(source.Get<EntityIdentity>().Id);
        if (systems != null && !systems.CanFire(weapon.Id, id, RadarLevel(source.Get<OwnershipState>().Owner, id), Tick)) return false;
        if (CurrentOrbits is { Surface: { } surface } field && TypeOf(source).Id == surface.Unit &&
            (systems?.RequiresLowOrbit(weapon.Id) ?? true) && !field.CanDock(_entityHandles[target].Get<SpatialState>().Position)) return false;
        if (_droneControllers.Count != 0 && IsAircraft(source) &&
            _droneControllers.TryGetValue(source.Get<EntityIdentity>().Id, out var link) &&
            !InEscortRadius(_entityHandles[_indices[link.Controller]], _entityHandles[target].Get<SpatialState>().Position))
            return false;
        uint owner = _entityHandles[index].Get<OwnershipState>().Owner;
        if (!weapon.SeeksOnTerrain && !IsVisible(owner, id) && !(allowRadar && weapon.TrackRadar && Airborne(_entityHandles[target]) &&
            RadarTracksAircraft(owner, id, weapon.MinimumContact))) return false;
        if (owner == 0 || !WeaponAccepts(weapon, _entityHandles[target])) return false;
        ref var other = ref _entityHandles[target];
        var otherIdentity = other.Get<EntityIdentity>();
        ref var otherOwnership = ref other.Get<OwnershipState>();
        if (_underpassNavigation is not null && !IsBridge(id) &&
            BridgeOccludes(_entityHandles[index].Get<SpatialState>().Position, other.Get<SpatialState>().Position)) return false;
        if (_types[otherIdentity.Type].Destruction == DestructionPolicy.Invulnerable) return false;
        if (weapon.Modifier(_types[otherIdentity.Type].Armor) == 0 ||
            weapon.Damage == 0 && (weapon.PassengerDamage == 0 || _transport?.HasPassengers(other) != true)) return false;
        return weapon.Effect == WeaponEffect.Repair
            ? (AreAllied(otherOwnership.Owner, owner) || otherOwnership.Owner == 0 && IsRepairableCrossing(id)) &&
                other.Get<HealthState>().Current < _types[otherIdentity.Type].MaxHealth
            : !IsClosedCrossing(id) && (forced || (otherOwnership.Owner != 0 || explicitOrder && IsRepairableCrossing(id)) &&
                !AreAllied(otherOwnership.Owner, owner));
    }

    private bool CanAutoFireMount(Frent.Entity actor, int index) =>
        MountAbility(actor.Get<EntityIdentity>().Type, index) < 0 || actor.Get<CombatState>().Weapons[index].AutoCast;

    private WeaponDefinition? OrderWeapon(int index, bool repair = false, EntityId target = default, bool designate = false,
        bool forced = false, WorldPosition groundPoint = default)
    {
        WeaponDefinition? best = null, compatible = null, outsideMinimum = null, inRangeWeapon = null;
        var actor = _entityHandles[index];
        if (UpgradeImmobilizes(actor)) return null;
        var type = TypeOf(actor);
        var mounts = type.Weapons;
        int enabled = ActiveMounts(actor);
        for (int m = 0; m < mounts.Count; m++)
        {
            if ((enabled & (1 << m)) == 0) continue;
            var mount = mounts[m];
            if (!repair && !CanAutoFireMount(actor, m)) continue;
            if (mount.Weapon.Effect == WeaponEffect.Designate)
            {
                if (designate && EscortDesignationWeapon(actor) is not null &&
                    (target == default || ValidTarget(index, target, mount.Weapon, out _, explicitOrder: true))) return mount.Weapon;
                continue;
            }
            if ((mount.Weapon.Effect == WeaponEffect.Repair) != repair) continue;
            Consider(mount.Weapon);
        }
        var carrier = _entityHandles[index];
        if (!repair && _transport is { } transport)
            foreach (var id in transport.FiringPassengers(carrier))
            {
                var passenger = _entityHandles[_indices[id]];
                var passengerType = TypeOf(passenger);
                if (designate && DesignationMount(passenger) is { } marker &&
                    DesignationRangeFor(index, passenger, marker, target) > 0 &&
                    (target == default || _indices.TryGetValue(target, out int marked) && WeaponAccepts(marker, _entityHandles[marked])))
                    return marker;
                int enabledPassengerMounts = ActiveMounts(passenger);
                for (int m = 0; m < passengerType.Weapons.Count; m++)
                {
                    var mount = passengerType.Weapons[m];
                    if ((enabledPassengerMounts & (1 << m)) == 0 || !mount.FireFromTransport ||
                        mount.Weapon.Effect != WeaponEffect.Damage || forced && (mount.Weapon.ConsumesSource ||
                            !CanAutoFireMount(passenger, m))) continue;
                    Consider(mount.Weapon);
                }
            }
        return forced ? inRangeWeapon ?? outsideMinimum ?? compatible : outsideMinimum ?? compatible ?? best;

        void Consider(WeaponDefinition weapon)
        {
            if (best is null || weapon.Range < best.Range) best = weapon;
            if (forced && target == default)
            {
                if (!weapon.CanTarget(TargetCategories.Ground) || weapon.Damage == 0 ||
                    weapon.RequiredTerrain is byte terrain && !PointOnWeaponTerrain(groundPoint, terrain)) return;
                bool inRange = ContactInRange(index, groundPoint, weapon, out bool tooClose);
                RecordCandidate(weapon, tooClose, inRange);
                return;
            }
            if (!ValidTarget(index, target, weapon, out int other, explicitOrder: true, forced: forced)) return;
            bool shorter = outsideMinimum is null || weapon.Range < outsideMinimum.Range;
            RecordCandidate(weapon, shorter && TargetBelowMinimum(index, other, weapon),
                forced && InWeaponRange(index, other, weapon.Range, weapon));
        }

        void RecordCandidate(WeaponDefinition weapon, bool tooClose, bool inRange)
        {
            if (compatible is null || weapon.Range < compatible.Range) compatible = weapon;
            if (!tooClose && (outsideMinimum is null || weapon.Range < outsideMinimum.Range)) outsideMinimum = weapon;
            if (inRange && (inRangeWeapon is null || weapon.Range < inRangeWeapon.Range)) inRangeWeapon = weapon;
        }
    }
    private bool InWeaponRange(int index, int target, int range, WeaponDefinition weapon) => InWeaponRange(index, target, range, weapon, out _);

    private bool InWeaponRange(int index, int target, int range, WeaponDefinition weapon, out long distanceSquared,
        WorldPosition? sourcePosition = null)
    {
        if (weapon.Effect == WeaponEffect.Designate)
        {
            distanceSquared = DistanceSquared(sourcePosition ?? _entityHandles[index].Get<SpatialState>().Position,
                _entityHandles[target].Get<SpatialState>().Position);
            long radius = Math.Min(range, OrderDesignationRange(index, weapon, _entityHandles[target].Get<EntityIdentity>().Id));
            return radius > 0 && distanceSquared <= radius * radius;
        }
        if (weapon.ModifiesRange) range = ModifiersFor(index, weapon, target, rangeOnly: true).Range(range);
        long distance = WeaponDistance(index, target, weapon, out var from, out var to, out bool spatial, out distanceSquared, sourcePosition);
        if (Horizons is { } field && weapon.Id != field.IndirectWeapon &&
            (field.Blocks(sourcePosition ?? _entityHandles[index].Get<SpatialState>().Position,
                _entityHandles[target].Get<SpatialState>().Position) || field.Blocks(from,to))) return false;
        if (weapon.SeeksOnTerrain)
            return distanceSquared <= (long)range * range &&
                PointOnWeaponTerrain(from, weapon.RequiredTerrain!.Value) &&
                SpatialTerrainHit(from, to, requiredTerrain: weapon.RequiredTerrain.Value) == 65537;
        if (weapon.RequiredTerrain is byte terrain)
            return !weapon.BelowMinimum(distance) && distance <= (long)range * range &&
                PointOnWeaponTerrain(from, terrain) && SpatialTerrainHit(from, to, requiredTerrain: terrain) == 65537;
        return !weapon.BelowMinimum(distance) && distance <= (long)range * range &&
            (!BridgeOccludes(from, to) && (weapon.HasFlightProfile || CombatTerrain() is not { } grid || (spatial || _underpassNavigation is not null
                ? SpatialTerrainClear(WeaponMuzzle(from, weapon, Airborne(_entityHandles[index])), WeaponPoint(to, weapon, Airborne(_entityHandles[target])))
                : TerrainGeometry.Clear(grid, from, to, 0))));
    }

    private bool TargetBelowMinimum(int index, int target, WeaponDefinition weapon) => weapon.MinRange > 0 &&
        weapon.BelowMinimum(WeaponDistance(index, target, weapon, out _, out _, out _, out _));

    private long WeaponDistance(int index, int target, WeaponDefinition weapon, out WorldPosition from, out WorldPosition to,
        out bool spatial, out long horizontalSquared, WorldPosition? sourcePosition = null)
    {
        ref var source = ref _entityHandles[index];
        ref var other = ref _entityHandles[target];
        var origin = sourcePosition ?? source.Get<SpatialState>().Position;
        if (weapon.RequiredTerrain.HasValue && !weapon.SeeksOnTerrain)
        {
            from = origin;
            to = other.Get<SpatialState>().Position;
            spatial = true;
            horizontalSquared = DistanceSquared(from, to);
            return ProjectileDistanceSquared(from, to, spatial);
        }
        horizontalSquared = WeaponContacts(TypeOf(source), origin, target, out from, out to);
        spatial = (!weapon.HasFlightProfile || CurrentOrbits != null) && (_mechanics.SpatialMovement && weapon.SpatialTrajectory ||
            TracesCliffRelief(weapon) || (IsAircraft(source) || IsAircraft(other)) &&
            !(weapon.Effect == WeaponEffect.Repair && TypeOf(source).Flight is { Mode: FlightMode.Hover }));
        long dz = spatial ? (long)from.Elevation - to.Elevation : 0;
        return horizontalSquared + dz * dz;
    }
    private long WeaponContacts(UnitDefinition sourceType, WorldPosition origin, int target, out WorldPosition from, out WorldPosition to)
    {
        var actor = _entityHandles[target];
        var anchor = actor.Get<SpatialState>().Position;
        var type = TypeOf(actor);
        if (!_bridgeDecks.TryGetValue(actor.Get<EntityIdentity>().Id.Value, out var bridge))
            return ObjectGeometry.DistanceSquared(sourceType, origin, type, anchor, out from, out to);
        to = BridgeAimPoint(origin, anchor, type, bridge.Approaches);
        from = ObjectGeometry.ClosestPoint(sourceType, origin, to) with { Elevation = origin.Elevation };
        return DistanceSquared(from, to);
    }

    private void LaunchContacts(UnitDefinition sourceType, WorldPosition origin, int target, WorldPosition? ground,
        out WorldPosition muzzle, out WorldPosition impactPoint)
    {
        if (ground is { } point)
        {
            impactPoint = point;
            muzzle = ObjectGeometry.ClosestPoint(sourceType, origin, point) with { Elevation = origin.Elevation };
        }
        else WeaponContacts(sourceType, origin, target, out muzzle, out impactPoint);
    }

    private WorldPosition AimPoint(int source, int target) => TargetContact(target, _entityHandles[source].Get<SpatialState>().Position);

    private WorldPosition TargetContact(int target, WorldPosition source)
    {
        var actor = _entityHandles[target];
        var anchor = actor.Get<SpatialState>().Position;
        var type = TypeOf(actor);
        return _bridgeDecks.TryGetValue(actor.Get<EntityIdentity>().Id.Value, out var bridge)
            ? BridgeAimPoint(source, anchor, type, bridge.Approaches)
            : ObjectGeometry.ClosestPoint(type, anchor, source);
    }

    private WorldPosition DisplayAimPoint(int target, WorldPosition source) =>
        IsBridge(_entityHandles[target].Get<EntityIdentity>().Id) ? TargetContact(target, source) :
            _entityHandles[target].Get<SpatialState>().Position;

    private bool InGuardRange(int index, int target, int range, WeaponDefinition weapon, out long distance,
        WorldPosition? sourcePosition = null)
    {
        if (weapon.Effect == WeaponEffect.Designate) return InWeaponRange(index, target, range, weapon, out distance, sourcePosition);
        if (weapon.ModifiesRange) range = ModifiersFor(index, weapon, target, rangeOnly: true).Range(range);
        long squared = WeaponDistance(index, target, weapon, out _, out _, out _, out distance, sourcePosition);
        return range != 0 && squared <= (long)range * range && !weapon.BelowMinimum(squared);
    }

    private int AcquireWeaponTarget(int index, WeaponDefinition weapon, int range = -1, bool guard = false, EntityId escort = default,
        WorldPosition? guardCenter = null, bool automatic = false)
    {
        var origin = _entityHandles[index];
        uint owner = origin.Get<OwnershipState>().Owner;
        if (owner == 0) return -1;
        if (range < 0) range = weapon.Range;
        if (range == 0) return -1;
        var position = origin.Get<SpatialState>().Position;
        var identity = origin.Get<EntityIdentity>();
        if (Systems(identity.Id)?.RequiresAttackOrder == true) return -1;
        var type = TypeOf(origin);
        int x = type.Footprint?.HalfWidth ?? type.Body.HalfWidth, y = type.Footprint?.HalfHeight ?? type.Body.HalfHeight;
        if (escort != default)
        {
            var controller = _entityHandles[_indices[escort]];
            position = guardCenter ?? EscortPosition(controller);
            range = Math.Min(range, EscortProfile(controller)!.Radius);
            x = y = 0;
        }
        else if (guardCenter is { } center)
        {
            position = center;
            x = y = 0;
        }
        // Expand only the broad phase. Escort and defend anchors impose their own leash.
        int search = escort == default && guardCenter == null ? weapon.SearchRadius(range) : range;
        (_combatIndex ?? _motion)!.Query(new(position.X - x, position.Y - y), new(position.X + x, position.Y + y), search, _combatCandidates);
        var rule = _stances.Targeting(origin) ?? _combatTargetRule;
        var query = new CombatTargetQuery(identity.Id, owner, type, weapon, range);
        int best = -1;
        EntityId bestId = default;
        long bestScore = 0, bestDistance = 0;
        foreach (var candidateId in _combatCandidates)
        {
            if (!ValidTarget(index, candidateId, weapon, out int candidate)) continue;
            if (automatic && !_stances.AllowsAutomaticTarget(index, candidate, weapon)) continue;
            long distance;
            if (escort != default)
            {
                distance = DistanceSquared(position, _entityHandles[candidate].Get<SpatialState>().Position);
                if (distance > (long)range * range || !guard && !InWeaponRange(index, candidate, weapon.Range, weapon)) continue;
                if (guardCenter.HasValue && !InEscortRadius(_entityHandles[_indices[escort]], _entityHandles[candidate].Get<SpatialState>().Position)) continue;
            }
            else if (guardCenter is { } anchor)
            {
                if (!_orders.Combat.WithinAnchor(candidate, anchor, range) || !guard && !InWeaponRange(index, candidate, weapon.Range, weapon))
                    continue;
                distance = ActorDistanceSquared(origin, _entityHandles[candidate]);
            }
            else if (!(guard ? InGuardRange(index, candidate, range, weapon, out distance) : InWeaponRange(index, candidate, range, weapon, out distance))) continue;
            long score = 0;
            if (rule is not null)
            {
                var actor = _entityHandles[candidate];
                bool healthKnown = !UsesSensors ||
                    ModelObservation(owner, candidateId).GetValueOrDefault().HasFlag(LiveObservationFields.Health);
                var target = new CombatTargetCandidate(candidateId, actor.Get<OwnershipState>().Owner, TypeOf(actor),
                    healthKnown ? actor.Get<HealthState>().Current : 0, distance);
                if (weapon.ModifiesRange && escort == default && guardCenter == null)
                    query = query with { Range = ModifiersFor(index, weapon, candidate, rangeOnly: true).Range(range) };
                if (rule.Score(in query, in target) is not { } priority) continue;
                if (!guardCenter.HasValue || escort != default) score = priority;
            }
            if (best < 0 || score > bestScore || score == bestScore &&
                (distance < bestDistance || distance == bestDistance && candidateId.Value < bestId.Value))
            {
                best = candidate;
                bestId = candidateId;
                bestScore = score;
                bestDistance = distance;
            }
        }
        return best;
    }
    private void CancelWindups(int index)
    {
        var actor = _entityHandles[index];
        var weapons = actor.Get<CombatState>().Weapons;
        for (int i = 0; i < weapons.Length; i++)
        {
            ref var state = ref weapons[i];
            state.ChargingTarget = default; state.FireAtTick = 0; state.Target = default;
            if (state.BurstRemaining > 0 && TypeOf(actor).Weapons[i].AmmoConsumption == AmmoConsumption.PerBurst)
                state.BurstRemaining = 0;
        }
    }
    private void UpdateWeapons()
    {
        _damage.Clear(); _healing.Clear(); _dead.Clear(); _disabledTransports.Clear();
        for (int orderIndex = 0; orderIndex < Count; orderIndex++)
        {
            StepCancellation.ThrowIfCancellationRequested();
            int i = _movementOrder[orderIndex]; ref var entity = ref _entityHandles[i];
            var entityIdentity = entity.Get<EntityIdentity>();
            var type = TypeOf(entity);
            if (type.Weapons.Count == 0 || IsDockedDrone(entityIdentity.Id) || (ReadLocalConditions(entity) & GameplayConditions.Constructing) != 0) continue;
            var droneController = _droneControllers.GetValueOrDefault(entityIdentity.Id).Controller;
            if (type.DroneEscort is { Role: DroneEscortRole.Engineering }) continue;
            if (droneController != default && TypeOf(_entityHandles[_indices[droneController]]).DroneEscort is { Role: DroneEscortRole.Engineering })
            {
                if (entity.Get<OrderState>() is not { HasOrder: true, ActiveOrder.Kind: UnitActionKind.Repair }) continue;
                droneController = default;
            }
            var carrierId = _transport?.CarrierOf(entity) ?? default;
            int origin = carrierId.Value == 0 ? i : _indices[carrierId];
            var carrier = _entityHandles[origin];
            bool stored = origin != i;
            var sourceType = stored ? TypeOf(carrier) : type;
            if (InTransit(carrier.Get<EntityIdentity>().Id) || UpgradeImmobilizes(carrier) || stored && !_transport!.AllowsPassengerFire(carrier)) continue;
            int enabled = ActiveMounts(entity);
            ref var entitySpatial = ref carrier.Get<SpatialState>();
            ref var entityCombat = ref entity.Get<CombatState>();
            ref var entityPresentation = ref entity.Get<PresentationState>();
            ref var entityOwnership = ref entity.Get<OwnershipState>();
            ref var entityOrders = ref carrier.Get<OrderState>();
            ref var entityMotion = ref carrier.Get<MotionState>();
            bool canFireInFlight = FlightCanFire(entity) &&
                (!OrderTraits.IsAmbushDrone(type) || !entity.Get<FlightState>().LandRequested);
            var systems = Systems(entityIdentity.Id);
            bool weaponsDisabled = systems?.Offline(Tick) == true || WeaponsDisabled(entityIdentity.Id) ||
                systems?.RequiresAttackOrder == true && !(entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Attack) ||
                sourceType.DisableWeaponsOnLowPower && ReadConditions(sourceType, entityOwnership.Owner).HasFlag(GameplayConditions.LowPower);
            entityCombat.WeaponReadyTick = 0;
            for (int mountIndex = 0; mountIndex < type.Weapons.Count; mountIndex++)
            {
                var mount = type.Weapons[mountIndex]; var weapon = mount.Weapon; ref var state = ref entityCombat.Weapons[mountIndex];
                bool wasAiming = state.Aiming;
                state.Aiming = false;
                if (weapon.Effect == WeaponEffect.Designate) continue;
                bool prepaid = mount.AmmoConsumption == AmmoConsumption.PerBurst && state.BurstRemaining > 0;
                if (prepaid && (Tick > state.ReadyTick || !canFireInFlight || weaponsDisabled || (enabled & (1 << mountIndex)) == 0))
                {
                    // A missed follow-up interrupts a paid burst. Never bank free shots across orders.
                    state.BurstRemaining = 0;
                    prepaid = false;
                }
                if (!prepaid && mount.AmmoPool is { } pool && entity.Get<AmmoState>().Remaining(pool) < mount.AmmoCost)
                {
                    state.Target = state.ChargingTarget = default; state.FireAtTick = 0; state.BurstRemaining = 0;
                    if (!stored && entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Ability &&
                        entityOrders.ActiveOrder.Ability == MountAbility(entityIdentity.Type, mountIndex))
                    {
                        entityOrders.HasOrder = false;
                        entityOrders.CombatTarget = default;
                        entityOrders.OrderPhase = OrderPhase.Idle;
                        Halt(i);
                    }
                    continue;
                }
                if ((enabled & (1 << mountIndex)) == 0)
                { state.Target = state.ChargingTarget = default; state.FireAtTick = 0; continue; }
                if (stored && (!mount.FireFromTransport || weapon.Effect != WeaponEffect.Damage || weapon.ConsumesSource)) continue;
                if (!state.Animation.IsActive(Tick)) state.Animation = AnimationPlayback.None;
                bool groundedTrigger = weapon.ConsumesSource && !OrderTraits.IsAmbushDrone(type) && IsAircraft(entity) &&
                    entity.Get<FlightState>().Phase == FlightPhase.Landed;
                if (weaponsDisabled || !canFireInFlight && !groundedTrigger)
                { state.Target = state.ChargingTarget = default; state.FireAtTick = 0; entityCombat.WeaponReadyTick = Math.Max(entityCombat.WeaponReadyTick, state.ReadyTick); continue; }
                bool contactOrder = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.AttackContact;
                bool repairOrder = !stored && entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Repair;
                bool ordinaryMove = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.Follow;
                bool defendOrder = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Defend;
                bool explicitAttack = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.Attack;
                bool forceFire = entityOrders.HasOrder && entityOrders.ActiveOrder.Kind == UnitActionKind.ForceFire;
                bool automaticRadar = !forceFire && !defendOrder && _stances[entityOrders.Stance].Fire == AutomaticFire.Engage;
                int ability = MountAbility(entityIdentity.Type, mountIndex);
                bool manual = !stored && ability >= 0 && entityOrders.HasOrder &&
                    entityOrders.ActiveOrder.Kind == UnitActionKind.Ability && entityOrders.ActiveOrder.Ability == ability &&
                    !_orders.Observations.ApproachingContact(i, entityOrders.ActiveOrder);
                bool allowed = manual || ability < 0 || state.AutoCast || repairOrder && weapon.Effect == WeaponEffect.Repair;
                int target = -1; bool ground = false; WorldPosition point = default;
                long intercept = 0;
                int radarAircraft = -1;
                ContactKnowledge? shotContact = null;
                if (allowed && (!ordinaryMove || mount.FireWhileMoving) && (!entityMotion.Moving || mount.FireWhileMoving) &&
                    (weapon.Effect != WeaponEffect.Repair || repairOrder || manual || state.AutoCast && !ordinaryMove))
                {
                    if (weapon.SeeksOnTerrain)
                    {
                        if (ValidTarget(origin, entityOrders.CombatTarget, weapon, out int tracked) &&
                            InWeaponRange(origin, tracked, weapon.Range, weapon)) target = tracked;
                    }
                    else if (forceFire)
                    {
                        var order = entityOrders.ActiveOrder;
                        if (weapon.Effect == WeaponEffect.Damage && order.Target == default)
                        {
                            ground = weapon.Damage > 0 && weapon.CanTarget(TargetCategories.Ground) &&
                                ContactInRange(origin, order.Position, weapon, out _);
                            point = ContactWeaponPoint(order.Position, weapon);
                        }
                        else if (weapon.Effect != WeaponEffect.Damage ||
                            !ValidTarget(origin, order.Target, weapon, out target, forced: true) ||
                            !InWeaponRange(origin, target, weapon.Range, weapon)) target = -1;
                    }
                    else if (weapon.TrackRadar && automaticRadar && !stored && !contactOrder && !manual &&
                        (_mechanics.OrbitalSystemsKey != null || !entityOrders.HasOrder || entityOrders.ActiveOrder.Kind != UnitActionKind.Attack) &&
                        (intercept = AcquireMunition(origin, weapon, out point)) != 0) ground = true;
                    else if (droneController != default && TryEscortContact(i, droneController, weapon, out var escortPoint))
                    {
                        contactOrder = true;
                        ground = ContactInRange(i, escortPoint, weapon, out _);
                        point = ContactWeaponPoint(escortPoint, weapon);
                    }
                    else if (droneController != default)
                        target = EscortWeaponTarget(i, droneController, weapon);
                    else if (contactOrder)
                    {
                        if (!stored && TryGetContact(entityOwnership.Owner, entityOrders.ActiveOrder.ContactId, out var contact) &&
                            CanEngageContact(origin, weapon, contact) && ContactInRange(origin, contact.Position, weapon, out _, contact: contact))
                        {
                            ground = true;
                            shotContact = contact;
                            if (contact.Class == ContactClass.Munition) intercept = contact.Id - MunitionContactBase;
                            else if (TryRadarAircraft(origin, contact.Id, weapon, out int tracked)) radarAircraft = tracked;
                            point = intercept != 0 || radarAircraft >= 0 ? contact.Position : ContactWeaponPoint(contact.Position, weapon);
                            entityPresentation.AimPoint = point;
                        }
                    }
                    else if (manual)
                    {
                        var order = entityOrders.ActiveOrder;
                        if (AbilityInRange(i, order, weapon, out _, out shotContact))
                        {
                            ground = order.Target.Value == 0; point = order.Position;
                            if (!ground && !ValidTarget(i, order.Target, weapon, out target)) target = -1;
                        }
                    }
                    else
                    {
                        bool directAid = defendOrder && weapon.Effect == WeaponEffect.Repair && state.AutoCast &&
                            TryGetEntity(entityOrders.ActiveOrder.Target, out var ward) &&
                            AreAllied(entityOwnership.Owner, ward.Get<OwnershipState>().Owner);
                        var preferred = repairOrder || directAid || explicitAttack ? entityOrders.ActiveOrder.Target : entityOrders.CombatTarget;
                        bool explicitOrder = explicitAttack || repairOrder || directAid;
                        int range = !weapon.TrackRadar && !stored && _stances[entityOrders.Stance].Anchored &&
                            (!entityOrders.HasOrder || entityOrders.ActiveOrder.Kind == UnitActionKind.AttackMove)
                            ? Math.Min(weapon.Range, sourceType.GuardRadius ?? weapon.AcquireRange) : weapon.Range;
                        if (!ValidTarget(origin, preferred, weapon, out target, explicitOrder) || !InWeaponRange(origin, target, range, weapon) ||
                            !explicitOrder && !_stances.AllowsAutomaticTarget(origin, target, weapon))
                        {
                            target = -1;
                            if (!explicitOrder && (!defendOrder || weapon.Effect == WeaponEffect.Damage) &&
                                (weapon.Effect == WeaponEffect.Damage || state.AutoCast) &&
                                _stances[entityOrders.Stance].Automatic)
                            {
                                bool incidentallyMoving = defendOrder && entityOrders.OrderPhase == OrderPhase.Approaching &&
                                    entityOrders.CombatTarget == default && mount.FireWhileMoving;
                                WorldPosition? center = defendOrder && !incidentallyMoving ? entityOrders.LastAnchor : null;
                                int guardRange = center.HasValue ? sourceType.GuardRadius ?? Math.Max(weapon.Range, _stances.CombatRange(origin)) : range;
                                bool scan = (Tick + entityIdentity.Id.Value + mountIndex) % 4 == 0 || entityOrders.OrderStarted == Tick;
                                if (ValidTarget(origin, state.Target, weapon, out int previous) &&
                                    _stances.AllowsAutomaticTarget(origin, previous, weapon) && InWeaponRange(origin, previous, range, weapon) &&
                                    (center is null || _orders.Combat.WithinAnchor(previous, center.Value, guardRange))) target = previous;
                                else if (scan)
                                    target = AcquireWeaponTarget(origin, weapon, guardRange, guardCenter: center, automatic: true);

                                // Coordinate fire has no entity lock. Re-evaluate the measured point during aiming and windup.
                                if (target < 0 && (scan || wasAiming || weapon.TrackRadar) && weapon.Effect == WeaponEffect.Damage && !stored &&
                                    _stances[entityOrders.Stance].Fire == AutomaticFire.Engage && _stances.Targeting(carrier) is null &&
                                    (!entityOrders.HasOrder || entityOrders.ActiveOrder.Kind is UnitActionKind.HoldPosition or
                                        UnitActionKind.Stop or UnitActionKind.Defend or UnitActionKind.Follow or
                                        UnitActionKind.AttackMove or UnitActionKind.Patrol || weapon.TrackRadar) &&
                                    AcquireContact(origin, range, weapon, out var mark, center, guardRange))
                                {
                                    ground = contactOrder = true;
                                    shotContact = mark;
                                    if (TryRadarAircraft(origin, mark.Id, weapon, out int tracked)) radarAircraft = tracked;
                                    point = radarAircraft >= 0 ? mark.Position : ContactWeaponPoint(mark.Position, weapon);
                                }
                            }
                        }
                    }
                }
                if (droneController != default)
                {
                    entityPresentation.HasAim = target >= 0 || ground;
                    entityPresentation.AimEntity = target < 0 ? default : _entityHandles[target].Get<EntityIdentity>().Id;
                    if (ground) entityPresentation.AimPoint = point;
                }
                if (prepaid && (target < 0 && !ground || state.Target != (ground ? default : _entityHandles[target].Get<EntityIdentity>().Id)))
                {
                    state.BurstRemaining = 0;
                    state.Target = state.ChargingTarget = default;
                    state.FireAtTick = 0;
                    continue;
                }
                if (target < 0 && !ground) { state.Target = state.ChargingTarget = default; state.FireAtTick = 0; }
                else
                {
                    state.Target = ground ? default : _entityHandles[target].Get<EntityIdentity>().Id;
                    var aim = ground ? point : AimPoint(origin, target);
                    var desired = new FacingDirection(aim.X - entitySpatial.Position.X, aim.Y - entitySpatial.Position.Y);
                    state.Aiming = true;
                    bool linedUp = true;
                    if (desired != default)
                    {
                        if (mount.TurnRate == 0) state.Facing = desired;
                        else
                        {
                            int heading = AirMovement.Heading(desired.X, desired.Y);
                            int turned = AirMovement.Turn(AirMovement.Heading(state.Facing.X, state.Facing.Y), heading, mount.TurnRate);
                            state.Facing = AirMovement.Direction(turned);
                            linedUp = heading == turned;
                        }
                    }
                    FacingDirection bow = default;
                    if (weapon.BowLaunch)
                    {
                        bow = CaptureDeparture(origin, default).BodyFacing;
                        if (!WithinBowArc(bow, desired) && (explicitAttack || forceFire) && !entityMotion.Moving &&
                            entitySpatial.Position == entitySpatial.Previous && Tick >= state.ReadyTick)
                        {
                            bow = TurnBody(bow, desired, sourceType.Locomotor.Drive?.TurnRate ?? sourceType.Definition.Spatial!.TurnRate);
                            entityPresentation.BodyFacing = bow;
                        }
                        if (!WithinBowArc(bow, desired))
                        {
                            linedUp = false;
                            state.FireAtTick = 0;
                            state.ChargingTarget = default;
                        }
                    }
                    if (Tick >= state.ReadyTick && (linedUp || weapon.Homing) &&
                        (weapon.ConsumesSource || droneController != default && !_escortSorties.ContainsKey(entityIdentity.Id) || FlightFiringArc(entity, aim)))
                    {
                        if (state.FireAtTick == 0 || state.ChargingTarget != state.Target)
                        { state.ChargingTarget = state.Target; state.FireAtTick = Tick + (state.BurstRemaining == 0 ? weapon.WindupTicks : 0); }
                        if (Tick >= state.FireAtTick)
                        {
                            if (ground && systems != null && !systems.CanFire(weapon.Id, default, 0, Tick)) continue;
                            bool startsBurst = state.BurstRemaining == 0;
                            if (startsBurst) state.BurstRemaining = weapon.Burst;
                            if (!prepaid && mount.AmmoPool is { } debit)
                            {
                                var ammo = entity.Get<AmmoState>();
                                if (!ammo.TrySpend(debit, mount.AmmoCost)) throw new InvalidOperationException("Ammo changed during firing.");
                                if (droneController != default)
                                    EscortGrenadeReleased(entityIdentity.Id, aim, entitySpatial.Position, ammo.Remaining(debit));
                            }
                            if (intercept != 0 && !shotContact.HasValue && weapon.Bonuses.Count != 0)
                                shotContact = new ContactKnowledge(MunitionContactBase + intercept, point, null, Tick, -1, ContactClass.Munition);
                            var modifiers = weapon.Bonuses.Count == 0 ? default : ModifiersFor(origin, weapon, ground ? -1 : target, shotContact);
                            if (startsBurst && ability >= 0 && type.Veterancy != null)
                                _combatExperience?.Add(new(entityIdentity.Id, ExperienceSource.Ability, 1, Ability: type.Abilities[ability].Id));
                            int damage = modifiers.Damage(weapon.Damage);
                            int? passengerOverride = null;
                            if (weapon.Effect == WeaponEffect.Damage && type.Definition.DamageModifiers.Length != 0)
                            {
                                int delta = DamagePercent(entity, received: false) - 100;
                                damage = WeaponModifiers.Scale(damage, delta, 10_000_000);
                                if (weapon.PassengerDamage > 0 && delta != 0)
                                    passengerOverride = WeaponModifiers.Scale(weapon.PassengerDamage, delta, 10_000_000);
                            }
                            int scatter = modifiers.Scatter(weapon.ScatterRadius);
                            state.BurstRemaining--;
                            state.ReadyTick = Tick + (state.BurstRemaining > 0 ? weapon.BurstIntervalTicks : modifiers.Reload(WeaponCooldown(entity, weapon)));
                            state.ChargingTarget = default; state.FireAtTick = 0;
                            bool sharedOutlet = mount.OutletCycle == OutletCycle.PerBurst && mount.Outlets is { Count: > 0 };
                            int animation = type.AnimationIndex(mount.OutletAnimation(state.NextOutlet));
                            if (!sharedOutlet || startsBurst || state.Animation.Animation != animation || !state.Animation.IsActive(Tick))
                            {
                                int duration = weapon.AnimationTicks;
                                if (sharedOutlet) duration += state.BurstRemaining * weapon.BurstIntervalTicks;
                                state.Animation = new(animation, Tick, duration);
                            }
                            entityPresentation.WeaponAnimation = state.Animation;
                            LaunchContacts(sourceType, entitySpatial.Position, target, ground ? point : null,
                                out var muzzle, out var impactPoint);
                            if (weapon.RequiredTerrain.HasValue && !weapon.SeeksOnTerrain)
                            {
                                muzzle = _entityHandles[origin].Get<SpatialState>().Position;
                                if (!ground) impactPoint = _entityHandles[target].Get<SpatialState>().Position;
                            }
                            else
                            {
                                if (weapon.VerticalLaunchTicks > 0) muzzle = entitySpatial.Position;
                                if (!ground) impactPoint = WeaponPoint(impactPoint, weapon, Airborne(_entityHandles[target]));
                            }
                            var hover = sourceType.Flight?.Mode == FlightMode.Hover ? HoverEndpoints.Source : HoverEndpoints.None;
                            if (!ground && TypeOf(_entityHandles[target]).Flight?.Mode == FlightMode.Hover) hover |= HoverEndpoints.Target;
                            var launchFacing = weapon.BowLaunch ? bow : weapon.Homing && sourceType.Flight?.Mode == FlightMode.ForwardFlight
                                ? entityPresentation.BodyFacing : state.Facing;
                            if (weapon.VerticalLaunchTicks == 0 && (weapon.Homing || weapon.BowLaunch) && launchFacing != default)
                            {
                                var originPoint = entitySpatial.Position;
                                var forward = AirMovement.Direction(AirMovement.Heading(launchFacing.X, launchFacing.Y));
                                muzzle = ObjectGeometry.ClosestPoint(sourceType, originPoint,
                                    originPoint with { X = originPoint.X + forward.X, Y = originPoint.Y + forward.Y }) with { Elevation = muzzle.Elevation };
                            }
                            if (!weapon.RequiredTerrain.HasValue || weapon.SeeksOnTerrain)
                                muzzle = WeaponMuzzle(muzzle, weapon, Airborne(_entityHandles[origin]));
                            var departure = stored ? default : CaptureDeparture(origin, launchFacing);
                            int firingOutlet = state.NextOutlet;
                            if (mount.Outlets is { Count: > 0 } outlets)
                            {
                                var body = departure.BodyFacing;
                                if (stored && (outlets[firingOutlet].BodyRelative || mount.OutletPivot != default))
                                    body = CaptureDeparture(origin, launchFacing).BodyFacing;
                                muzzle = mount.OutletPosition(entitySpatial.Position, body, launchFacing, firingOutlet);
                                if (!sharedOutlet || state.BurstRemaining == 0)
                                    state.NextOutlet = (state.NextOutlet + 1) % outlets.Count;
                            }
                            if (!ground && weapon.Homing && launchFacing != default)
                            {
                                var victim = _entityHandles[target];
                                impactPoint = WeaponPoint(TargetContact(target, muzzle), weapon, Airborne(victim));
                            }
                            // A rounded point on the enclosing navigation circle may lie
                            // outside the actual hull. Aim spatial fire through its centre.
                            bool precise = !ground && weapon.SpatialTrajectory && TypeOf(_entityHandles[target]).Body.IsCylinder;
                            if (precise) impactPoint = _entityHandles[target].Get<SpatialState>().Position;
                            bool traceShot = scatter > 0 || weapon.StrafeLength > 0;
                            if (traceShot)
                            {
                                ulong shotKey = weapon.Projectile == ProjectileKind.Hitscan
                                    ? unchecked((ulong)Tick * 0x9E3779B97F4A7C15UL + (uint)mountIndex) : (ulong)_nextProjectileId;
                                bool airborneAim = ground ? intercept != 0 || radarAircraft >= 0 ||
                                    impactPoint.Elevation > GroundHeight(impactPoint) + 256 : Airborne(_entityHandles[target]);
                                var center = ground || IsBridge(state.Target) ? impactPoint : WeaponPoint(
                                    _entityHandles[target].Get<SpatialState>().Position, weapon, airborneAim);
                                if (weapon.StrafeLength > 0)
                                    center = StrafePoint(center, departure.BodyFacing, weapon, state.BurstRemaining);
                                impactPoint = ScatterImpact(center, weapon, scatter, shotKey, entityIdentity.Id, airborneAim);
                            }
                            var launchCourse = weapon.Homing && scatter > 0
                                ? new FacingDirection(impactPoint.X - muzzle.X, impactPoint.Y - muzzle.Y) : launchFacing;
                            var fan = weapon.LaunchFan > 0 ? FanDirection(weapon, state.BurstRemaining, launchCourse) :
                                weapon.Homing || weapon.BowLaunch ? launchCourse : default;
                            var fired = new WorldEvent(Tick, WorldEventKind.WeaponFired, entityIdentity.Id, impactPoint, entityIdentity.Type,
                                state.Animation.Animation, state.Animation.DurationTicks, TargetEntity: state.Target, Mount: mountIndex, SourcePosition: muzzle)
                                { Hover = hover, Departure = departure, Outlet = firingOutlet };
                            if (weapon.Projectile == ProjectileKind.Hitscan)
                            {
                                var hit = state.Target;
                                bool terrainHit = false;
                                if (contactOrder || forceFire && ground || traceShot || precise && weapon.Effect == WeaponEffect.Damage)
                                {
                                    hit = TraceProjectileHit(weapon, entityIdentity.Id, entityOwnership.Owner, muzzle, impactPoint,
                                        swept: false, out int fraction, forcedTarget: forceFire ? state.Target : default);
                                    bool spatialHit = weapon.SpatialTrajectory || _underpassNavigation is not null;
                                    if (traceShot)
                                    {
                                        int wall = ScatteredRayTerrainHit(muzzle, impactPoint, spatialHit, weapon.RequiredTerrain);
                                        if (wall <= 65536 && wall <= fraction) { fraction = wall; hit = default; terrainHit = true; }
                                    }
                                    if (fraction <= 65536) impactPoint = spatialHit
                                        ? SpatialInterpolate(muzzle, impactPoint, fraction)
                                        : Interpolate(muzzle, impactPoint, fraction);
                                }
                                if (terrainHit && Horizons != null) fired = fired with { Position = impactPoint, TargetEntity = default };
                                if (weapon.Effect == WeaponEffect.Damage && !weapon.ConsumesSource)
                                    fired = fired with { Impact = CaptureImpact(impactPoint, hit, terrainHit) };
                                EmitEvent(fired);
                                Impact(weapon, entityOwnership.Owner, hit, impactPoint, entityIdentity.Id, muzzle,
                                    forcedTarget: forceFire ? state.Target : default, damageOverride: damage, passengerOverride: passengerOverride);
                            }
                            else
                            {
                                EmitEvent(fired);
                                int guidedTarget = radarAircraft >= 0 ? radarAircraft : target;
                                // A classified track can guide a missile without revealing the unit in the viewer's frame.
                                if (shotContact is { Class: ContactClass.Ship } mark && Horizons?.IndirectWeapon == weapon.Id &&
                                    ResolveContact(entityOwnership.Owner,mark.Id,out _,out var trackedShip) &&
                                    _indices.TryGetValue(trackedShip,out int trackedIndex)) guidedTarget = trackedIndex;
                                Launch(origin, guidedTarget, mountIndex, weapon, muzzle, impactPoint,
                                    entityIdentity.Type, hover, departure, fan, _events[^1].Visibility?.Entities ?? 0, intercept,
                                    forced: forceFire && !ground, damageOverride: damage == weapon.Damage ? null : damage,
                                    passengerOverride: passengerOverride, gunner: stored && _combatExperience != null ? entityIdentity.Id : default);
                            }
                            if (weapon.ConsumesSource)
                            {
                                EmitEvent(new(Tick, WorldEventKind.ProjectileImpact, entityIdentity.Id, impactPoint,
                                    entityIdentity.Type, TargetEntity: state.Target, Mount: mountIndex)
                                    { Hover = hover, Impact = CaptureImpact(impactPoint, state.Target) });
                                var pending = _damage.GetValueOrDefault(entityIdentity.Id);
                                _damage[entityIdentity.Id] = pending with { Total = Math.Max(type.MaxHealth, pending.Total) };
                                break;
                            }
                            if (manual && state.BurstRemaining == 0) { entityOrders.HasOrder = false; entityOrders.CombatTarget = default; entityOrders.OrderPhase = OrderPhase.Idle; }
                        }
                    }
                }
                entityCombat.WeaponReadyTick = Math.Max(entityCombat.WeaponReadyTick, state.ReadyTick);
            }
        }
        UpdateProjectiles();
        SettleCombatExperience();
        if (_damage.Count == 0 && _healing.Count == 0) return;
        _affected.Clear(); _affected.AddRange(_damage.Keys);
        foreach (var id in _healing.Keys) if (!_damage.ContainsKey(id)) _affected.Add(id);
        _affected.Sort((a, b) => a.Value.CompareTo(b.Value));
        List<EntityId>? restoredCrossings = null;
        foreach (var id in _affected)
        {
            if (!_indices.TryGetValue(id, out int i)) continue;
            ref var entity = ref _entityHandles[i];
            var carrierId = _transport?.CarrierOf(entity) ?? default;
            int origin = carrierId.Value == 0 ? i : _indices[carrierId];
            var carrier = _entityHandles[origin];
            ref var entitySpatial = ref carrier.Get<SpatialState>();
            var entityIdentity = entity.Get<EntityIdentity>(); ref var health = ref entity.Get<HealthState>(); int before = health.Current;
            if (_closedBridges.TryGetValue(id, out long closedAt) || _closedTransit.TryGetValue(id, out closedAt))
            {
                if (closedAt == Tick || !_healing.TryGetValue(id, out long repairWork)) continue;
                int maximum = _types[entityIdentity.Type].MaxHealth;
                health.Current = (int)Math.Min(maximum, health.Current + repairWork);
                if (before != health.Current)
                    EmitEvent(new(Tick, WorldEventKind.Repaired, id, entitySpatial.Position, entityIdentity.Type, Amount: health.Current - before));
                if (health.Current == maximum) (restoredCrossings ??= []).Add(id);
                continue;
            }
            health.Current = (int)Math.Max(0, health.Current - _damage.GetValueOrDefault(id).Total);
            if (before != health.Current)
                EmitEvent(new(Tick, WorldEventKind.Damaged, id, entitySpatial.Position, entityIdentity.Type,
                    Amount: before - health.Current, Owner: entity.Get<OwnershipState>().Owner));
            if (health.Current == 0)
            {
                if (_types[entityIdentity.Type].Destruction == DestructionPolicy.Neutralize)
                {
                    health.Current = _types[entityIdentity.Type].Supply?.Role == SupplyRole.Mine ? _types[entityIdentity.Type].MaxHealth : 1;
                    if (_transport?.HasPassengers(entity) == true) _disabledTransports.Add(id);
                    ChangeOwner(i, 0); }
                else _dead.Add(id);
                continue;
            }
            before = health.Current; _healing.TryGetValue(id, out long healing); health.Current = (int)Math.Min(_types[entityIdentity.Type].MaxHealth, health.Current + healing);
            if (before != health.Current) EmitEvent(new(Tick, WorldEventKind.Repaired, id, entitySpatial.Position, entityIdentity.Type, Amount: health.Current - before));
        }
        foreach (var id in _dead)
            if (_indices.TryGetValue(id, out int index)) DestroyIndex(index, hit: _damage.GetValueOrDefault(id).Largest);
        if (restoredCrossings is not null)
            foreach (var id in restoredCrossings)
                if (TryGetEntity(id, out var crossing))
                {
                    if (IsBridge(id)) ReopenBridge(id, crossing);
                    else ReopenTransit(id, crossing);
                }
        foreach (var id in _disabledTransports) _transport!.RemovePassengers(_entityHandles[_indices[id]]);
        if (_dead.Count > 0 || _disabledTransports.Count > 0) RebuildMotionIndex();
    }
    private void Impact(WeaponDefinition weapon, uint owner, EntityId target, WorldPosition position, EntityId source, WorldPosition approach,
        EntityId forcedTarget = default, int? damageOverride = null, int? passengerOverride = null, EntityId gunner = default)
    {
        var shooter = gunner == default ? source : gunner;
        // The hull may already have moved away from the contact point by
        // the end of the tick. Never retest a swept hit against its final pose.
        bool directBridge = IsBridge(target);
        bool directCylinder = weapon.SpatialTrajectory && TryGetEntity(target, out var struck) && TypeOf(struck).Body.IsCylinder;
        if (weapon.SplashRadius == 0) { ApplyEffect(target); return; }
        if (directBridge || directCylinder) ApplyEffect(target);
        // shortcut: uniform splash ignores cover; add falloff/occlusion when a weapon requires them.
        (_combatIndex ?? _motion)!.Query(position, position, weapon.SplashRadius, _combatCandidates);
        foreach (var id in _combatCandidates)
            if ((id != target || !(directBridge || directCylinder)) && _indices.TryGetValue(id, out int i) &&
                ObjectGeometry.WithinRadius(TypeOf(_entityHandles[i]), _entityHandles[i].Get<SpatialState>().Position, position, weapon.SplashRadius) &&
                (_underpassNavigation is null || !BridgeOccludes(position with { Elevation = position.Elevation - 128 },
                    _entityHandles[i].Get<SpatialState>().Position))) ApplyEffect(id);
        void ApplyEffect(EntityId id)
        {
            if (!_indices.TryGetValue(id, out int i) || InTransit(id)) return;
            ref var entity = ref _entityHandles[i];
            var entityIdentity = entity.Get<EntityIdentity>();
            ref var entityOwnership = ref entity.Get<OwnershipState>();
            bool repair = weapon.Effect == WeaponEffect.Repair;
            bool allied = AreAllied(entityOwnership.Owner, owner);
            if (repair)
            {
                if (id == source || !allied && !(entityOwnership.Owner == 0 && IsRepairableCrossing(id))) return;
            }
            else if (IsClosedCrossing(id) || id != forcedTarget &&
                (entityOwnership.Owner == 0 && !IsRepairableCrossing(id) || !weapon.FriendlyFire && allied)) return;
            if (!WeaponAccepts(weapon, entity)) return;
            if ((weapon.SpatialTrajectory || _underpassNavigation is not null) && (id != target || !(directBridge || directCylinder)))
            {
                var type = TypeOf(entity);
                var center = entity.Get<SpatialState>().Position;
                long dz = Math.Abs((long)center.Elevation - position.Elevation);
                if (type.Body.IsCylinder)
                {
                    long splash = (long)weapon.SplashRadius * BodyShape.Subunits;
                    long radius = type.Body.RadiusSubunits + splash;
                    if (dz * BodyShape.Subunits > type.Body.HalfHeightSubunits + splash ||
                        (Int128)DistanceSquared(center, position) * BodyShape.Subunits * BodyShape.Subunits > (Int128)radius * radius) return;
                }
                else if (dz > weapon.SplashRadius + (type.Flight?.HalfHeight ?? 256)) return;
            }
            if (_types[_entityHandles[i].Get<EntityIdentity>().Type].Destruction == DestructionPolicy.Invulnerable) return;
            int modifier = weapon.Modifier(_types[entityIdentity.Type].Armor);
            if (modifier == 0) return;
            long value = (long)(damageOverride ?? weapon.Damage) * modifier / 100;
            if (!repair && _types[entityIdentity.Type].Definition.DamageModifiers.Length != 0)
                value = value * DamagePercent(entity, received: true) / 100;
            if (value > 0)
            {
                if (repair)
                {
                    long prior = _healing.GetValueOrDefault(id);
                    if (_combatExperience != null && allied && owner != 0 && TryGetEntity(source, out var healer) && healer.Has<ExperienceState>())
                        _combatExperience.Add(new(source, ExperienceSource.Healing, (int)Math.Min(int.MaxValue, value), id, prior));
                    _healing[id] = prior + value;
                }
                else
                {
                    var pending = _damage.GetValueOrDefault(id);
                    bool direct = id == target;
                    var largest = pending.Largest;
                    if (largest is null || value > largest.Value.Damage || value == largest.Value.Damage && direct && !largest.Value.Direct)
                    {
                        var center = entity.Get<SpatialState>().Position;
                        var from = direct || (position.X == center.X && position.Y == center.Y) ? approach : position;
                        var direction = new FacingDirection(Math.Sign(center.X - from.X), Math.Sign(center.Y - from.Y));
                        largest = new(value, weapon.Projectile, direct, direction, direct ? position : null);
                    }
                    if (_combatExperience != null) CreditDamage(shooter, entity, owner, pending.Total, value);
                    _damage[id] = new(pending.Total + value, largest);
                    if (!allied && owner != 0 && entityOwnership.Owner != 0) _stances.RememberAttack(entity, source);
                }
            }
            int remaining = passengerOverride ?? weapon.PassengerDamage;
            if (remaining == 0 || _transport is null) return;
            foreach (var occupant in _transport.Passengers(entity))
            {
                var pending = _damage.GetValueOrDefault(occupant);
                int health = _entityHandles[_indices[occupant]].Get<HealthState>().Current;
                int dealt = (int)Math.Min(remaining, Math.Max(0, health - pending.Total));
                if (dealt > 0)
                {
                    var passenger = _entityHandles[_indices[occupant]];
                    int taken = TypeOf(passenger).Definition.DamageModifiers.Length == 0 ? dealt :
                        Math.Min(health - (int)pending.Total, (int)((long)dealt * DamagePercent(passenger, received: true) / 100));
                    if (_combatExperience != null) CreditDamage(shooter, passenger, owner, pending.Total, taken);
                    _damage[occupant] = pending with { Total = pending.Total + taken };
                }
                remaining -= dealt;
                if (!weapon.PassengerDamageSpill || remaining == 0) break;
            }
        }
    }
    public int WeaponCount => CountWeapons();
    public void CopyWeaponPoses(Span<WeaponPose> destination) => CopyWeaponPoses(destination, projectLaunchAim: false);

    internal void CopyWeaponPoses(Span<WeaponPose> destination, bool projectLaunchAim)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("An interrupted world cannot publish a frame.");
        if (destination.Length < WeaponCount) throw new ArgumentException("Destination is too small.", nameof(destination));
        int offset = 0;
        for (int i = 0; i < Count; i++)
        {
            ref var entity = ref _entityHandles[i];
            ref var combat = ref entity.Get<CombatState>();
            if (combat.Weapons.Length == 0) continue;
            var entityIdentity = entity.Get<EntityIdentity>();
            var type = projectLaunchAim ? TypeOf(entity) : null;
            ref var orders = ref entity.Get<OrderState>();
            for (int mount = 0; mount < combat.Weapons.Length; mount++)
            {
                var state = combat.Weapons[mount];
                destination[offset++] = new(entityIdentity.Id, mount, state.PreviousFacing, state.Facing, state.Animation, state.ReadyTick, state.BurstRemaining, state.Target, state.AutoCast, state.FireAtTick > 0 || orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Ability && MountAbility(entityIdentity.Type, mount) == orders.ActiveOrder.Ability)
                {
                    WindupEndTick = state.FireAtTick, Reloading = Tick < state.ReadyTick, NextOutlet = state.NextOutlet,
                    LaunchAim = type?.Weapons[mount].Weapon is
                        { Projectile: ProjectileKind.Cannon or ProjectileKind.Hitscan, Trajectory: ProjectileTrajectory.Arc or ProjectileTrajectory.Direct or ProjectileTrajectory.Planar } weapon
                        ? ProjectLaunchAim(entity, type, weapon, state.Target, orders) : null
                };
            }
        }
    }

    private WorldPosition? ProjectLaunchAim(Frent.Entity entity, UnitDefinition type, WeaponDefinition weapon, EntityId targetId, in OrderState orders)
    {
        WorldPosition? ground = null;
        int target = -1;
        if (targetId != default)
        {
            if (!_indices.TryGetValue(targetId, out target) || !IsOnMap(_entityHandles[target])) return null;
        }
        else if (orders is { HasOrder: true, OrderPhase: OrderPhase.Engaging, ActiveOrder: { Kind: UnitActionKind.ForceFire, Target.Value: 0 } })
            ground = ContactWeaponPoint(orders.ActiveOrder.Position, weapon);
        else return null;

        LaunchContacts(type, entity.Get<SpatialState>().Position, target, ground, out var muzzle, out var point);
        muzzle = WeaponMuzzle(muzzle, weapon, Airborne(entity));
        if (target >= 0) point = WeaponPoint(point, weapon, Airborne(_entityHandles[target]));
        return weapon.LaunchTangent(muzzle, point);
    }
    private void WriteWeapons(BinaryWriter writer, Frent.Entity entity)
    {
        ref var entityCombat = ref entity.Get<CombatState>();
        writer.Write(entityCombat.Weapons.Length);
        var mounts = TypeOf(entity).Weapons;
        for (int i = 0; i < entityCombat.Weapons.Length; i++)
        {
            var state = entityCombat.Weapons[i];
            writer.Write(state.Target.Value); writer.Write(state.ChargingTarget.Value); writer.Write(state.ReadyTick); writer.Write(state.FireAtTick); writer.Write(state.BurstRemaining); writer.Write(state.AutoCast);
            writer.Write(state.Facing.X); writer.Write(state.Facing.Y); writer.Write(state.Animation.Animation); writer.Write(state.Animation.StartTick); writer.Write(state.Animation.DurationTicks);
            if (mounts[i].Outlets is { Count: > 0 }) writer.Write(state.NextOutlet);
        }
    }
}
