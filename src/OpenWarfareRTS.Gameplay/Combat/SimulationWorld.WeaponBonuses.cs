using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    // Do not infer a lock from optical vision, or grant vision by sharing a bonus.
    private bool AlliedRadarTrack(uint owner, EntityId target, long munition)
    {
        if (_sensors is not { } sensors || target == default && munition == 0) return false;
        for (int slot = 0; slot < sensors.Players.Count; slot++)
        {
            if (!AreAllied(owner, sensors.Players[slot])) continue;
            if (munition != 0 ? (_projectileRadar.GetValueOrDefault(munition) & (1UL << slot)) != 0 :
                sensors.Current.TryGetValue(new(slot, target), out var detection) && detection.Radar)
                return true;
        }
        return false;
    }

    private bool HostileJamming(uint owner, WorldPosition point)
    {
        foreach (var field in _sensorFields)
            if (field.Jam > 0 && !AreAllied(owner, field.Owner) &&
                DistanceSquared(field.Position, point) <= (long)field.Jam * field.Jam)
                return true;
        return false;
    }

    private WeaponModifiers ModifiersFor(int origin, WeaponDefinition weapon, int target = -1,
        ContactKnowledge? contact = null, bool rangeOnly = false)
    {
        var rules = weapon.Bonuses;
        if (rules.Count == 0) return default;
        var source = _entityHandles[origin];
        uint owner = source.Get<OwnershipState>().Owner;
        var victim = target >= 0 ? _entityHandles[target] : default;
        EntityId tracked = default;
        long munition = 0;
        TargetCategories categories;
        if (target >= 0)
        {
            tracked = victim.Get<EntityIdentity>().Id;
            categories = CategoriesOf(victim);
        }
        else if (contact is { } mark)
        {
            // Only use the published class and type. Never read movement or conditions behind fog.
            if (mark.Class == ContactClass.Munition) munition = mark.Id - MunitionContactBase;
            else if (mark.Id != 0 && _sensors is { } sensors &&
                sensors.ContactKeys.TryGetValue((sensors.PlayerSlot(owner), mark.Id), out var key)) tracked = key.Entity;
            categories = !mark.Orbital && mark.UnitType is int known
                ? _types[known].Flight?.Categories ?? _types[known].TargetCategories
                : WeaponDefinition.ContactCategories(mark.Class);
        }
        else categories = TargetCategories.Ground;

        WeaponModifiers result = default;
        bool? radar = null, sourceJammed = null, targetJammed = null;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (rangeOnly && rule.RangePercent == 100 ||
                rule.Targets != null && !rule.Targets.Intersects(categories) ||
                rule.SourceMoving is bool moving && source.Get<MotionState>().Moving != moving ||
                rule.TargetMoving is bool mobile && (target < 0 || victim.Get<MotionState>().Moving != mobile) ||
                !AllowsCondition(source, rule.SourceCondition) ||
                rule.TargetCondition != null && (target < 0 || !AllowsCondition(victim, rule.TargetCondition, RadarLevel(owner, tracked)))) continue;
            if (rule.RadarTracked is bool locked && (radar ??= AlliedRadarTrack(owner, tracked, munition)) != locked) continue;
            if (rule.SourceJammed is bool jammed &&
                (sourceJammed ??= HostileJamming(owner, source.Get<SpatialState>().Position)) != jammed) continue;
            if (rule.TargetJammed is bool protectedTarget && (target < 0 ||
                (targetJammed ??= HostileJamming(owner, victim.Get<SpatialState>().Position)) != protectedTarget)) continue;
            result.Add(rule);
        }
        return result;
    }
}
