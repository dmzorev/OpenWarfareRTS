using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class OrderTargets(IOrderView view)
{
    internal TransportRoster Transport => view.Transport;
    internal UnitDefinition Type(EntityPose actor) => view.Catalog.Units[actor.UnitType];
    internal bool Mobile(EntityPose actor) => Type(actor).Movable && !actor.Upgrade.Active;
    internal bool CanFollow(EntityPose actor, EntityPose target) => actor.Id != target.Id && target.Presentation.Owner != 0 &&
        Mobile(actor) && InRange(actor, target.Current);
    internal bool Enemy(EntityPose actor, uint owner) => actor.Presentation.Owner != 0 &&
        !view.Allied(actor.Presentation.Owner, owner) && Type(actor).Destruction != DestructionPolicy.Invulnerable;
    internal bool Attackable(EntityPose actor, uint owner) => Enemy(actor, owner) || view.Bridge(actor) && view.OpenBridge(actor.Id);
    internal bool Repairable(EntityPose actor, uint owner) => (actor.Presentation.Owner == owner || view.Bridge(actor)) &&
        actor.Health < Type(actor).MaxHealth;

    internal bool HasRepair(EntityPose actor, EntityPose? target = null)
    {
        foreach (var mount in Type(actor).Weapons)
            if (mount.Weapon.Effect == WeaponEffect.Repair && (target is not { } victim ||
                (view.Bridge(victim) || mount.Weapon.CanTarget(PoseTargetCategories(victim))) &&
                mount.Weapon.Modifier(Type(victim).Armor) > 0 && WeaponTerrainMatches(mount.Weapon, victim))) return true;
        return false;
    }

    internal bool Enabled(EntityPose actor, WeaponMountDefinition mount)
    {
        var abilities = Type(actor).Abilities;
        for (int i = 0; i < abilities.Count; i++)
        {
            var ability = abilities[i];
            if (ability.Kind == AbilityKind.Weapon && ability.Mount == mount.Id)
                return view.Mounted(actor, ability)?.AutoCast ?? ability.AutoCast;
        }
        return true;
    }

    internal bool Armed(EntityPose actor)
    {
        var type = Type(actor);
        if (type.Movable && actor.Upgrade.Active) return false;
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var mount = type.Weapons[i];
            if (type.MountEnabled(i, actor.Upgrade, actor.Submergence.Depth >= 0.75f) && Enabled(actor, mount) &&
                (mount.Weapon.Effect == WeaponEffect.Damage || actor.EscortArmed && mount.Weapon.Effect == WeaponEffect.Designate))
                return true;
        }
        if (type.TransportFor(actor.Upgrade.Completed) is not { FireFromInside: true }) return false;
        foreach (var cargo in view.Cargo)
            if (cargo.Carrier == actor.Id && Type(cargo).Weapons.Any(m => m.FireFromTransport &&
                (m.Weapon.Effect == WeaponEffect.Damage || cargo.EscortArmed && m.Weapon.Effect == WeaponEffect.Designate))) return true;
        return false;
    }

    internal bool CanDamage(EntityPose source, EntityPose victim)
    {
        if (source.Id == victim.Id || !InRange(source, victim.Current)) return false;
        var target = Type(victim);
        var categories = PoseTargetCategories(victim);
        var type = view.Catalog.Units[source.UnitType];
        if (type.Movable && source.Upgrade.Active) return false;
        if (CanHit(source, fromTransport: false)) return true;
        if (source.EscortArmed && type.EscortFor(source.Upgrade.Completed) is { } escort &&
            MovementMath.DistanceSquared(source.Current, victim.Current) <= (long)escort.Radius * escort.Radius &&
            view.Catalog.Units.First(unit => unit.Id == escort.Unit).Weapon is { } droneWeapon &&
            droneWeapon.CanTarget(categories) && WeaponTerrainMatches(droneWeapon, victim) &&
            droneWeapon.Modifier(target.Armor) > 0) return true;
        if (type.TransportFor(source.Upgrade.Completed) is { FireFromInside: true } &&
            view.Cargo.Any(cargo => cargo.Carrier == source.Id && CanHit(cargo, fromTransport: true))) return true;
        return false;

        bool CanHit(EntityPose source, bool fromTransport)
        {
            var type = view.Catalog.Units[source.UnitType];
            for (int i = 0; i < type.Weapons.Count; i++)
            {
                var mount = type.Weapons[i];
                if (fromTransport && !mount.FireFromTransport || !fromTransport && !Enabled(source, mount) || !type.MountEnabled(i, source.Upgrade, source.Submergence.Depth >= 0.75f)) continue;
                var weapon = mount.Weapon;
                if (weapon.Effect == WeaponEffect.Designate && source.EscortArmed && type.EscortFor(source.Upgrade.Completed) is { } escort)
                    weapon = view.Catalog.Units.First(unit => unit.Id == escort.Unit).Weapon!;
                if (weapon.Effect == WeaponEffect.Damage && weapon.CanTarget(categories) &&
                    WeaponTerrainMatches(weapon, victim) && weapon.Modifier(target.Armor) > 0) return true;
            }
            return false;
        }
    }

    private bool SubmergedPose(EntityPose pose)
    {
        var type = view.Catalog.Units[pose.UnitType];
        return type.States.Contains("submerged") && (pose.Presentation.States & type.StateMask("submerged")) != 0;
    }

    private TargetCategories PoseTargetCategories(EntityPose pose)
    {
        var type = view.Catalog.Units[pose.UnitType];
        return SubmergedPose(pose) ? TargetCategories.Submerged :
            pose.Flight.Airborne && type.Flight is { } flight ? flight.Categories : type.TargetCategories;
    }

    private bool WeaponTerrainMatches(WeaponDefinition weapon, EntityPose target) => weapon.RequiredTerrain is not byte terrain ||
        !target.Flight.Airborne && view.Surface(target)?.TerrainAt(target.Current) == terrain;

    internal bool HarvestTarget(EntityPose pose, uint owner, bool mineOnly) => !pose.Construction.Active &&
        Type(pose).Supply?.Role switch
        {
            SupplyRole.Mine => (pose.Presentation.Owner == 0 || pose.Presentation.Owner == owner) && pose.Supply.Amount > 0,
            SupplyRole.Depot => !mineOnly && pose.Presentation.Owner != 0 && pose.Presentation.Owner == owner,
            _ => false
        };

    internal bool AbilityTarget(AbilityDefinition ability, UnitDefinition type, EntityPose target, uint commander)
    {
        uint targetOwner = target.Presentation.Owner;
        bool own = targetOwner != 0 && targetOwner == commander;
        if (ability.Kind is AbilityKind.Recon or AbilityKind.Submerge or AbilityKind.ActiveSonar or AbilityKind.Deploy) return false;
        if (ability.Kind == AbilityKind.Capture)
            return !view.Allied(targetOwner, commander) && view.Catalog.Units[target.UnitType].Capturable is not null;
        if (ability.Kind == AbilityKind.Build) return own && target.Construction.Active;
        if (ability.Kind == AbilityKind.Harvest) return HarvestTarget(target, commander, type.DroneEscort?.Role == DroneEscortRole.Supply);
        var targetType = view.Catalog.Units[target.UnitType];
        var weapon = type.Weapons.First(m => m.Id == ability.Mount).Weapon;
        if (!weapon.CanTarget(PoseTargetCategories(target)) || weapon.Modifier(targetType.Armor) <= 0 ||
            !WeaponTerrainMatches(weapon, target)) return false;
        return weapon.Effect == WeaponEffect.Repair
            ? (own || view.Bridge(target)) && target.Health < targetType.MaxHealth
            : targetOwner != 0 && !view.Allied(targetOwner, commander) && targetType.Destruction != DestructionPolicy.Invulnerable;
    }
    internal bool InRange(EntityPose pose, WorldPosition point)
    {
        if (pose.DroneController == default) return true;
        if (!view.TryPose(pose.DroneController, out var controller))
            controller = view.Cargo.FirstOrDefault(cargo => cargo.Id == pose.DroneController);
        if (controller.Id == default || controller.Carrier != default && !controller.EscortArmed ||
            view.Catalog.Units[controller.UnitType].EscortFor(controller.Upgrade.Completed) is not { } escort) return false;
        long squared = (long)escort.Radius * escort.Radius;
        return MovementMath.DistanceSquared(controller.Current, point) <= squared &&
            MovementMath.DistanceSquared(controller.Current, pose.Current) <= squared;
    }

    internal bool CanForceFire(EntityPose source, EntityPose? target = null, WorldPosition? ground = null)
    {
        if (source.Construction.Active || source.Upgrade.Active || source.DroneController != default || target?.Id == source.Id) return false;
        var type = Type(source);
        var categories = ground.HasValue ? TargetCategories.Ground : null;
        UnitDefinition? targetType = null;
        if (target is { } hit)
        {
            if (view.Bridge(hit) && !view.OpenBridge(hit.Id)) return false;
            targetType = Type(hit);
            if (targetType.Destruction == DestructionPolicy.Invulnerable) return false;
            categories = PoseTargetCategories(hit);
        }
        return HasMount(source, fromTransport: false) ||
            type.TransportFor(source.Upgrade.Completed) is { FireFromInside: true } &&
            view.Cargo.Any(pose => pose.Carrier == source.Id && HasMount(pose, fromTransport: true));

        bool HasMount(EntityPose pose, bool fromTransport)
        {
            var unit = view.Catalog.Units[pose.UnitType];
            for (int i = 0; i < unit.Weapons.Count; i++)
            {
                var mount = unit.Weapons[i];
                var weapon = mount.Weapon;
                if (!unit.MountEnabled(i, pose.Upgrade, pose.Submergence.Depth >= 0.75f) || weapon.Effect != WeaponEffect.Damage ||
                    fromTransport && (!mount.FireFromTransport || weapon.ConsumesSource) ||
                    categories is not null && !weapon.CanTarget(categories) || ground.HasValue && weapon.Damage == 0 ||
                    ground is { } point && weapon.RequiredTerrain is byte terrain &&
                    view.Ground?.TerrainAt(point) != terrain ||
                    target is { } victim && !WeaponTerrainMatches(weapon, victim) ||
                    targetType is not null && weapon.Modifier(targetType.Armor) == 0) continue;
                if (Enabled(pose, mount)) return true;
            }
            return false;
        }
    }

}
