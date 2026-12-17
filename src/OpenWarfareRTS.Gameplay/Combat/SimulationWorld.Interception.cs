using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const long MunitionContactBase = 1L << 62;
    private readonly Dictionary<long, int> _interceptableShots = [];
    private readonly Dictionary<long, ulong> _projectileRadar = [];
    private readonly MotionIndex _interceptionIndex = new(0);
    private readonly List<EntityId> _interceptionCandidates = [];
    private bool _refreshInterceptableShots;
    private int _guidedInterceptors;

    private void RefreshInterceptionIndex()
    {
        if (!_refreshInterceptableShots) return;
        _refreshInterceptableShots = false;
        _interceptionIndex.Clear(_interceptableShots.Count);
        _interceptableShots.Clear();
        for (int i = 0; i < _projectiles.Count; i++)
        {
            var shot = _projectiles[i];
            if (shot.Weapon.Interceptable is null) continue;
            _interceptableShots.Add(shot.Id, i);
            _interceptionIndex.Add(new((uint)i + 1), shot.Position, BodyShape.None);
        }
    }

    private void ObserveMunitions(SensorState sensors, int slot, SensorState.Detector detector, WorldPosition from)
    {
        if (_interceptableShots.Count == 0 || !sensors.Names.TryGetValue("radar", out int radar) || detector.Channel != radar) return;
        _interceptionIndex.Query(from, from, detector.Range, _interceptionCandidates);
        foreach (var token in _interceptionCandidates)
        {
            var shot = _projectiles[(int)token.Value - 1];
            var profile = shot.Weapon.Interceptable!;
            if (!sensors.Names.TryGetValue(profile.RadarSignature, out int signature) || signature != detector.Signature ||
                AreAllied(sensors.Players[slot], shot.Owner) || ProjectileDistanceSquared(from, shot.Position,Horizons != null) > (long)detector.Range * detector.Range ||
                Horizons?.Blocks(from,shot.Position) == true ||
                BridgeOccludes(from, shot.Position) || FieldSuppresses(shot.Owner, shot.Position, "radar", false)) continue;
            _projectileRadar[shot.Id] = _projectileRadar.GetValueOrDefault(shot.Id) | (1UL << slot);
        }
    }

    private void RestoreMunitionRadar()
    {
        RefreshInterceptionIndex();
        _projectileRadar.Clear();
        if (_interceptableShots.Count == 0 || _sensors is not { } sensors) return;
        RefreshSensorFields();
        for (int i = 0; i < Count; i++)
        {
            var source = _entityHandles[i];
            if (!IsOnMap(source) || IsConstructing(source) || Systems(source.Get<EntityIdentity>().Id)?.RadarDisabled(Tick) == true) continue;
            int slot = sensors.PlayerSlot(source.Get<OwnershipState>().Owner);
            if (slot < 0) continue;
            var position = source.Get<SpatialState>().Position;
            foreach (var detector in sensors.Recipes[source.Get<EntityIdentity>().Type].Detectors)
                if (HasEquipment(source, detector.RequiredEquipment) && AllowsCondition(source, detector.Condition)) ObserveMunitions(sensors, slot, detector, position);
        }
    }

    private bool ObservesMunition(uint owner, ProjectileState shot)
    {
        int slot = _sensors?.PlayerSlot(owner) ?? -1;
        return PointVisible(owner,shot.Position) ||
            (slot >= 0 && (_projectileRadar.GetValueOrDefault(shot.Id) & (1UL << slot)) != 0);
    }

    private bool MunitionContact(uint owner, long id, out ContactKnowledge contact)
    {
        contact = default;
        if (id < MunitionContactBase || !_interceptableShots.TryGetValue(id - MunitionContactBase, out int index)) return false;
        var shot = _projectiles[index];
        if (AreAllied(owner, shot.Owner) || !ObservesMunition(owner, shot)) return false;
        contact = new(id, shot.Position, null, Tick, -1, ContactClass.Munition)
            { Team = _mechanics.ColoredRadar ? shot.Owner : null };
        return true;
    }

    private bool MunitionWeapon(WeaponDefinition weapon, long id) => weapon.TrackRadar &&
        _interceptableShots.TryGetValue(id, out int index) && _projectiles[index].Weapon.Interceptable is { } profile &&
        weapon.CanTarget(profile.Categories) && weapon.Modifier(profile.Armor) > 0;

    private long AcquireMunition(int index, WeaponDefinition weapon, out WorldPosition point)
    {
        point = default;
        if (_interceptableShots.Count == 0) return 0;
        var actor = _entityHandles[index];
        var at = actor.Get<SpatialState>().Position;
        uint owner = actor.Get<OwnershipState>().Owner;
        long best = 0, distance = long.MaxValue;
        _interceptionIndex.Query(at, at, weapon.SearchRadius(weapon.AcquireRange), _interceptionCandidates);
        foreach (var token in _interceptionCandidates)
        {
            var shot = _projectiles[(int)token.Value - 1];
            long squared = ProjectileDistanceSquared(at, shot.Position, spatial: true);
            if (squared > distance || squared == distance && shot.Id > best || AreAllied(owner, shot.Owner) ||
                !MunitionWeapon(weapon, shot.Id) || !MunitionContact(owner, MunitionContactBase + shot.Id, out var mark) ||
                !weapon.CanAttackContact(mark) ||
                !ContactInRange(index, shot.Position, weapon, out _, contact: mark)) continue;
            best = shot.Id; distance = squared; point = shot.Position;
        }
        return best;
    }

    private bool RadarTracksAircraft(uint owner, EntityId id, SensorDisplay minimum) => _sensors is { } sensors &&
        sensors.Knowledge.ContainsKey(new(sensors.PlayerSlot(owner), id)) &&
        ObservedContact(sensors, new(sensors.PlayerSlot(owner), id)).Level >= minimum;

    private bool TryRadarAircraft(int origin, long contactId, WeaponDefinition weapon, out int aircraft)
    {
        aircraft = -1;
        uint owner = _entityHandles[origin].Get<OwnershipState>().Owner;
        return weapon.TrackRadar && _sensors is { } sensors &&
            sensors.ContactKeys.TryGetValue((sensors.PlayerSlot(owner), contactId), out var key) &&
            ValidTarget(origin, key.Entity, weapon, out aircraft, allowRadar: true) && Airborne(_entityHandles[aircraft]);
    }

    private void StepInterceptors()
    {
        if (_guidedInterceptors == 0) return;
        for (int i = 0; i < _projectiles.Count; i++)
        {
            StepCancellation.ThrowIfCancellationRequested();
            var shot = _projectiles[i];
            if (shot.InterceptTarget == 0 || shot.BornTick == Tick) continue;
            if (CurrentOrbits is not { Dynamic: true } || shot.BornTick == Tick) shot.Previous = shot.Position;
            if (!_interceptableShots.TryGetValue(shot.InterceptTarget, out int target) ||
                _projectiles[target].Health == 0 || !ObservesMunition(shot.Owner, _projectiles[target]))
            { shot.Remaining = 0; _projectiles[i] = shot; continue; }
            var victim = _projectiles[target];
            // Predict on a copy: several interceptors can test the same missile before it advances.
            var prediction = victim;
            var victimNext = victim.BornTick == Tick || !UpdateProjectileAim(ref prediction,out bool guided)
                ? victim.Position : ProjectileStep(ref prediction,guided);
            shot.Destination = victimNext;
            var next = ProjectileStep(ref shot,guided:true);
            int radius = victim.Weapon.Interceptable!.Radius;
            var relativeStart = new WorldPosition(shot.Position.X - victim.Position.X, shot.Position.Y - victim.Position.Y, shot.Position.Elevation - victim.Position.Elevation);
            var relativeEnd = new WorldPosition(next.X - victimNext.X, next.Y - victimNext.Y, next.Elevation - victimNext.Elevation);
            int hit = SpatialBoxHit(relativeStart, relativeEnd, new(-radius, -radius, radius, radius), -radius, radius);
            int terrain = SpatialTerrainHit(shot.Position, next);
            if (hit <= 65536 && hit < terrain)
            {
                var impact = SpatialInterpolate(shot.Position, next, hit);
                EmitEvent(new(Tick, WorldEventKind.ProjectileImpact, shot.Source, impact, shot.UnitType, Mount: shot.Mount,
                    SourcePosition: shot.Previous, ProjectileId: shot.Id) { Impact = new(impact, Airborne: true) });
                int damage = (int)Math.Min(int.MaxValue, (long)(shot.DamageOverride ?? shot.Weapon.Damage) * shot.Weapon.Modifier(victim.Weapon.Interceptable.Armor) / 100);
                victim.Health = Math.Max(0, victim.Health - damage);
                _projectiles[target] = victim;
                if (victim.Health == 0)
                    EmitEvent(new(Tick, WorldEventKind.ProjectileIntercepted, shot.Source, impact, shot.UnitType, Mount: shot.Mount,
                        ProjectileId: victim.Id, Owner: shot.Owner) { Impact = new(impact, Airborne: true) });
                shot.Remaining = 0;
            }
            else if (terrain <= 65536) shot.Remaining = 0;
            else
            {
                shot.Remaining -= Math.Max(1, ProjectileTravel(shot.Position, next, spatial: true));
                shot.Position = next;
            }
            _projectiles[i] = shot;
        }
    }
}
