using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal readonly record struct ActionCard(int UnitType, ActionButtonBinding Binding, AbilityDefinition Ability,
    WeaponEffect? Effect, bool Global = false)
{
    internal static IEnumerable<ActionCard> ForType(UnitCatalog catalog, int unitType, bool global = false)
    {
        var type = catalog.Units[unitType];
        var presentation = catalog.Presentations[unitType];
        foreach (var binding in global ? presentation.GlobalActions : presentation.Actions ?? [])
        {
            if (binding.Hidden) continue;
            var ability = type.Abilities.First(candidate => candidate.Id == binding.Id);
            yield return new(unitType, binding, ability, WeaponFor(type, ability)?.Effect, global);
        }
    }

    internal static bool Supports(UnitCatalog catalog, int sourceType, AbilityDefinition action, EntityPose actor, bool global = false)
    {
        if (actor.Construction.Active) return false;
        if (actor.UnitType == sourceType) return true;
        var presentation = catalog.Presentations[actor.UnitType];
        var bindings = global ? presentation.GlobalActions : presentation.Actions;
        if (bindings?.Any(binding => binding.Id == action.Id && !binding.Hidden) != true)
            return false;
        var type = catalog.Units[actor.UnitType];
        var candidate = type.Abilities.FirstOrDefault(ability => ability.Id == action.Id && ability.Kind == action.Kind &&
            ability.GroundTarget == action.GroundTarget);
        return candidate is not null && WeaponFor(type, candidate)?.Effect == WeaponFor(catalog.Units[sourceType], action)?.Effect;
    }

    internal static WeaponDefinition? WeaponFor(UnitDefinition type, AbilityDefinition ability) =>
        ability.Kind == AbilityKind.Weapon ? type.Weapons.First(mount => mount.Id == ability.Mount).Weapon : null;

    internal static WeaponPose? MountedPose(UnitDefinition type, EntityPose actor, AbilityDefinition ability,
        ReadOnlySpan<WeaponPose> weapons)
    {
        if (ability.Kind != AbilityKind.Weapon) return null;
        for (int mount = 0; mount < type.Weapons.Count && mount < actor.WeaponCount; mount++)
        {
            if (type.Weapons[mount].Id != ability.Mount) continue;
            int offset = actor.WeaponOffset + mount;
            return (uint)offset < (uint)weapons.Length && weapons[offset].Entity == actor.Id && weapons[offset].Mount == mount
                ? weapons[offset] : null;
        }
        return null;
    }

    internal static Key Hotkey(string value)
    {
        if (value.Length == 0) return Key.None;
        string name = value.Length == 1 && char.IsDigit(value[0]) ? "Key" + value : value;
        return Enum.TryParse<Key>(name, true, out var key) ? key :
            throw new InvalidOperationException("Unknown custom hotkey: " + value);
    }
}
