using OpenWarfareRTS.Core.Combat;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Only data visible to the current player. Picking and session authority stay with the host.</summary>
internal interface IOrderView
{
    UnitCatalog Catalog { get; }
    SelectionState Selection { get; }
    bool TryPose(EntityId id, out EntityPose pose);
    bool Controlled(EntityPose actor);
    bool Allied(uint left, uint right);
    NavigationGrid? Ground { get; }
    NavigationGrid? Surface(EntityPose actor) => Ground;
    bool Bridge(EntityPose actor) => false;
    bool OpenBridge(EntityId id) => false;
    TransportRoster Transport { get; }
    IReadOnlyList<EntityPose> Cargo => Transport.Passengers;
    WeaponPose? Mounted(EntityPose actor, AbilityDefinition ability);
    void Submit(WorldCommand command);
}

internal readonly record struct OrderAim(UnitActionKind Kind, WorldPosition Position, EntityId Target = default);

/// <summary>Resolve once from a projection-independent hit. Preview and submission use identical recipient rules.</summary>
internal sealed class OrderActions
{
    private readonly Dictionary<UnitActionKind, OrderAction> _actions = [];
    private readonly IOrderView _view;
    private readonly OrderTargets _targets;
    private readonly DestinationPreview _preview = new();

    private readonly CombatStances _stances;
    internal IReadOnlyList<StancePanel.Binding> Bindings { get; }

    internal OrderActions(IOrderView view, CombatStances? stances = null, IEnumerable<StancePanel.Binding>? bindings = null)
    {
        _stances = stances ?? CombatStances.Standard;
        Bindings = bindings?.ToArray() ?? StancePanel.Standard;
        if (Bindings.Any(b => !_stances.Contains(b.Stance)) ||
            Bindings.DistinctBy(b => b.Shortcut).Count() != Bindings.Count ||
            Bindings.DistinctBy(b => b.Stance).Count() != Bindings.Count)
            throw new ArgumentException("Expected unique shortcuts for registered stances.", nameof(bindings));
        _view = view;
        _targets = new(view);
        Contacts = new(view, _targets);
        Register(new EnterAction());
        Register(new UnloadAction(atPoint: false));
        Register(new UnloadAction(atPoint: true));
        Register(new MoveAction());
        Register(new FollowAction());
        Register(new PatrolAction());
        Register(new DefendAction());
        Register(new AttackAction());
        Register(new AttackMoveAction());
        Register(new ForceFireAction());
        Register(new RepairAction(_targets));
        Register(new StopAction());
        Register(new HoldAction());
    }

    internal void Register(OrderAction action) => _actions[action.Kind] = action;
    internal bool Handles(UnitActionKind kind) => _actions.ContainsKey(kind);
    internal bool RequiresTarget(UnitActionKind kind) => _actions[kind].RequiresTarget;
    internal OrderTargets Targets => _targets;
    internal ContactOrders Contacts { get; }
    internal bool CanIssue(UnitActionKind kind)
    {
        var action = _actions[kind];
        foreach (var id in _view.Selection.Ids)
            if (TryActor(id, out var actor) && action.Supports(_targets, actor)) return true;
        return false;
    }

    private bool TryActor(EntityId id, out EntityPose actor) =>
        _view.TryPose(id, out actor) && _view.Controlled(actor) && !actor.Construction.Active;

    internal UnitStance? StanceForKey(string id)
    {
        foreach (var binding in Bindings)
            if (binding.Shortcut == id) return binding.Stance;
        return null;
    }

    // A stationary garrison can attack a target but cannot move to an attack point.
    internal UnitActionKind ForSelection(UnitActionKind kind) =>
        kind == UnitActionKind.AttackMove && !CanIssue(kind) ? UnitActionKind.Attack : kind;

    internal void Refresh(Dictionary<UnitActionKind, Button> buttons, UnitActionKind? armed, TerminalHud? hud,
        Func<UnitActionKind, bool>? fallback = null)
    {
        foreach (var (kind, button) in buttons)
        {
            var action = ForSelection(kind);
            button.Disabled = Handles(action) ? !CanIssue(action) : fallback?.Invoke(action) != true;
            button.Modulate = armed == action ? TerminalHud.ActiveColor : Colors.White;
        }
        if (hud is not null) hud.MixedStances.Visible = hud.Stances.Refresh(StanceRecipients(), hideWhenUnavailable: true);
    }

    internal IEnumerable<EntityPose> StanceRecipients()
    {
        var selection = _view.Selection;
        for (int i = 0; i < selection.Count; i++)
        {
            if (!TryActor(selection.Ids[i], out var actor)) continue;
            var type = _targets.Type(actor);
            if (CombatStances.Supports(type)) yield return actor;
        }
    }

