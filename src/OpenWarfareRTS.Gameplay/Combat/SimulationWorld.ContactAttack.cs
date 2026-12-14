using Frent;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    // AttackMove only acquires current observations. An existing order can outlive
    // the track, but an empty remembered site must not attract new groups forever.
    bool IOrderWeapons.AcquireContact(int index, int range, out ContactKnowledge contact) =>
        AcquireContact(index, range, null, out contact);

    private bool AcquireContact(int index, int range, WeaponDefinition? weapon, out ContactKnowledge contact,
        WorldPosition? center = null, int guardRange = 0)
    {
        contact = default;
        if (_sensors is not { Knowledge.Count: > 0 } sensors || range <= 0) return false;
        var actor = _entityHandles[index];
        uint owner = actor.Get<OwnershipState>().Owner;
        int player = sensors.PlayerSlot(owner);
        if (player < 0) return false;
        var position = actor.Get<SpatialState>().Position;
        sensors.Index.Query(position, position, range, sensors.Candidates);
        long best = (long)range * range;
        foreach (var id in sensors.Candidates)
        {
            var key = new SensorState.Key(player, id);
            if (!sensors.Knowledge.TryGetValue(key, out var track) || track.Anonymous) continue;
            long distance = DistanceSquared(position, track.Position);
            if (distance > best || distance == best && contact.Id != 0 && track.Id >= contact.Id ||
                center is { } anchor && DistanceSquared(anchor, track.Position) > (long)guardRange * guardRange) continue;
            if (IsVisible(owner, id) || !TryGetGameplayOwner(id, out uint team) || team == 0 || AreAllied(owner, team)) continue;
            var mark = ObservedContact(sensors, key);
            if (weapon is null ? !HasContactWeapon(index, mark, inRange: true) :
                !CanEngageContact(index, weapon, mark) || !ContactInRange(index, mark.Position, weapon, out _)) continue;
            contact = mark;
            best = distance;
        }
        return contact.Id != 0;
    }

    private bool HasContactWeapon(int index, ContactKnowledge contact, bool inRange = false, bool outsideMinimum = false)
    {
        var actor = _entityHandles[index];
        var type = TypeOf(actor);
        int enabled = ActiveMounts(actor);
        var mounts = actor.Get<CombatState>().Weapons;
        for (int m = 0; m < type.Weapons.Count; m++)
        {
            var weapon = type.Weapons[m].Weapon;
            if ((enabled & (1 << m)) == 0 || !CanEngageContact(index, weapon, contact) ||
                MountAbility(actor.Get<EntityIdentity>().Type, m) >= 0 && !mounts[m].AutoCast) continue;
            if (weapon.Effect == WeaponEffect.Designate)
            {
                if (HasDesignator(actor, weapon)) return true;
                continue;
            }
            if (!inRange && (!outsideMinimum || weapon.MinRange == 0)) return true;
            bool canFire = ContactInRange(index, contact.Position, weapon, out bool tooClose);
            if (inRange ? canFire : !tooClose) return true;
        }
        if (_transport is { } transport)
            foreach (var passenger in transport.FiringPassengers(actor))
            {
                var controller = _entityHandles[_indices[passenger]];
                if (DesignationMount(controller) is { } marker && HasDesignator(controller, marker))
                    return true;
            }
        return false;

        bool HasDesignator(Entity controller, WeaponDefinition marker)
        {
            if (!CanEngageContact(index, marker, contact)) return false;
            long radius = DesignationRangeFor(index, controller, marker, contact: contact);
            return radius > 0 && (!inRange || DistanceSquared(actor.Get<SpatialState>().Position, contact.Position) <= radius * radius);
        }
    }

    private bool CanEngageContact(int index, WeaponDefinition weapon, ContactKnowledge contact) =>
        weapon.CanAttackContact(contact) && weapon.MatchesContactType(contact.UnitType is int type ? _types[type] : null) &&
        (contact.Class == ContactClass.Munition ? MunitionWeapon(weapon, contact.Id - MunitionContactBase) :
            !weapon.TrackRadar || TryRadarAircraft(index, contact.Id, weapon, out _));

    private bool ContactInRange(int index, WorldPosition point, WeaponDefinition weapon, out bool tooClose, WorldPosition? source = null)
    {
        var actor = _entityHandles[index];
        var from = source ?? actor.Get<SpatialState>().Position;
        if (weapon.Effect == WeaponEffect.Designate)
        {
            tooClose = false;
            long radius = OrderDesignationRange(index, weapon);
            return radius > 0 && DistanceSquared(from, point) <= radius * radius;
        }
        if (weapon.RequiredTerrain is byte terrain)
        {
            long distanceSquared = ProjectileDistanceSquared(from, point, spatial: true);
            tooClose = weapon.BelowMinimum(distanceSquared);
            return !tooClose && distanceSquared <= (long)weapon.Range * weapon.Range &&
                PointOnWeaponTerrain(from, terrain) && PointOnWeaponTerrain(point, terrain) &&
                SpatialTerrainHit(from, point, requiredTerrain: terrain) == 65537;
        }
        var muzzle = WeaponMuzzle(ObjectGeometry.ClosestPoint(TypeOf(actor), from, point) with { Elevation = from.Elevation },
            weapon, Airborne(actor));
        if (BridgeOccludes(from, point)) { tooClose = false; return false; }
        if (!weapon.HasFlightProfile) point = ContactWeaponPoint(point, weapon);
        bool spatial = !weapon.HasFlightProfile && (weapon.SpatialTrajectory || IsAircraft(actor) || _underpassNavigation is not null);
        long distance = ProjectileDistanceSquared(muzzle, point, spatial);
        tooClose = weapon.BelowMinimum(distance);
        return !tooClose && distance <= (long)weapon.Range * weapon.Range &&
            (weapon.HasFlightProfile || CombatTerrain() is not { } grid || (spatial ? SpatialTerrainClear(muzzle, point) : TerrainGeometry.Clear(grid, muzzle, point, 0)));
    }

    private WorldPosition ContactWeaponPoint(WorldPosition point, WeaponDefinition weapon) =>
        !weapon.RequiredTerrain.HasValue && (weapon.HasFlightProfile || TracesCliffRelief(weapon) || _underpassNavigation is not null) &&
            (uint)point.X <= Width && (uint)point.Y <= Depth
            ? WeaponPoint(point, weapon, point.Elevation > GroundHeight(point) + 256) : point;
}
