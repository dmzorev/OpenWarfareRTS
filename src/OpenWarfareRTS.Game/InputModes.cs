using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Game;

public abstract record CursorBinding(string Id);

/// <summary>The host can hit both a live model and the terrain under it.</summary>
public readonly record struct TargetHit(WorldPosition? Point = null, EntityId Entity = default);

/// <summary>One resolved point or entity. An empty choice keeps the mode active.</summary>
public readonly record struct TargetChoice(WorldPosition? Point = null, EntityId Entity = default, string? Hint = null)
{
    public bool Valid => Point.HasValue != (Entity != default);
    public static TargetChoice Reject(string? hint = null) => new(Hint: hint);
}

public readonly record struct InputResult(UnitAction? Action, bool Continue = false);

/// <summary>One instance per activation. Preview must be pure. Confirm may remember a step for the next click.</summary>
public interface IInputMode : IDisposable
{
    TargetChoice Preview(TargetContext context);
    InputResult Confirm(TargetContext context, TargetChoice choice);
    void IDisposable.Dispose() { }
}

public readonly ref struct TargetContext
{
    public FrameExchange.FrameLease Frame { get; }
    public GameMap Map { get; }
    public uint Player { get; }
    public EntitySet Recipients { get; }
    public UnitActionButton Button { get; }
    public bool Queued { get; }
    public TargetHit Hit { get; }

    private readonly int _hitIndex;

    internal TargetContext(FrameExchange.FrameLease frame, GameMap map, uint player, EntitySet recipients,
        UnitActionButton button, bool queued, TargetHit hit)
    {
        Frame = frame;
        Map = map;
        Player = player;
        Recipients = recipients;
        Button = button;
        Queued = queued;
        _hitIndex = Find(frame, hit.Entity);
        Hit = new(hit.Point is { } p && Contains(p) ? p : null, _hitIndex >= 0 ? hit.Entity : default);
    }

    internal bool Contains(WorldPosition point) => point.X >= 0 && point.Y >= 0 &&
        point.X < (long)Map.Grid.Width * Map.Grid.CellSize && point.Y < (long)Map.Grid.Height * Map.Grid.CellSize;

    private static int Find(FrameExchange.FrameLease frame, EntityId id)
    {
        if (id == default) return -1;
        var poses = frame.Poses;
        for (int i = 0; i < poses.Length; i++)
            if (poses[i].Id == id) return i;
        return -1;
    }

    /// <summary>Only models in this observation are selectable, never remembered or radar-only contacts.</summary>
    public bool TryGetPose(EntityId id, out EntityPose pose)
    {
        int index = id == Hit.Entity ? _hitIndex : Find(Frame, id);
        pose = index >= 0 ? Frame.Poses[index] : default;
        return index >= 0;
    }

    public TargetChoice DefaultTarget => Button.Target == UnitActionTarget.Point
        ? new(Hit.Point) : new(Entity: Hit.Entity);

    /// <summary>Issue the targeted command behind this button. A local tool must construct its own action.</summary>
    public UnitAction CustomAction(TargetChoice choice)
    {
        if (Button.IsLocal) throw new InvalidOperationException("Local tools have no simulation command.");
        return new(UnitActionKind.Custom, Recipients, choice.Point ?? default, choice.Entity, Queued, Button.Binding.Id);
    }
}

internal sealed class TargetSelector(Func<TargetContext, TargetChoice>? select = null) : IInputMode
{
    public TargetChoice Preview(TargetContext context) => select == null ? context.DefaultTarget : select(context);
    public InputResult Confirm(TargetContext context, TargetChoice choice) => new(context.CustomAction(choice));
}

public sealed partial class GameRegistration
{
    public void AddCursor(CursorBinding cursor) => Owner.Behaviors.Commands.AddCursor(cursor);

    /// <summary>Replace target picking for an existing point or entity action. Confirmation issues that action.</summary>
    public void AddTargetSelector(string action, Func<TargetContext, TargetChoice> select)
    {
        ArgumentNullException.ThrowIfNull(select);
        AddInputMode(action, () => new TargetSelector(select));
    }

    public void AddInputMode(string action, Func<IInputMode> create) => Owner.Behaviors.Commands.AddMode(action, create);

    /// <summary>Local tool on a trait. Its result uses an existing unit action, without a new simulation command.</summary>
    public void AddInputMode(ActionButtonBinding button, string traitKey, UnitActionTarget target,
        Func<IInputMode> create, bool queueable = false) =>
        Owner.Behaviors.Commands.AddLocal(button, traitKey, target, create, queueable);
}

