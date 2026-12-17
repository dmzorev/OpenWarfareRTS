using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly SensorState? _sensors;
    private readonly Dictionary<EntityId, (WorldPosition Position, long StoppedAt)> _fieldDeployment = [];
    private readonly List<(uint Owner, WorldPosition Position, int Jam, int Stealth)> _sensorFields = [];

    private EmitterVisual ReadEmitterVisual(Frent.Entity entity)
    {
        var id = entity.Get<EntityIdentity>().Id;
        var definition = TypeOf(entity).Sensors;
        if (definition is null || !_fieldDeployment.TryGetValue(id, out var state) || !IsOnMap(entity) || IsConstructing(entity)) return default;
        var spatial = entity.Get<SpatialState>();
        return new(HasEquipment(entity, definition.JamEquipment) ? definition.JamRange : 0, definition.StealthRange, state.StoppedAt, definition.DeployTicks,
            spatial.Previous != spatial.Position, definition.StealthRange > 0);
    }

    private bool IsOpticallyConcealed(Frent.Entity entity) => _sensors is { } sensors && IsOnMap(entity) &&
        !SignatureDetected(sensors, entity, sensors.Visual, sensors.Optical, []);

    private void RefreshSensorFields()
    {
        _sensorFields.Clear();
        for (int i = 0; i < Count; i++)
        {
            var entity = _entityHandles[i];
            var profile = TypeOf(entity).Sensors;
            if (profile is null || profile.JamRange == 0 && profile.StealthRange == 0) continue;
            var id = entity.Get<EntityIdentity>().Id;
            int jam = HasEquipment(entity, profile.JamEquipment) ? profile.JamRange : 0;
            if (!IsOnMap(entity) || IsConstructing(entity) || jam == 0 && profile.StealthRange == 0)
            { _fieldDeployment.Remove(id); continue; }
            uint owner = entity.Get<OwnershipState>().Owner;
            if (owner == 0) continue;
            var position = entity.Get<SpatialState>().Position;
            if (!_fieldDeployment.TryGetValue(id, out var prior) || prior.Position != position)
                prior = (position, Tick);
            _fieldDeployment[id] = prior;
            int stealth = Tick - prior.StoppedAt >= profile.DeployTicks ? profile.StealthRange : 0;
            _sensorFields.Add((owner, position, jam, stealth));
        }
    }

    private bool FieldSuppresses(Frent.Entity target, string channel, bool detectsStealth) =>
        FieldSuppresses(target.Get<OwnershipState>().Owner, target.Get<SpatialState>().Position, channel, detectsStealth);

    private bool FieldSuppresses(uint owner, WorldPosition p, string channel, bool detectsStealth)
    {
        foreach (var field in _sensorFields)
        {
            if (owner != field.Owner) continue;
            int radius = channel == "radar" ? field.Jam : channel == SensorDefinition.Optical && !detectsStealth ? field.Stealth : 0;
            if (radius == 0) continue;
            long dx = (long)p.X - field.Position.X, dy = (long)p.Y - field.Position.Y;
            if (dx * dx + dy * dy <= (long)radius * radius) return true;
        }
        return false;
    }

    internal bool UsesSensors => _sensors is not null;
    internal IReadOnlyList<uint> ObservationPlayers => _sensors?.Players ?? _fog?.Players ?? Array.Empty<uint>();

    /// <summary>Grants or suppresses a catalogued signature on the simulation owner thread. Zero duration is permanent.</summary>
    public long GrantSignature(EntityId target, string signature, bool suppress = false, int durationTicks = 0) =>
        AddSensorGrant(target, signature, suppress, null, durationTicks);

    /// <summary>Adds an independent requirement for observing the target through a channel.</summary>
    public long GrantConcealment(EntityId target, ConcealmentDefinition concealment, int durationTicks = 0)
    {
        ArgumentNullException.ThrowIfNull(concealment);
        if (concealment.Condition is not null)
            throw new ArgumentException("Configure named condition requirements on the sensor recipe.", nameof(concealment));
        return AddSensorGrant(target, null, false, concealment, durationTicks);
    }

    private long AddSensorGrant(EntityId target, string? signature, bool suppress, ConcealmentDefinition? concealment, int durationTicks)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("Incomplete world.");
        if (_sensors is not { } sensors) throw new InvalidOperationException("This world has no sensor recipes.");
        ArgumentOutOfRangeException.ThrowIfNegative(durationTicks);
        if (!_indices.ContainsKey(target)) throw new ArgumentException("Unknown target.", nameof(target));
        int signal = signature is null ? -1 : sensors.NameId(signature);
        if (signal == -1 && concealment is null) throw new ArgumentNullException(nameof(signature));
        var gate = concealment is null ? (SensorState.Concealment?)null : sensors.Compile(concealment);
        long expiresAt = durationTicks == 0 ? long.MaxValue : checked(Tick + durationTicks);
        long token = checked(sensors.NextGrant++);
        if (!sensors.Grants.TryGetValue(target, out var grants)) sensors.Grants.Add(target, grants = []);
        grants.Add(new(token, expiresAt, signal, suppress, gate));
        return token;
    }

    public bool RevokeSensorGrant(EntityId target, long token)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("Incomplete world.");
        if (_sensors is not { } sensors || !sensors.Grants.TryGetValue(target, out var grants)) return false;
        int index = grants.FindIndex(g => g.Token == token);
        if (index < 0) return false;
        grants.RemoveAt(index);
        if (grants.Count == 0) sensors.Grants.Remove(target);
        return true;
    }

    private bool SignatureDetected(SensorState sensors, Frent.Entity entity, int signature, int channel, ReadOnlySpan<int> counters)
    {
        var identity = entity.Get<EntityIdentity>();
        var recipe = sensors.Recipes[identity.Type];
        bool present = Array.BinarySearch(recipe.Signatures, signature) >= 0 ||
            signature == sensors.RadarAir && Airborne(entity);
        if (sensors.Grants.TryGetValue(identity.Id, out var grants))
        {
            foreach (var grant in grants)
            {
                if (grant.Signature != signature) continue;
                if (grant.Suppress) return false;
                present = true;
            }
        }
        if (!present) return false;
        bool counter = sensors.Names.TryGetValue("stealth", out int stealth) && counters.Contains(stealth);
        if (FieldSuppresses(entity, channel == sensors.Optical ? SensorDefinition.Optical :
            sensors.Names.TryGetValue("radar", out int radar) && channel == radar ? "radar" : "", counter)) return false;
        foreach (var (gate, condition) in recipe.Concealments)
            if (gate.Channel == channel && !counters.Contains(gate.Counter) && Applies(gate, entity) && AllowsCondition(entity, condition)) return false;
        if (grants is not null)
            foreach (var grant in grants)
                if (grant.Concealment is { } gate && gate.Channel == channel && !counters.Contains(gate.Counter) && Applies(gate, entity)) return false;
        return true;
    }

    private bool Applies(SensorState.Concealment gate, Frent.Entity entity) =>
        gate.Terrain is not byte terrain || NavigationGrid is { } grid && GroundContact(entity) &&
        grid.TerrainAt(entity.Get<SpatialState>().Position) == terrain;

    private LiveObservationFields? OrdinaryObservation(uint viewer, Frent.Entity entity)
    {
        // Direct recon identifies a tracked target just like vision from an observer.
        if (ReconDetects(viewer, entity) && TypeOf(entity).TerrainSeeker is null && !IsSubmerged(entity))
            return LiveObservationFields.All;
        if (!InOpticalCoverage(viewer, entity)) return null;
        if (_sensors is { } sensors && !IsBridge(entity.Get<EntityIdentity>().Id) &&
            !SignatureDetected(sensors, entity, sensors.Visual, sensors.Optical, [])) return null;
        return LiveObservationFields.All;
    }

    internal LiveObservationFields? ModelObservation(uint viewer, EntityId id)
    {
        if (!TryGetEntity(id, out var entity)) return null;
        if ((InTransit(id) || IsDockedDrone(id)) && entity.Get<OwnershipState>().Owner != viewer) return null;
        if (ObservationPlayers.Count == 0) return LiveObservationFields.All;
        if (_sensors is { } sensors)
        {
            int player = sensors.PlayerSlot(viewer);
            if (player < 0) return null;
            if (entity.Get<OwnershipState>().Owner == viewer || OwnsUpgradeProject(entity, viewer)) return LiveObservationFields.All;
            if (!IsOnMap(entity)) return null;
            var ordinary = OrdinaryObservation(viewer, entity);
            if (sensors.Current.TryGetValue(new(player, id), out var observation) && observation.Display == SensorDisplay.Visible)
                return (ordinary ?? LiveObservationFields.None) | observation.Fields;
            return ordinary;
        }
        if (_fog!.PlayerSlot(viewer) < 0) return null;
        return entity.Get<OwnershipState>().Owner == viewer || OwnsUpgradeProject(entity, viewer) || IsOnMap(entity) && (ReconDetects(viewer, entity) || InOpticalCoverage(viewer, entity))
            ? LiveObservationFields.All : null;
    }

    private void RefreshSensors(CancellationToken cancellationToken)
    {
        RefreshInterceptionIndex();
        _projectileRadar.Clear();
        if (_sensors is not { } sensors) return;
        _radarLevels.Clear();
        sensors.Pending.Clear();
        sensors.Targets.Clear();
        bool builtIndex = false;
        for (int i = 0; i < Count; i++)
        {
            var source = _entityHandles[i];
            var recipe = sensors.Recipes[source.Get<EntityIdentity>().Type];
            if (recipe.Detectors.Length == 0 || !IsOnMap(source) || IsConstructing(source)) continue;
            int player = sensors.PlayerSlot(source.Get<OwnershipState>().Owner);
            if (player < 0) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (!builtIndex)
            {
                sensors.Index.Clear(Count);
                for (int j = 0; j < Count; j++)
                {
                    var target = _entityHandles[j];
                    if (!IsOnMap(target)) continue;
                    var id = target.Get<EntityIdentity>().Id;
                    sensors.Targets.Add(id);
                    sensors.Index.Add(id, target.Get<SpatialState>().Position, BodyShape.None);
                }
                builtIndex = true;
            }
            var from = source.Get<SpatialState>().Position;
            foreach (var detector in recipe.Detectors)
            {
                if (!HasEquipment(source, detector.RequiredEquipment) || !AllowsCondition(source, detector.Condition)) continue;
                bool orbitalRadar = _mechanics.OrbitalSystemsKey != null && detector.Channel == sensors.BonusRadar;
                if (orbitalRadar && Systems(source.Get<EntityIdentity>().Id)?.RadarDisabled(Tick) == true) continue;
                ObserveMunitions(sensors, player, detector, from);
                long bins = 2L * detector.Range / 1024 + 3;
                var candidates = sensors.Targets;
                if (bins * bins <= 4L * candidates.Count)
                {
                    sensors.Index.Query(from, from, detector.Range, sensors.Candidates);
                    candidates = sensors.Candidates;
                }
                long rangeSquared = (long)detector.Range * detector.Range;
                foreach (var id in candidates)
                {
                    var target = _entityHandles[_indices[id]];
                    if (target.Get<OwnershipState>().Owner == sensors.Players[player]) continue;
                    var to = target.Get<SpatialState>().Position;
                    long dx = (long)from.X - to.X, dy = (long)from.Y - to.Y;
                    if (dx * dx + dy * dy > rangeSquared ||
                        BridgeOccludes(from, to) || Horizons?.Blocks(from,to) == true ||
                        detector.Channel == sensors.Optical && !InOpticalCoverage(sensors.Players[player], target) ||
                        !SignatureDetected(sensors, target, detector.Signature, detector.Channel, detector.Counters))
                        continue;
                    var key = new SensorState.Key(player, id);
                    if (orbitalRadar)
                    {
                        var mark = (sensors.Players[player], id);
                        long distance = ProjectileDistanceSquared(from, to, true);
                        if (distance > rangeSquared) continue;
                        int strength = distance <= rangeSquared / 9 ? 3 : distance <= rangeSquared / 3 ? 2 : 1;
                        _radarLevels[mark] = Math.Min(3, _radarLevels.GetValueOrDefault(mark) + strength);
                    }
                    var result = new SensorState.Observation(detector.Display, detector.Fields, detector.Channel == sensors.BonusRadar);
                    if (sensors.Pending.TryGetValue(key, out var prior))
                        result = new(prior.Display > result.Display ? prior.Display : result.Display, prior.Fields | result.Fields, prior.Radar || result.Radar);
                    sensors.Pending[key] = result;
                }
            }
        }
        (sensors.Current, sensors.Pending) = (sensors.Pending, sensors.Current);
        RememberBuildings(sensors);
        ResolveContacts(sensors);
    }

    private void RememberBuildings(SensorState sensors)
    {
        for (int i = 0; i < Count; i++)
        {
            var entity = _entityHandles[i];
            var type = TypeOf(entity);
            if (type.Movable || type.Footprint is not { TargetBounds.Count: > 0 } || !IsOnMap(entity) || IsConstructing(entity)) continue;
            var identity = entity.Get<EntityIdentity>();
            for (int p = 0; p < sensors.Players.Count; p++)
            {
                uint viewer = sensors.Players[p];
                if (entity.Get<OwnershipState>().Owner == viewer)
                { sensors.Buildings.Remove(new(p, identity.Id)); continue; }
                if (ModelObservation(viewer, identity.Id).HasValue)
                    sensors.Buildings[new(p, identity.Id)] = new(entity.Get<SpatialState>().Position, identity.Type, RotationOf(entity), Tick,
                        entity.Get<OwnershipState>().Owner);
            }
        }
        foreach (var (key, memory) in sensors.Buildings)
        {
            uint viewer = sensors.Players[key.Player];
            if (ModelObservation(viewer, key.Entity).HasValue) continue;
            if (_fog is null || FullyObservedBuilding(viewer, memory))
                sensors.Buildings.Remove(key);
        }
    }

    private bool FullyObservedBuilding(uint viewer, SensorState.BuildingMemory memory)
    {
        var footprint = _types[memory.UnitType].WithRotation(memory.QuarterTurns).Footprint!;
        foreach (var bounds in footprint.TargetBounds)
        {
            var b = bounds.Translate(memory.Position);
            int left = Math.Max(0, b.MinX) / _fog!.CellSize, top = Math.Max(0, b.MinY) / _fog.CellSize;
            int right = (Math.Min(Width, b.MaxX) - 1) / _fog.CellSize, bottom = (Math.Min(Depth, b.MaxY) - 1) / _fog.CellSize;
            for (int y = top; y <= bottom; y++) for (int x = left; x <= right; x++)
                if (_fog.At(viewer, y * _fog.Columns + x) != CellVisibility.Visible) return false;
        }
        return true;
    }

    private void ResolveContacts(SensorState sensors)
    {
        sensors.ContactKeys.Clear();
        foreach (var key in sensors.Knowledge.Keys)
            if (!sensors.Current.ContainsKey(key)) sensors.Knowledge.Remove(key);
        sensors.Keys.Clear();
        sensors.Keys.AddRange(sensors.Current.Keys);
        sensors.Keys.Sort(static (a, b) => a.Player != b.Player ? a.Player.CompareTo(b.Player) : a.Entity.Value.CompareTo(b.Entity.Value));
        foreach (var key in sensors.Keys)
        {
            var entity = _entityHandles[_indices[key.Entity]];
            var observation = sensors.Current[key];
            bool optical = OrdinaryObservation(sensors.Players[key.Player], entity).HasValue;
            bool identified = optical || observation.Display >= SensorDisplay.Identified;
            if (!sensors.Knowledge.TryGetValue(key, out var knowledge))
                knowledge = new(checked(sensors.NextContact[key.Player]++), default, null, Tick, -1);
            int type = entity.Get<EntityIdentity>().Type;
            var classification = identified || observation.Display == SensorDisplay.Classified
                ? ClassifyContact(_types[type]) : knowledge.Anonymous
                    ? Airborne(entity) ? ContactClass.UnknownAir : ContactClass.Unknown
                    : knowledge.Class;
            if (_types[type].OrbitalCruise)
            {
                bool anonymous = classification is ContactClass.Unknown or ContactClass.UnknownAir or ContactClass.UnknownOrbital;
                if (_types[type].InOrbit(entity.Get<FlightState>().Descent) && Airborne(entity))
                    classification = anonymous ? ContactClass.UnknownOrbital : ContactClass.Orbital;
                else if (classification is ContactClass.Orbital or ContactClass.UnknownOrbital)
                    classification = anonymous ? ContactClass.UnknownAir : ClassifyContact(_types[type]);
            }
            int? knownType = identified ? type : classification == knowledge.Class ? knowledge.UnitType : null;
            sensors.Knowledge[key] = knowledge with
            {
                Position = entity.Get<SpatialState>().Position,
                ObservedTick = Tick,
                Class = classification,
                Team = optical || _mechanics.ColoredRadar ? entity.Get<OwnershipState>().Owner : knowledge.Team,
                UnitType = knownType,
                IdentifiedTick = identified ? Tick : knownType.HasValue ? knowledge.IdentifiedTick : -1
            };
            if (!knownType.HasValue && sensors.Buildings.TryGetValue(key, out var memory) &&
                memory.Position == sensors.Knowledge[key].Position)
                sensors.Knowledge[key] = sensors.Knowledge[key] with
                { UnitType = memory.UnitType, Class = ContactClass.Building, IdentifiedTick = memory.SeenTick,
                    Team = sensors.Knowledge[key].Team ?? memory.Team };
            sensors.ContactKeys.Add((key.Player, knowledge.Id), key);
        }
    }

    private static ContactClass ClassifyContact(UnitDefinition type)
    {
        if (type.Flight is { } flight)
        {
            if (flight.Categories.Names.Contains("drone")) return ContactClass.AirDrone;
            if (flight.Categories.Names.Contains("helicopter") || flight.ServiceType == "rotorcraft") return ContactClass.Helicopter;
            if (flight.Categories.Names.Contains("plane") || flight.Categories.Names.Contains("airplane") || flight.Mode == FlightMode.ForwardFlight) return ContactClass.Plane;
            return ContactClass.Aircraft;
        }
        if (type.Footprint is not null || type.Armor == "Building" || !type.Movable) return ContactClass.Building;
        if (type.TargetCategories.Names.Contains("ship")) return ContactClass.Ship;
        return type.Armor is null or "Living" ? ContactClass.Infantry : ContactClass.Vehicle;
    }

    private ContactKnowledge ObservedContact(SensorState sensors, SensorState.Key key)
    {
        var known = sensors.Knowledge[key];
        bool remembered = sensors.Buildings.TryGetValue(key, out var building) && known.Position == building.Position;
        return known with
        {
            RadarStyle = _mechanics.RadarStyle,
            IdentifiedBySensor = sensors.Current[key].Display >= SensorDisplay.Identified,
            MemoryId = remembered ? ContactKnowledge.MemoryBase + key.Entity.Value : 0,
            Team = known.Team ?? (remembered ? building.Team : null)
        };
    }

    private ContactKnowledge RememberedContact(SensorState.Key key, SensorState.BuildingMemory memory) =>
        new(0, memory.Position, memory.UnitType, memory.SeenTick, memory.SeenTick, ContactClass.Building)
        {
            RadarStyle = _mechanics.RadarStyle,
            MemoryId = ContactKnowledge.MemoryBase + key.Entity.Value,
            Team = memory.Team
        };

    private bool TryGetContact(uint viewer, long id, out ContactKnowledge knowledge) =>
        ResolveContact(viewer, id, out knowledge, out _);

    private bool ResolveContact(uint viewer, long id, out ContactKnowledge knowledge, out EntityId observed)
    {
        observed = default;
        knowledge = default;
        if (id >= MunitionContactBase) return MunitionContact(viewer, id, out knowledge);
        if (_sensors is not { } sensors) return false;
        int player = sensors.PlayerSlot(viewer);
        if (player < 0) return false;
        if (id >= ContactKnowledge.MemoryBase)
        {
            long value = id - ContactKnowledge.MemoryBase;
            if (value is <= 0 or > uint.MaxValue) return false;
            var key = new SensorState.Key(player, new((uint)value));
            if (!sensors.Buildings.TryGetValue(key, out var building)) return false;
            observed = key.Entity;
            knowledge = sensors.Knowledge.TryGetValue(key, out var live) && live.Position == building.Position
                ? ObservedContact(sensors, key) : RememberedContact(key, building);
            return true;
        }
        if (!sensors.ContactKeys.TryGetValue((player, id), out var track)) return false;
        observed = track.Entity;
        knowledge = ObservedContact(sensors, track);
        return true;
    }

    UnitDefinition IOrderActors.TypeAt(int index) => _types[index];

    bool IOrderActors.Locate(uint viewer, EntityId target, long reference, out ContactKnowledge contact, out EntityId visible)
    {
        visible = default;
        contact = default;
        if (_sensors is not { } sensors) return false;
        if (reference != 0)
        {
            if (!ResolveContact(viewer, reference, out contact, out target)) return false;
            if (target != default && IsVisible(viewer, target)) visible = target;
            return true;
        }
        var key = new SensorState.Key(sensors.PlayerSlot(viewer), target);
        if (sensors.Buildings.TryGetValue(key, out var building)) contact = RememberedContact(key, building);
        else if (sensors.Knowledge.TryGetValue(key, out var track) && track.UnitType.HasValue)
            contact = ObservedContact(sensors, key);
        else return false;
        return true;
    }

    internal void CopyContactPoses(int player, ReadOnlySpan<EntityPose> poses, List<ContactPose> destination)
    {
        destination.Clear();
        if (_sensors is not { } sensors) return;
        foreach (var (id, _) in _interceptableShots)
            if (MunitionContact(sensors.Players[player], MunitionContactBase + id, out var shot)) destination.Add(new(shot, null, null));
        foreach (var key in sensors.Keys)
        {
            if (key.Player != player || ModelObservation(sensors.Players[player], key.Entity).HasValue) continue;
            var pose = poses[_indices[key.Entity]];
            var fields = sensors.Current[key].Fields;
            destination.Add(new(ObservedContact(sensors, key),
                fields.HasFlag(LiveObservationFields.Health) ? pose.Health : null,
                fields.HasFlag(LiveObservationFields.States) ? pose.Presentation.States : null)
                { QuarterTurns = sensors.Buildings.TryGetValue(key, out var remembered) ? remembered.QuarterTurns : 0 });
        }
        foreach (var (key, memory) in sensors.Buildings.OrderBy(p => p.Key.Entity.Value))
        {
            if (key.Player != player || ModelObservation(sensors.Players[player], key.Entity).HasValue ||
                sensors.Current.ContainsKey(key) && sensors.Knowledge[key].Position == memory.Position) continue;
            destination.Add(new(RememberedContact(key, memory), null, null)
                { QuarterTurns = memory.QuarterTurns });
        }
    }
}
