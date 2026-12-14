using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Contact IDs belong to one observer. Never resolve a hidden actor or substitute a ground order.</summary>
internal sealed class ContactOrders(IOrderView view, OrderTargets targets)
{
    internal ContactKnowledge? Resolve(UnitActionKind? armed, ContactKnowledge? hit, bool actorHit, bool forceMove = false)
    {
        if (forceMove || armed is not (null or UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.Enter) ||
            hit is not { OrderId: > 0 } contact) return null;
        if (!actorHit) return contact;
        // A visible actor normally wins an overlap, except for an interceptable marker.
        return armed != UnitActionKind.Enter && contact.Class == ContactClass.Munition && CanTarget(contact) ? contact : null;
    }

    internal bool CanUse(EntityId id, ContactKnowledge contact, AbilityDefinition requested)
    {
        if (contact.UnitType is not int type || !view.TryPose(id, out var actor) || !view.Controlled(actor) ||
            actor.Construction.Active || actor.Upgrade.Active || actor.DroneController != default) return false;
        var source = targets.Type(actor);
        uint owner = actor.Presentation.Owner;
        foreach (var ability in source.Abilities)
        {
            if (ability.Id != requested.Id) continue;
            return contact.AcceptsAbility(source, ability, view.Catalog.Units[type], owner,
                contact.Team is uint team && view.Allied(team, owner));
        }
        return false;
    }

    internal bool SubmitAbility(ContactKnowledge contact, AbilityDefinition ability, IEnumerable<EntityId> candidates, bool queued)
    {
        var ids = candidates.Where(id => CanUse(id, contact, ability)).ToArray();
        if (ids.Length == 0) return false;
        view.Submit(new(0, 0, 0, CommandKind.UseAbility, Recipients: new(ids), Action: ability.Id, Queued: queued)
            { ContactId = contact.OrderId });
        return true;
    }

    private (RtsCursor Cursor, string? Action) Context(EntityId id, ContactKnowledge contact, bool enterOnly)
    {
        if (contact.UnitType is not int type || !view.TryPose(id, out var actor) || !view.Controlled(actor) ||
            actor.Construction.Active || actor.Upgrade.Active || actor.DroneController != default) return default;
        var source = targets.Type(actor);
        if (contact.AcceptsPassenger(source, view.Catalog.Units[type])) return (RtsCursor.Enter, null);
        if (!enterOnly)
            foreach (var ability in source.Abilities)
                if (ability.Kind is AbilityKind.Capture or AbilityKind.Harvest && CanUse(id, contact, ability))
                    return ability.Kind == AbilityKind.Capture ? (RtsCursor.Capture, null) : (RtsCursor.Harvest, ability.Id);
        return default;
    }

    internal RtsCursor Cursor(ContactKnowledge contact, UnitActionKind? armed = null)
    {
        if (view.Selection.Count == 0) return RtsCursor.Inspect;
        if (armed is null or UnitActionKind.Enter && contact.UnitType.HasValue)
            foreach (var id in view.Selection.Ids)
                if (Context(id, contact, armed == UnitActionKind.Enter).Cursor is not RtsCursor.Default and var cursor) return cursor;
        return armed != UnitActionKind.Enter && CanTarget(contact) ? RtsCursor.Attack : RtsCursor.Unavailable;
    }

    private bool CanTarget(ContactKnowledge contact)
    {
        foreach (var id in view.Selection.Ids)
            if (Accepts(id, contact) || CanApproach(id, contact)) return true;
        return false;
    }