/// <summary>Local input for one view. No frame or mutable simulation objects survive a call.</summary>
public sealed class ActionInput(PreparedMatch match) : IDisposable
{
    private IInputMode? _mode;
    private EntitySet? _recipients;
    private readonly HashSet<EntityId> _members = [];
    private readonly HashSet<EntityId> _selected = [];
    private bool _queued;
    private long _tick = -1;
    public uint Player { get; private set; }
    public UnitActionButton? Button { get; private set; }
    public bool Active => _mode != null;
    public CursorBinding? Cursor => Button == null ? null : match.Actions.Cursor(Button.Binding.Cursor);

    /// <summary>Untargeted actions return immediately. Other actions wait for a valid confirmation.</summary>
    public WorldCommand? Begin(uint player, UnitActionButton button, EntitySet recipients, bool queued = false)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(recipients);
        if (player == 0 || !match.Actions.ForType(button.UnitType).Contains(button))
            throw new ArgumentException("Expected a player and a button from the active match.");
        Cancel();
        if (button.Target == UnitActionTarget.None)
            return SimulationSession.ToCommand(new(UnitActionKind.Custom, recipients, Queued: queued && button.IsOrder,
                Action: button.Binding.Id));
        _mode = match.Actions.CreateMode(button.Binding.Id);
        Player = player;
        Button = button;
        _recipients = recipients;
        foreach (var id in recipients.Ids) _members.Add(id);
        _queued = queued;
        return null;
    }

    /// <summary>Check frozen recipients against the current selection on frame or selection changes.</summary>
    public bool Refresh(FrameExchange.FrameLease frame, uint player, ReadOnlySpan<EntityId> selected)
    {
        if (!Active) return false;
        _selected.Clear();
        foreach (var id in selected) _selected.Add(id);
        if (!_members.IsSubsetOf(_selected)) { Cancel(); return false; }
        return Current(frame, player);
    }

    private bool Current(FrameExchange.FrameLease frame, uint player)
    {
        if (!Active) return false;
        if (player != Player || frame.Tick < _tick ||
            frame.Viewer != player && (frame.Viewer != 0 || match.Recipe.Fog != FogMode.Visible))
        {
            Cancel();
            return false;
        }
        if (_tick == frame.Tick) return true;
        int missing = _recipients!.Count;
        foreach (ref readonly var pose in frame.Poses)
        {
            if (!_members.Contains(pose.Id)) continue;
            if (pose.Presentation.Owner != player || !match.Actions.Ready(Button!.Binding.Id, pose)) break;
            if (--missing == 0) { _tick = frame.Tick; return true; }
        }
        Cancel();
        return false;
    }

    public TargetChoice Preview(FrameExchange.FrameLease frame, uint player, TargetHit hit, bool shift = false)
    {
        if (!Current(frame, player)) return default;
        return Resolve(new(frame, match.Placement.Map, player, _recipients!, Button!, Button!.IsOrder && (_queued || shift), hit));
    }

    public WorldCommand? Confirm(FrameExchange.FrameLease frame, uint player, TargetHit hit, bool shift = false)
    {
        if (!Current(frame, player)) return null;
        var context = new TargetContext(frame, match.Placement.Map, player, _recipients!, Button!,
            Button!.IsOrder && (_queued || shift), hit);
        var choice = Resolve(context);
        if (!choice.Valid) return null;
        var result = _mode!.Confirm(context, choice);
        if (!result.Continue) Cancel();
        return result.Action is { } action ? SimulationSession.ToCommand(action) : null;
    }

    private TargetChoice Resolve(TargetContext context)
    {
        var choice = _mode!.Preview(context);
        if (!choice.Valid) return TargetChoice.Reject(choice.Hint);
        if (context.Button.Target == UnitActionTarget.Entity)
            return context.TryGetPose(choice.Entity, out _) ? choice : TargetChoice.Reject();
        return choice.Point is { } p && context.Contains(p) ? choice : TargetChoice.Reject();
    }

    public bool Cancel()
    {
        if (_mode is not { } mode) return false;
        _mode = null;
        _recipients = null;
        _members.Clear();
        _selected.Clear();
        Button = null;
        Player = 0;
        _tick = -1;
        mode.Dispose();
        return true;
    }

    public void Dispose() => Cancel();
}
