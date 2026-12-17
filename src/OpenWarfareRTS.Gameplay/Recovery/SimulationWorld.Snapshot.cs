using System.Security.Cryptography;
using System.Text;
using Frent;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private string? _snapshotOrigin;
    public const int MaximumSnapshotBytes = 64 * 1024 * 1024;

    /// <summary>A versioned canonical runtime snapshot taken on the world owner at a completed tick.</summary>
    public byte[] CaptureSnapshot(CancellationToken cancellationToken = default)
    {
        RequireCompletedBoundary(); CheckSnapshotMechanics();
        string hash = Report().StateHash;
        _snapshotOrigin ??= hash;
        int extensionVersion = _mechanics.Orbits is { ProjectileGravity: true } ? 37 :
            _types.Any(t => t.Veterancy != null || t.Definition.DamageModifiers.Length != 0) ? 36 :
            _types.Any(t => t.Weapons.Any(m => m.Weapon.Bonuses.Count != 0)) ? 35 :
            _types.Any(type => type.AltitudeSpan > 0) ? 34 :
            _aircraft.Any(id => _entityHandles[_indices[id]].Get<FlightState>().Delivery != null) ? 33 :
            _types.Any(type => type.Ammo is not null || type.Flight is not null) ? 32 :
            _sensors is not null ? 30 : HasAnchoredGroupState() ? 28 : _types.Any(type => type.Weapons.Any(mount => mount.Outlets is { Count: > 0 })) ? 27 :
            _types.Any(type => type.Locomotor.Drive.HasValue) ? DriveSnapshotVersion() :
            _projectiles.Any(shot => shot.LaunchSubmergence != 0) ? 24 :
            _types.Any(type => type.Abilities.Any(ability => ability.Kind == AbilityKind.ActiveSonar)) ? 23 :
            _types.Any(type => type.Abilities.Any(ability => ability.Kind == AbilityKind.Submerge)) ? 22 :
            HasDroneHangarState ? 20 : _groundMovement.HasBridgePassages ? 19 :
            _reconFields.Count != 0 || _reconCooldowns.Count != 0 ? 18 :
            _production.HasObjectRally(ExistingStorage) ? 17 :
            _projectiles.Any(shot => shot.Forced) ? 16 : OrderSnapshotVersion();
        int baseVersion = _escortReplacements.Count != 0 ? 13 :
            _aircraft.Any(id => _entityHandles[_indices[id]].Get<FlightState>().ServiceResume.HasValue) ? 12 :
            _projectiles.Any(shot => shot.Weapon.Interceptable is not null || shot.InterceptTarget != 0) ? 11 :
            _escortSorties.Count != 0 ? 10 : _escorts.Count != 0 ? 9 : HasGlobalMoveState() ? 8 : _transitTopology != 0 ? 7 : _underpassNavigation is not null ? 6 : _bridgeDecks.Count != 0 ? 5 : _projectiles.Any(shot => shot.LaunchAnchor.HasValue) ? 4 :
            _projectiles.Any(shot => shot.FanDirection != default) ? 3 :
            _projectiles.Any(shot => shot.Departure != default) ? 2 : 1;
        using var payload = new SnapshotBuffer(MaximumSnapshotBytes);
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, true))
        {
            writer.Write(_snapshotOrigin); writer.Write(hash);
            WriteRuntimeCore(writer);
            if (extensionVersion != 0) writer.Write(baseVersion);
            SnapshotState(new(null, writer, cancellationToken), baseVersion, extensionVersion);
        }
        if (payload.Length > MaximumSnapshotBytes) throw new InvalidDataException("Runtime snapshot exceeds 64 MiB.");
        using var output = new MemoryStream(); using var envelope = new BinaryWriter(output);
        envelope.Write("ORTS-RUNTIME"); envelope.Write(extensionVersion == 0 ? baseVersion : extensionVersion); envelope.Write((int)payload.Length);
        envelope.Write(SHA256.HashData(payload.GetBuffer().AsSpan(0, (int)payload.Length)));
        payload.WriteTo(output); return output.ToArray();
    }

    /// <summary>Creates and owns a fresh matching scenario; partial or mismatching worlds are disposed on failure.</summary>
    public static SimulationWorld RestoreSnapshot(ReadOnlySpan<byte> snapshot, Func<SimulationWorld> createWorld,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.Length > MaximumSnapshotBytes + 128) throw new InvalidDataException("Runtime snapshot byte budget exceeded.");
        using var stream = new MemoryStream(snapshot.ToArray(), false); using var reader = new BinaryReader(stream);
        // Fixed-size header avoids trusting a length-prefixed string from the network.
        if (!reader.ReadBytes(13).AsSpan().SequenceEqual(new byte[] { 12, (byte)'O', (byte)'R', (byte)'T', (byte)'S', (byte)'-', (byte)'R', (byte)'U', (byte)'N', (byte)'T', (byte)'I', (byte)'M', (byte)'E' }))
            throw new InvalidDataException("Unknown runtime snapshot format.");
        int version = reader.ReadInt32();
        if (version is < 1 or > 37) throw new InvalidDataException("Unknown runtime snapshot format.");
        int length = reader.ReadInt32(); byte[] digest = reader.ReadBytes(32);
        if (length < 130 || length > MaximumSnapshotBytes || length != stream.Length - stream.Position ||
            !CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(snapshot[^length..])))
            throw new InvalidDataException("Truncated or damaged runtime snapshot.");
        // Hash strings have exactly 64 ASCII bytes and a one-byte length prefix.
        string ReadHash() { if (reader.ReadByte() != 64) throw new InvalidDataException("Invalid snapshot hash."); string value = Encoding.ASCII.GetString(reader.ReadBytes(64)); if (value.Length != 64 || !value.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid snapshot hash."); return value; }
        string origin = ReadHash(), hash = ReadHash();
        SimulationWorld? world = null;
        try
        {
            world = createWorld(); world.RequireCompletedBoundary(); world.CheckSnapshotMechanics();
            if ((version >= 37) != (world._mechanics.Orbits is { ProjectileGravity: true }))
                throw new InvalidDataException("Snapshot projectile gravity mismatch.");
            if (version < 36 && world._types.Any(t => t.Veterancy != null || t.Definition.DamageModifiers.Length != 0))
                throw new InvalidDataException("Snapshot predates veterancy.");
            if (version < 32 && world._types.Any(type => type.Ammo is not null || type.Flight is not null))
                throw new InvalidDataException("This snapshot predates independent inventories and flight state.");
            if (world.Tick != 0 || world.Report().StateHash != origin) throw new InvalidDataException("Snapshot scenario, content or rules mismatch.");
            world.RestoreRuntimeCore(reader); world._snapshotOrigin = origin;
            int baseVersion = version >= 14 ? reader.ReadInt32() : version;
            if (baseVersion is < 1 or > 13) throw new InvalidDataException("Unknown base runtime snapshot format.");
            world.SnapshotState(new(reader, null, cancellationToken), baseVersion, version);
            if (stream.Position != stream.Length) throw new InvalidDataException("Trailing runtime snapshot bytes.");
            cancellationToken.ThrowIfCancellationRequested();
            if (world.Report().StateHash != hash) throw new InvalidDataException("Restored runtime state hash mismatch.");
            return world;
        }
        catch { world?.Dispose(); throw; }
    }

    private void CheckSnapshotMechanics()
    {
        if (_capture is { SupportsSnapshot: false } || _transport is { SupportsSnapshot: false } ||
            _construction is { SupportsSnapshot: false } || _navigation is { SupportsSnapshot: false } ||
            _endOfTick is not null and not IRuntimeSnapshotMechanic)
            throw new NotSupportedException("Custom stateful mechanics need their own runtime snapshot schema; replay recovery remains available.");
    }

    private int DriveSnapshotVersion()
    {
        for (int i = 0; i < Count; i++)
            if (_entityHandles[i].Get<MotionState>().Maneuver.Active) return 26;
        return 25;
    }

    private void SnapshotState(RuntimeArchive a, int version, int orderVersion)
    {
        RegisterSnapshotLayouts(a, version >= 8, version >= 12, orderVersion);
        if (_baseGrid is not null)
        {
            if (a.Reading) _baseGrid = _baseGrid.ReadRuntimeState(a.Reader!); else _baseGrid.WriteRuntimeState(a.Writer!);
            var grid = a.Reading ? _baseGrid.ReadRuntimeState(a.Reader!) : _navigation!.Grid;
            if (a.Reading) _navigation!.UpdateGrid(grid); else grid.WriteRuntimeState(a.Writer!);
        }
        a.Fields(this, "_orderGroupSequence", "_restrictPlayerCommands", "_nextProjectileId");
        if (orderVersion >= 18) a.Fields(this, "_reconFields", "_reconCooldowns");
        _groundMovement.SnapshotGroup(a);
        if (_mechanics.Victory != null) SnapshotVictory(a);
        a.Fields(this, "_teams", "_fieldDeployment", "_transformations");
        _economy.Snapshot(a); _production.Snapshot(a); _capture?.Snapshot(a); a.Custom(_endOfTick); _construction?.Snapshot(a); _transport?.Snapshot(a);
        var actors = a.Reading ? [] : _entityHandles.AsSpan(0, Count).ToArray().OrderBy(e => e.Get<EntityIdentity>().Id.Value).ToArray();
        int count = a.Count(Count);
        if (a.Reading)
        {
            _unitTraits?.BeginRestore();
            _motion?.Clear(0); _combatIndex?.Clear(0); _airIndex?.Clear(0);
            _capture?.BeginSnapshotRestore();
            _footprints.Clear(); _supplyMines.Clear(); _containerSources.Clear(); _supplyDepots.Clear(); _laneDepots.Clear(); _upgradeProjects.Clear();
            _ammoPolicies.Clear(); _ammoSuppliers.Clear(); _policyOrder = _supplierOrder = null;
            _aircraft.Clear(); _airbases.Clear(); _flightOrder = null;
            _escorts.Clear(); _droneControllers.Clear(); _escortsNeedDeployment = false;
            _escortSorties.Clear();
            _transitEndpoints.Clear();
        }
        uint previousId = 0;
        for (int i = 0; i < count; i++)
        {
            Entity entity = a.Reading ? default : actors[i];
            var identity = a.Value(a.Reading ? default : entity.Get<EntityIdentity>());
            int rotation = a.Value(a.Reading ? 0 : RotationOf(entity));
            if (a.Reading)
            {
                if (identity.Id.Value <= previousId) throw new InvalidDataException("Actor IDs must be strictly increasing.");
                previousId = identity.Id.Value;
                ValidateType(identity.Type);
                if (rotation is < 0 or > 3) throw new InvalidDataException("Invalid actor orientation.");
                ReserveRestoredEntityId(identity.Id);
                Spawn(identity.Type, default, id: identity.Id, quarterTurns: rotation, notifyTraits: false);
                entity = _entityHandles[_indices[identity.Id]];
            }
            a.Component<SpatialState>(entity); a.Component<HealthState>(entity); a.Component<OrderState>(entity);
            if (a.Reading && !_stances.Contains(entity.Get<OrderState>().Stance))
                throw new InvalidDataException("Unknown combat stance.");
            a.Component<MotionState>(entity); GroundMovement.SnapshotAgent(a, entity, version >= 8); a.Component<CombatState>(entity);
            if (a.Reading && orderVersion >= 27)
            {
                var mounts = _types[identity.Type].Weapons;
                var channels = entity.Get<CombatState>().Weapons;
                if (channels.Length != mounts.Count) throw new InvalidDataException("Invalid weapon state count.");
                for (int mount = 0; mount < channels.Length; mount++)
                    if ((uint)channels[mount].BurstRemaining >= mounts[mount].Weapon.Burst ||
                        (uint)channels[mount].NextOutlet >= Math.Max(1, mounts[mount].Outlets?.Count ?? 0))
                        throw new InvalidDataException("Invalid weapon burst or outlet.");
            }
            if (a.Reading && orderVersion >= 25)
            {
                var drive = _types[identity.Type].Locomotor.Drive;
                var motion = entity.Get<MotionState>();
                bool validManeuver = motion.Maneuver.Active && drive is { StartTurnRadius: > 0 } arc
                    ? motion.Maneuver is { Current: { Distance: > 0, Turn: -1 or 1 }, BlockedTicks: 0 } &&
                        motion.Maneuver.Next == default && motion.Maneuver.Last == default &&
                        motion.Maneuver.Current.Distance <= (arc.ArcOnCourseChange ? DriveLeg.MaximumArcDistance : DriveLeg.MaximumDistance)
                    : motion.Maneuver.IsValid && (!motion.Maneuver.Active || drive?.ReverseSpeed > 0);
                if (motion.DriveSpeed < -(drive?.ReverseSpeed ?? 0) || motion.DriveSpeed > (drive?.ForwardSpeed ?? 0) ||
                    motion.DriveBackoff < 0 || motion.DriveBackoff > (drive?.ReverseApproachDistance ?? 0) ||
                    !validManeuver)
                    throw new InvalidDataException("Invalid drive state.");
            }
            a.Component<PresentationState>(entity); a.Component<OwnershipState>(entity); a.Component<ProducerState>(entity);
            a.Component<FlightState>(entity);
            if (_types[identity.Type].Veterancy is { } veterancy)
            {
                ref var experience = ref entity.Get<ExperienceState>();
                if (a.Reading) experience.Read(a.Reader!, veterancy);
                else experience.Write(a.Writer!);
            }
            if (entity.Has<AmmoState>())
            {
                entity.Get<AmmoState>().Archive(a);
                var service = entity.Get<AmmoServiceState>();
                service.ReloadWork = a.Value(service.ReloadWork);
                service.RequestedAt = a.Value(service.RequestedAt);
                service.Supplier = new(a.Value(service.Supplier.Value));
                if (service.ReloadWork < 0 || service.RequestedAt < 0 || service.RequestedAt > Tick ||
                    service.Requested && _types[identity.Type].OnAmmoDepleted == AmmoDepletion.None ||
                    !service.Requested && service.Supplier != default)
                    throw new InvalidDataException("Invalid ammo service state.");
            }
            a.Component<TruckState>(entity); a.Component<MineState>(entity); a.Component<UpgradeState>(entity);
            if (entity.Has<LaneState>())
            {
                a.Component<LaneState>(entity);
                var lane = entity.Get<LaneState>();
                if (!lane.Valid(Tick)) throw new InvalidDataException("Invalid drive-through lane.");
            }
            if (entity.Has<ContainerState>())
            {
                a.Component<ContainerState>(entity);
                var state = entity.Get<ContainerState>();
                var spec = _types[identity.Type].Supply!.Container!;
                if ((uint)state.Production > spec.ProductionTicks || (uint)state.Loading >= spec.LoadTicks ||
                    (state.Loader == default) != (state.Loading == 0) || state.Expires < 0 ||
                    (spec.LifetimeTicks > 0 ? state.Expires <= Tick : state.Expires != 0))
                    throw new InvalidDataException("Invalid supply container state.");
            }
            if (orderVersion >= 21 && entity.Has<SubmergenceState>())
            {
                ref var submergence = ref entity.Get<SubmergenceState>();
                submergence.Diving = a.Value(submergence.Diving);
                if (orderVersion >= 22)
                {
                    submergence.StartTick = a.Value(submergence.StartTick);
                    submergence.StartDepth = a.Value(submergence.StartDepth);
                    if (submergence.StartTick < 0 || submergence.StartTick > Tick ||
                        (uint)submergence.StartDepth > submergence.Duration)
                        throw new InvalidDataException("Invalid submarine depth or transition tick.");
                }
                else submergence.StartDepth = submergence.Diving ? submergence.Duration : 0;
                if (orderVersion >= 23) submergence.ActiveSonar = a.Value(submergence.ActiveSonar);
            }
            _economy.SnapshotEntity(a, entity);
            _capture?.SnapshotEntity(a, entity);
            _transport?.SnapshotEntity(a, entity);
            _construction?.SnapshotEntity(a, entity);
            if (a.Reading) _unitTraits?.ReadState(a.Reader!, new(identity.Id, identity.Type, entity.Get<OwnershipState>().Owner), Tick);
            else _unitTraits?.WriteState(a.Writer!, identity.Id, identity.Type);
            if (a.Reading && entity.Has<UpgradeState>() && entity.Get<UpgradeState>().Project >= 0) _upgradeProjects.Add(identity.Id.Value);
        }
        a.Fields(this, "_airSlots", "_runways");
        int shots = a.Count(_projectiles.Count);
        if (a.Reading) { _projectiles.Clear(); _guidedInterceptors = 0; _refreshInterceptableShots = true; }
        long previousProjectile = 0;
        for (int i = 0; i < shots; i++)
        {
            var shot = a.Value(a.Reading ? default : _projectiles[i]);
            if (version >= 2) shot.Departure = a.Value(shot.Departure);
            if (version >= 3) shot.FanDirection = a.Value(shot.FanDirection);
            if (version >= 4) shot.LaunchAnchor = a.Value(shot.LaunchAnchor);
            if (version >= 11) { shot.Health = a.Value(shot.Health); shot.InterceptTarget = a.Value(shot.InterceptTarget); }
            if (orderVersion >= 16) shot.Forced = a.Value(shot.Forced);
            if (orderVersion >= 35)
            {
                shot.DamageOverride = a.Value(shot.DamageOverride);
                if (shot.DamageOverride is < 0 or > 10_000_000) throw new InvalidDataException("Invalid projectile damage.");
            }
            if (orderVersion >= 36)
            {
                shot.Gunner = a.Value(shot.Gunner);
                shot.PassengerOverride = a.Value(shot.PassengerOverride);
                if (shot.PassengerOverride is < 0 or > 10_000_000) throw new InvalidDataException("Invalid passenger damage.");
            }
            if (orderVersion >= 37)
            {
                shot.GravityVelocity = a.Value(shot.GravityVelocity);
                shot.GravityOffset = a.Value(shot.GravityOffset);
            }
            if (orderVersion >= 24) shot.LaunchSubmergence = a.Value(shot.LaunchSubmergence);
            if (a.Reading)
            {
                ValidateType(shot.UnitType);
                if ((uint)shot.Mount >= _types[shot.UnitType].Weapons.Count || shot.Id <= previousProjectile || shot.Id >= _nextProjectileId)
                    throw new InvalidDataException("Invalid projectile mount or sequence.");
                shot.Weapon = _types[shot.UnitType].Weapons[shot.Mount].Weapon;
                previousProjectile = shot.Id;
                if (shot.Weapon.Interceptable is { } profile ? shot.Health <= 0 || shot.Health > profile.Health : shot.Health != 0)
                    throw new InvalidDataException("Invalid interceptable projectile health.");
                if (shot.InterceptTarget < 0 || shot.InterceptTarget >= shot.Id || shot.InterceptTarget != 0 && !shot.Weapon.TrackRadar)
                    throw new InvalidDataException("Invalid interception target.");
                if (shot.InterceptTarget != 0) _guidedInterceptors++;
                if (shot.Forced && (shot.Target == default || shot.InterceptTarget != 0 || shot.Weapon.Effect != WeaponEffect.Damage))
                    throw new InvalidDataException("Invalid forced projectile target.");
                if (shot.Departure != default && (shot.Departure.Tick != shot.BornTick || shot.Departure.Source != shot.Source))
                    throw new InvalidDataException("Projectile departure does not match the active shot.");
                if (shot.LaunchAnchor is { } launch && (shot.Departure == default || launch.Distance < 1))
                    throw new InvalidDataException("Invalid projectile launch anchor.");
                _projectiles.Add(shot);
            }
        }
        bool grants = a.Value(_conditionGrants is not null);
        if (grants) { _conditionGrants ??= new(); _conditionGrants.Snapshot(a); } else if (a.Reading) _conditionGrants = null;
        _navigation?.Snapshot(a); _fog?.Snapshot(a); _sensors?.Snapshot(a, orderVersion);
        if (version >= 5) SnapshotBridges(a, orderVersion >= 19);
        if (version == 6 || version >= 7 && _underpassNavigation is not null) SnapshotUnderpass(a);
        if (version >= 7) SnapshotTransit(a);
        if (version >= 9)
        {
            if (a.Reading) RestoreEscorts(a.Reader!); else WriteEscorts(a.Writer!);
        }
        if (version >= 10)
        {
            if (a.Reading) RestoreEscortSorties(a.Reader!); else WriteEscortSorties(a.Writer!);
        }
        if (version >= 13)
        {
            if (a.Reading) RestoreEscortReplacements(a.Reader!); else WriteEscortReplacements(a.Writer!);
        }
        if (orderVersion >= 20)
        {
            if (a.Reading) RestoreDroneHangars(a.Reader!); else WriteDroneHangars(a.Writer!);
        }
        if (orderVersion >= 28)
        {
            _navigation?.SnapshotAnchoredGroups(a);
            _underpassNavigation?.SnapshotAnchoredGroups(a);
        }
        if (a.Reading)
        {
            _production.InvalidateProducerOrder(); _economy.InvalidatePower(); _orderDirty = true;
            _visionSources.Clear(); _nextVisionSources.Clear(); _commandVision.Clear();
            RebuildMotionIndex();
            if (version >= 11) RestoreMunitionRadar();
        }
    }

    private bool HasAnchoredGroupState()
    {
        if (_navigation?.HasAnchoredGroups == true || _underpassNavigation?.HasAnchoredGroups == true) return true;
        for (int i = 0; i < Count; i++)
        {
            ref var orders = ref _entityHandles[i].Get<OrderState>();
            if (orders.ActiveOrder.GroupAnchor.HasValue || orders.SuspendedOrder?.GroupAnchor.HasValue == true ||
                orders.PendingOrders?.Any(order => order.GroupAnchor.HasValue) == true) return true;
        }
        return false;
    }

    private int OrderSnapshotVersion()
    {
        int version = 0;
        for (int i = 0; i < Count; i++)
        {
            ref var orders = ref _entityHandles[i].Get<OrderState>();
            if (orders.ActiveOrder.PatrolRoute is not null || orders.SuspendedOrder?.PatrolRoute is not null ||
                orders.PendingOrders?.Any(order => order.PatrolRoute is not null) == true)
                return 15;
            if (OrderHash.HasStanceState(orders)) version = 14;
        }
        return version;
    }

    private static void RegisterSnapshotLayouts(RuntimeArchive a, bool globalRoutes, bool serviceResume, int orderVersion)
    {
        a.Layout<EntityId>("Value"); a.Layout<EntityIdentity>("Id", "Type");
        a.Layout<WorldPosition>("X", "Y", "Elevation"); a.Layout<FacingDirection>("X", "Y");
        a.Layout<AnimationPlayback>("Animation", "StartTick", "DurationTicks");
        a.Layout<SpatialState>("Position", "Previous"); a.Layout<HealthState>("Current"); a.Layout<OwnershipState>("Owner");
        if (orderVersion >= 26)
        {
            a.Layout<DriveLeg>("Distance", "Turn");
            a.Layout<DriveManeuver>("Current", "Next", "Last", "BlockedTicks");
            a.Layout<MotionState>("Target", "Moving", "MovementRemainder", "DriveSpeed", "DriveBackoff", "Maneuver");
        }
        else if (orderVersion == 25) a.LayoutOmitting<MotionState>(["Maneuver"], "Target", "Moving", "MovementRemainder", "DriveSpeed", "DriveBackoff");
        else a.LayoutOmitting<MotionState>(["DriveSpeed", "DriveBackoff", "Maneuver"], "Target", "Moving", "MovementRemainder");
        string[] order = ["Kind", "Position", "Target", "Group", "Cohort", "Ability", "ContactId", "BoardingRevision"];
        if (globalRoutes) order = [.. order, "GlobalRoute"];
        string[] patrol = ["PatrolRoute", "PatrolPoint"];
        if (orderVersion >= 15) order = [.. order, .. patrol];
        string[] omitted = globalRoutes ? [] : ["GlobalRoute"];
        if (orderVersion < 15) omitted = [.. omitted, .. patrol];
        if (orderVersion >= 28) order = [.. order, "GroupAnchor"];
        else omitted = [.. omitted, "GroupAnchor"];
        a.LayoutOmitting<UnitOrder>(omitted, order);
        string[] orders = ["ActiveOrder", "SuspendedOrder", "HasOrder", "AutoBuild", "OrderPhase", "PendingOrders", "CombatTarget", "OrderStarted"];
        string[] stanceFields = ["Stance", "DefenseOrigin", "LastAnchor", "Attackers", "ProtectedAttackers"];
        if (orderVersion >= 14) a.Layout<OrderState>([.. orders, .. stanceFields]);
        else a.LayoutOmitting<OrderState>(stanceFields, orders);
        a.Layout<AttackerMemory>("LastHit", "LastContact");
        string[] weapons = ["Target", "ChargingTarget", "ReadyTick", "FireAtTick", "BurstRemaining", "AutoCast", "PreviousFacing", "Facing", "Animation"];
        if (orderVersion >= 27) a.LayoutOmitting<WeaponState>(["Aiming"], [.. weapons, "NextOutlet"]);
        else a.LayoutOmitting<WeaponState>(["Aiming", "NextOutlet"], weapons);
        a.Layout<CombatState>("Weapons", "WeaponReadyTick");
        a.Layout<PresentationState>("VisualStates", "BodyFacing", "PreviousBodyFacing", "WeaponFacing", "PreviousWeaponFacing", "BodyAnimation", "WeaponAnimation", "BodyAnimationOverride", "HasAim", "AimPoint", "AimEntity");
        if (orderVersion >= 18) a.Layout<ReconField>("Id", "Owner", "Position", "Radius", "Expires");
        if (orderVersion >= 17) a.Layout<ProducerState>("Queues", "HasRally", "Rally", "RallyTarget");
        else a.LayoutOmitting<ProducerState>(["RallyTarget"], "Queues", "HasRally", "Rally");
        a.Layout<ProductionTask>("Id", "Product", "Progress", "Paid", "Remainder", "Payer", "Repeat", "Ready", "Blocked");
        string[] flight = ["Phase", "Heading", "Speed", "Base", "Slot", "ReturnRequested", "LandRequested",
            "MovementRequested", "RunwayReserved", "TaxiToParking", "BoardingRevision", "WorkTarget", "WorkStart", "WorkAnchor",
            "WorkingTick", "LandingPoint", "ExitPoint", "RequestTick", "RetryTick"];
        if (serviceResume) flight = [.. flight, "ServiceResume"];
        if (orderVersion >= 33)
        {
            a.Layout<DeliveryFlight>("Terminal", "Order", "Queue", "Origin", "Pad", "Duration", "Time", "Heading");
            flight = [.. flight, "Delivery"];
        }
        if (orderVersion >= 34) flight = [.. flight, "LowerFlight", "Descent"];
        a.LayoutOmitting<FlightState>(new[] { "ServiceResume", "Delivery", "LowerFlight", "Descent" }.Except(flight).ToArray(), flight);
        a.Layout<TruckState>("Automatic", "Returning", "Mine", "Depot", "Station", "Cargo", "Arrival"); a.Layout<MineState>("Remaining");
        a.Layout<LaneState>("Active", "Direction", "Admitted", "LastTruck", "Started", "LastDirection");
        a.Layout<ContainerState>("Production", "Loader", "Loading", "Expires");
        a.Layout<UpgradeState>("Completed", "Project", "Work", "Support", "Payer");
        a.Layout<ProjectileDeparture>("Tick", "Source", "Origin", "BodyFacing", "MountFacing");
        a.Layout<ProjectileLaunch>("Origin", "Distance", "Observers");
        a.LayoutOmitting<ProjectileState>(["GravityVelocity", "GravityOffset", "Weapon", "Departure", "FanDirection", "LaunchAnchor", "Health", "InterceptTarget", "Forced", "LaunchSubmergence", "DamageOverride", "PassengerOverride", "Gunner"], "Id", "BornTick", "Source", "Target", "Owner", "UnitType", "Mount", "Remaining", "InitialDistance", "Previous", "Position", "Destination", "Hover", "LaunchElevation");
        a.Layout<TransformationClip>("Animation", "Ticks", "Facing"); a.Layout<TransformationRecipe>("Target", "Before", "After", "AllowRotation");
        a.Layout<PendingTransformation>("Recipe", "Position", "Turns", "MoveAfter", "Phase", "UntilTick", "LastProgress", "NextClearance", "LastPosition");
    }
}