    internal bool SetStance(UnitStance stance)
    {
        var ids = StanceRecipients().Select(pose => pose.Id).ToArray();
        if (ids.Length == 0) return false;
        _view.Submit(SimulationSession.StanceCommand(new(ids), stance, _stances));
        return true;
    }

    internal OrderAim? TransportContext(EntityPose carrier)
    {
        if (_targets.Type(carrier).Transport is null) return null;
        var unload = new OrderAim(UnitActionKind.Unload, default, carrier.Id);
        if (_view.Transport.Loaded(carrier.Id) && CanTarget(unload)) return unload;
        var enter = new OrderAim(UnitActionKind.Enter, default, carrier.Id);
        return CanTarget(enter) ? enter : null;
    }

    internal OrderAim? Resolve(UnitActionKind? armed, WorldPosition? point, EntityPose? hit, uint owner, bool forceMove = false)
    {
        if (armed is null && !forceMove && hit is { } target)
        {
            if (_targets.Enemy(target, owner)) armed = UnitActionKind.Attack;
            else if (_targets.Repairable(target, owner) && CanTarget(new(UnitActionKind.Repair, point ?? default, target.Id)))
                armed = UnitActionKind.Repair;
        }
        // A context move never turns into Follow. Explicit M can delegate to it.
        if (armed is null) return point is { } location ? new(UnitActionKind.Move, location) : null;
        var action = _actions[armed.Value];
        return hit is { } actor ? action.OnActor(_targets, actor, point, owner)
            : point is { } ground ? action.OnGround(ground) : null;
    }

    private bool Accepts(OrderAction action, EntityPose actor, OrderAim aim, EntityPose? target) =>
        action.Supports(_targets, actor) && (target is { } other
            ? action.CanTarget(_targets, actor, other) : action.CanTarget(_targets, actor, aim.Position));

    // No recipient array or WorldCommand is constructed while moving the cursor.
    internal bool CanTarget(OrderAim aim) => Collect(aim, null);

    private bool Collect(OrderAim aim, List<EntityId>? recipients)
    {
        var action = _actions[aim.Kind];
        EntityPose? target = null;
        if (aim.Target != default)
        {
            if (!_view.TryPose(aim.Target, out var hit)) return false;
            target = hit;
        }
        foreach (var id in _view.Selection.Ids)
        {
            if (!TryActor(id, out var actor) || !Accepts(action, actor, aim, target)) continue;
            if (recipients is null) return true;
            recipients.Add(id);
        }
        return recipients is { Count: > 0 };
    }

    internal RtsCursor Cursor(OrderAim aim)
    {
        if (!CanTarget(aim)) return aim.Kind == UnitActionKind.Move ? RtsCursor.BlockedMove : RtsCursor.Unavailable;
        var cursor = _actions[aim.Kind].Cursor;
        return cursor is RtsCursor.Move or RtsCursor.AttackMove && _view.Ground is { } grid
            ? _preview.Check(_view, grid, aim.Position, cursor) : cursor;
    }

    internal bool Submit(OrderAim aim, bool queued)
    {
        var ids = new List<EntityId>();
        if (!Collect(aim, ids)) return false;
        _actions[aim.Kind].Submit(_view, new(aim.Kind, new(ids), aim.Position, aim.Target, queued));
        return true;
    }

    internal static UnitActionKind? Shortcut(string id) => id switch
    {
        "attack-move" => UnitActionKind.AttackMove, "move" => UnitActionKind.Move,
        "stop" => UnitActionKind.Stop, "hold" => UnitActionKind.HoldPosition,
        "defend" => UnitActionKind.Defend, "patrol" => UnitActionKind.Patrol,
        "force-fire" => UnitActionKind.ForceFire, _ => null
    };
}

internal abstract class OrderAction(UnitActionKind kind, RtsCursor cursor)
{
    internal UnitActionKind Kind => kind;
    internal RtsCursor Cursor => cursor;
    internal virtual bool RequiresTarget => true;
    internal virtual OrderAim? OnGround(WorldPosition point) => new(Kind, point);
    internal virtual OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        point is { } ground ? OnGround(ground) : null;
    internal abstract bool Supports(OrderTargets targets, EntityPose actor);
    internal virtual bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => targets.InRange(actor, point);
    internal virtual bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose target) => false;
    internal virtual void Submit(IOrderView view, UnitAction action) => view.Submit(SimulationSession.ToCommand(action));
}

internal sealed class MoveAction() : OrderAction(UnitActionKind.Move, RtsCursor.Move)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) =>
        targets.Mobile(actor) || ProductionCard.IsRallyProducer(targets.Type(actor));
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        hit.Presentation.Owner != 0 ? new(UnitActionKind.Follow, point ?? default, hit.Id) : base.OnActor(targets, hit, point, owner);
}