    internal bool Submit(ContactKnowledge contact, uint viewer, bool queued, out string notice, UnitActionKind? armed = null)
    {
        var recipients = new List<EntityId>();
        if (armed is null or UnitActionKind.Enter && contact.UnitType.HasValue)
        {
            (RtsCursor Cursor, string? Action) selected = default;
            foreach (var id in view.Selection.Ids)
            {
                var choice = Context(id, contact, armed == UnitActionKind.Enter);
                if (choice == default) continue;
                if (selected == default) selected = choice;
                if (selected == choice) recipients.Add(id);
            }
            if (recipients.Count > 0)
            {
                var kind = selected.Cursor switch
                {
                    RtsCursor.Enter => CommandKind.Enter,
                    RtsCursor.Harvest => CommandKind.UseAbility,
                    _ => CommandKind.CaptureTarget
                };
                view.Submit(new(0, 0, 0, kind, Recipients: new(recipients), Action: selected.Action, Queued: queued)
                    { ContactId = contact.OrderId });
                notice = "";
                return true;
            }
        }
        if (armed == UnitActionKind.Enter)
        {
            notice = "Выберите подходящее здание для размещения отряда.";
            return false;
        }
        List<EntityId>? approach = null;
        foreach (var id in view.Selection.Ids)
        {
            if (Accepts(id, contact)) recipients.Add(id);
            else if (CanApproach(id, contact)) (approach ??= []).Add(id);
        }
        if (approach is not null)
            view.Submit(new(0, 0, 0, CommandKind.AttackTarget, Recipients: new(approach), Queued: queued)
                { ContactId = contact.OrderId });
        if (recipients.Count == 0 && approach is null)
        {
            notice = contact.Level < SensorDisplay.Identified
                ? "Выбранные юниты не могут атаковать этот контакт. Попробуйте разведку."
                : "Выбранные юниты не могут атаковать эту цель по радару.";
            return false;
        }
        if (recipients.Count > 0) view.Submit(SimulationSession.ContactCommand(new(recipients), viewer, contact.OrderId, queued));
        notice = "";
        return true;
    }

    private bool CanApproach(EntityId id, ContactKnowledge contact)
    {
        if (contact.UnitType is not int known || !view.TryPose(id, out var actor) || !view.Controlled(actor) ||
            !targets.Mobile(actor) || actor.Construction.Active || actor.DroneController != default ||
            contact.Team is uint team && view.Allied(actor.Presentation.Owner, team)) return false;
        var type = targets.Type(actor);
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var mount = type.Weapons[i];
            if (mount.Weapon.Effect == WeaponEffect.Damage && mount.Weapon.MatchesContactType(view.Catalog.Units[known]) &&
                !mount.Weapon.CanAttackContact(contact) && type.MountEnabled(i, actor.Upgrade, actor.Submergence.Depth >= 0.75f) &&
                targets.Enabled(actor, mount)) return true;
        }
        return false;
    }

    private bool Accepts(EntityId id, ContactKnowledge contact)
    {
        if (contact.OrderId <= 0 || !view.TryPose(id, out var actor) || !view.Controlled(actor) ||
            actor.DroneController != default || actor.Construction.Active || actor.Upgrade.Active) return false;
        if (contact.Team is uint team && view.Allied(actor.Presentation.Owner, team)) return false;
        if (Supports(actor, contact, passenger: false)) return true;
        if (targets.Type(actor).TransportFor(actor.Upgrade.Completed) is not { FireFromInside: true }) return false;
        for (int i = 0; i < view.Cargo.Count; i++)
        {
            var cargo = view.Cargo[i];
            if (cargo.Carrier == id && Supports(cargo, contact, passenger: true)) return true;
        }
        return false;
    }

    private bool Supports(EntityPose actor, ContactKnowledge contact, bool passenger)
    {
        var type = targets.Type(actor);
        for (int i = 0; i < type.Weapons.Count; i++)
        {
            var mount = type.Weapons[i];
            var weapon = mount.Weapon;
            if (!weapon.MatchesContactType(contact.UnitType is int known ? view.Catalog.Units[known] : null) ||
                !weapon.CanAttackContact(contact) || !type.MountEnabled(i, actor.Upgrade, actor.Submergence.Depth >= 0.75f) ||
                (passenger ? !mount.FireFromTransport : !targets.Enabled(actor, mount))) continue;
            if (weapon.Effect == WeaponEffect.Designate)
            {
                if (!actor.EscortArmed || type.EscortFor(actor.Upgrade.Completed) is not { } escort) continue;
                var units = view.Catalog.Units;
                for (int j = 0; j < units.Count; j++)
                    if (units[j].Id == escort.Unit && units[j].Weapon?.CanDesignateContact(contact) == true) return true;
            }
            else if (!passenger) return true;
        }
        return false;
    }
}