internal sealed class PatrolAction() : OrderAction(UnitActionKind.Patrol, RtsCursor.Patrol)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) => targets.Mobile(actor);
}

internal sealed class FollowAction() : OrderAction(UnitActionKind.Follow, RtsCursor.Follow)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) => targets.Mobile(actor);
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        new(Kind, point ?? default, hit.Id);
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => false;
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose target) => targets.CanFollow(actor, target);
}

internal sealed class DefendAction() : OrderAction(UnitActionKind.Defend, RtsCursor.Defend)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) =>
        !actor.Upgrade.Active && (targets.Mobile(actor) || targets.Armed(actor));
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        hit.Presentation.Owner != 0 ? new(Kind, point ?? default, hit.Id) : base.OnActor(targets, hit, point, owner);
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose target) => targets.CanFollow(actor, target);
}

internal sealed class AttackMoveAction() : OrderAction(UnitActionKind.AttackMove, RtsCursor.AttackMove)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) => targets.Mobile(actor) &&
        (targets.Armed(actor) || targets.Type(actor).DroneEscort is { Role: DroneEscortRole.Engineering });
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        targets.Attackable(hit, owner) ? new(UnitActionKind.Attack, point ?? default, hit.Id) : base.OnActor(targets, hit, point, owner);
}

internal sealed class AttackAction() : OrderAction(UnitActionKind.Attack, RtsCursor.Attack)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) => targets.Armed(actor) || actor.EscortArmed;
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        new(Kind, point ?? default, hit.Id);
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => false;
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose target) =>
        targets.Attackable(target, actor.Presentation.Owner) && targets.CanDamage(actor, target);
}

internal sealed class RepairAction(OrderTargets rules) : OrderAction(UnitActionKind.Repair, RtsCursor.Repair)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) => targets.HasRepair(actor);
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        new(Kind, point ?? default, hit.Id);
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => false;
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose target) =>
        actor.Id != target.Id && targets.Repairable(target, actor.Presentation.Owner) && targets.HasRepair(actor, target);

    internal override void Submit(IOrderView view, UnitAction action)
    {
        // A normal click uses the same skill and cooldown as the button. Bridges and queued
        // repairs need the persistent order, which can wait for the mount to become ready.
        if (!action.Queued && view.TryPose(action.Target, out var target) && !view.Bridge(target))
        {
            foreach (var id in action.Recipients.Ids)
            {
                if (!view.TryPose(id, out var caster)) continue;
                var type = rules.Type(caster);
                var skill = type.Abilities.FirstOrDefault(a => ActionCard.WeaponFor(type, a)?.Effect == WeaponEffect.Repair &&
                    rules.AbilityTarget(a, type, target, caster.Presentation.Owner));
                if (skill is null) continue;
                var recipients = new List<EntityId>();
                foreach (var candidate in action.Recipients.Ids)
                    if (view.TryPose(candidate, out var actor) && actor.UnitType == caster.UnitType &&
                        actor.Presentation.Owner == caster.Presentation.Owner) recipients.Add(candidate);
                view.Submit(new(0, 0, 0, CommandKind.UseAbility, Position: target.Current,
                    TargetEntity: target.Id, Recipients: new(recipients), Action: skill.Id));
                return;
            }
        }
        base.Submit(view, action);
    }
}

internal sealed class ForceFireAction() : OrderAction(UnitActionKind.ForceFire, RtsCursor.ForceFire)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) => targets.CanForceFire(actor);
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        new(Kind, point ?? default, hit.Id);
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => targets.CanForceFire(actor, ground: point);
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose target) => targets.CanForceFire(actor, target);
}

internal sealed class StopAction() : OrderAction(UnitActionKind.Stop, RtsCursor.Default)
{
    internal override bool RequiresTarget => false;
    internal override bool Supports(OrderTargets targets, EntityPose actor) => true;
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => true;
    internal override void Submit(IOrderView view, UnitAction action)
    {
        foreach (var id in action.Recipients.Ids)
            if (view.TryPose(id, out var actor) && actor.Supply.Automatic &&
                view.Catalog.Units[actor.UnitType].Abilities.FirstOrDefault(a => a.Kind == AbilityKind.Harvest) is { } harvest)
                view.Submit(new(0, 0, 0, CommandKind.SetAutoCast, Entity: id, Action: harvest.Id, Enabled: false));
        base.Submit(view, action);
    }
}

internal sealed class HoldAction() : OrderAction(UnitActionKind.HoldPosition, RtsCursor.Default)
{
    internal override bool RequiresTarget => false;
    internal override bool Supports(OrderTargets targets, EntityPose actor) => true;
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => true;
}
