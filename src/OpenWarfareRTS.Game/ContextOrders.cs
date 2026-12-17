using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Game;

[Flags]
public enum InputModifiers { None = 0, Shift = 1, Ctrl = 2, Alt = 4, Meta = 8 }

/// <summary>Physical key name and exact modifiers. Key names are case insensitive.</summary>
public readonly record struct Hotkey
{
    public string Key { get; }
    public InputModifiers Modifiers { get; }

    public Hotkey(string key, InputModifiers modifiers = InputModifiers.None)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 32 || !key.All(char.IsAsciiLetterOrDigit) ||
            key.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            (modifiers & ~(InputModifiers.Shift | InputModifiers.Ctrl | InputModifiers.Alt | InputModifiers.Meta)) != 0)
            throw new ArgumentException("Expected a physical key name and valid modifiers.");
        Key = key.ToUpperInvariant();
        Modifiers = modifiers;
    }
}

// Pose order can change on despawn and observer switches. Check every hint against the current
// lease before use. A miss rebuilds the index at most once per input event, even for large groups.
internal sealed class OrderPoseIndex
{
    private readonly Dictionary<EntityId, int> _indices = [];
    private bool _rebuilt;

    internal void Begin() => _rebuilt = false;

    internal int Find(ReadOnlySpan<EntityPose> poses, EntityId id)
    {
        if (id == default) return -1;
        if (_indices.TryGetValue(id, out int i) && i < poses.Length && poses[i].Id == id) return i;
        if (_rebuilt) return -1;
        _rebuilt = true;
        _indices.Clear();
        for (int j = 0; j < poses.Length; j++) _indices.Add(poses[j].Id, j);
        return _indices.GetValueOrDefault(id, -1);
    }
}

/// <summary>Valid only inside a resolver. Selection and hit belong to the supplied observation.</summary>
public readonly ref struct OrderContext
{
    private readonly OrderPoseIndex _indices;
    public FrameExchange.FrameLease Frame { get; }
    public GameMap Map { get; }
    public uint Player { get; }
    public ReadOnlySpan<EntityId> Selection { get; }
    public TargetHit Hit { get; }
    public InputModifiers Modifiers { get; }
    public bool Shift => (Modifiers & InputModifiers.Shift) != 0;

    internal OrderContext(FrameExchange.FrameLease frame, GameMap map, uint player, ReadOnlySpan<EntityId> selection,
        TargetHit hit, InputModifiers modifiers, OrderPoseIndex indices)
    {
        Frame = frame;
        Map = map;
        Player = player;
        Selection = selection;
        Hit = hit;
        Modifiers = modifiers;
        _indices = indices;
    }

    public bool TryGetPose(EntityId id, out EntityPose pose)
    {
        var poses = Frame.Poses;
        int index = _indices.Find(poses, id);
        pose = index >= 0 ? poses[index] : default;
        return index >= 0;
    }
}

public readonly record struct ContextOrder(string Id, WorldCommand Command, CursorBinding? Cursor, TargetChoice Choice);

public sealed partial class GameRegistration
{
    /// <summary>Pure resolver used for hover and right click. Return null to try the next rule or host default.</summary>
    public void AddContextOrder(string id, Func<OrderContext, UnitAction?> resolve, int priority = 0,
        string cursor = "", string? hint = null) =>
        Owner.Behaviors.Commands.AddShortcut(new(id, resolve, priority, cursor, hint), null);

    /// <summary>Register an action whose physical shortcuts are supplied by the client's input profile.</summary>
    public void AddHotkey(string id, Func<OrderContext, UnitAction?> resolve) =>
        Owner.Behaviors.Commands.AddShortcut(new(id, resolve), null, named: true);

    /// <summary>Bind a command independently of the action bar. Return null to leave the key to the host.</summary>
    public void AddHotkey(string id, Hotkey key, Func<OrderContext, UnitAction?> resolve) =>
        Owner.Behaviors.Commands.AddShortcut(new(id, resolve), key);
}

internal sealed record Shortcut(string Id, Func<OrderContext, UnitAction?> Resolve, int Priority = 0,
    string Cursor = "", string? Hint = null);

internal sealed partial class UnitCommandRegistry
{
    private readonly HashSet<string> _shortcutIds = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, Shortcut> NamedHotkeys = new(StringComparer.Ordinal);
    internal readonly Dictionary<Hotkey, Shortcut> Hotkeys = [];
    internal readonly List<Shortcut> ContextOrders = [];

    internal void AddShortcut(Shortcut rule, Hotkey? key, bool named = false)
    {
        ArgumentNullException.ThrowIfNull(rule.Resolve);
        ArgumentNullException.ThrowIfNull(rule.Cursor);
        if (!MatchRule.ValidId(rule.Id) || !_shortcutIds.Add(rule.Id))
            throw new ArgumentException($"Invalid or duplicate shortcut '{rule.Id}'.");
        if (named) NamedHotkeys.Add(rule.Id, rule);
        else if (key is not { } chord) ContextOrders.Add(rule);
        else if (chord == default || !Hotkeys.TryAdd(chord, rule))
            throw new ArgumentException($"Invalid or duplicate hotkey '{chord}'.");
    }

    private void ResolveShortcuts()
    {
        foreach (var rule in ContextOrders)
            if (rule.Cursor.Length != 0 && !Cursors.ContainsKey(rule.Cursor))
                throw new ArgumentException($"Shortcut '{rule.Id}' refers to unknown cursor '{rule.Cursor}'.");
        ContextOrders.Sort(static (a, b) => a.Priority != b.Priority
            ? b.Priority.CompareTo(a.Priority) : string.CompareOrdinal(a.Id, b.Id));
        foreach (var button in _buttons.Values)
            if (!button.Hidden && button.Hotkey.Length > 0 && Hotkeys.Keys.Any(k =>
                k.Modifiers is InputModifiers.None or InputModifiers.Shift &&
                string.Equals(k.Key, button.Hotkey, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Hotkey conflicts with button '{button.Id}'.");
    }
}

public sealed partial class ActionInput
{
    private readonly OrderPoseIndex _indices = new();

    public ContextOrder? ResolveContextOrder(FrameExchange.FrameLease frame, uint player,
        ReadOnlySpan<EntityId> selection, TargetHit hit, InputModifiers modifiers = InputModifiers.None)
    {
        var rules = match.Actions.Registry.ContextOrders;
        if (rules.Count == 0 || selection.IsEmpty || hit == default || !Prepare(frame, player, selection, ref hit) || hit == default)
            return null;
        var context = new OrderContext(frame, match.Placement.Map, player, selection, hit, modifiers, _indices);
        foreach (var rule in rules)
        {
            if (ResolveCommand(rule, context) is not { } command) continue;
            var choice = hit.Entity != default ? new TargetChoice(Entity: hit.Entity, Hint: rule.Hint)
                : new TargetChoice(hit.Point, Hint: rule.Hint);
            return new(rule.Id, command, match.Actions.Cursor(rule.Cursor), choice);
        }
        return null;
    }

    public WorldCommand? ResolveShortcut(FrameExchange.FrameLease frame, uint player,
        ReadOnlySpan<EntityId> selection, string id, InputModifiers modifiers, TargetHit hit = default)
    {
        if (!match.Actions.Registry.NamedHotkeys.TryGetValue(id, out var rule) || !Prepare(frame, player, selection, ref hit))
            return null;
        return ResolveCommand(rule, new(frame, match.Placement.Map, player, selection, hit, modifiers, _indices));
    }

    public WorldCommand? ResolveHotkey(FrameExchange.FrameLease frame, uint player,
        ReadOnlySpan<EntityId> selection, Hotkey key, TargetHit hit = default)
    {
        if (!match.Actions.Registry.Hotkeys.TryGetValue(key, out var rule) || !Prepare(frame, player, selection, ref hit))
            return null;
        return ResolveCommand(rule, new(frame, match.Placement.Map, player, selection, hit, key.Modifiers, _indices));
    }

    private bool CanControl(FrameExchange.FrameLease frame, uint player) =>
        player != 0 && (frame.Viewer == player || frame.Viewer == 0 && match.Recipe.Fog == FogMode.Visible);

    private bool Prepare(FrameExchange.FrameLease frame, uint player, ReadOnlySpan<EntityId> selected, ref TargetHit hit)
    {
        if (Active || !CanControl(frame, player)) return false;
        _indices.Begin();
        var poses = frame.Poses;
        foreach (var id in selected)
        {
            int index = _indices.Find(poses, id);
            if (index < 0 || poses[index].Presentation.Owner != player) return false;
        }
        hit = new(hit.Point is { } p && TargetContext.Contains(match.Placement.Map, p) ? p : null,
            _indices.Find(poses, hit.Entity) >= 0 ? hit.Entity : default);
        return true;
    }

    private WorldCommand? ResolveCommand(Shortcut rule, OrderContext context)
    {
        return rule.Resolve(context) is { } action ? ResolveCommand(action, context.Frame, context.Player) : null;
    }

    // Local tools may redirect a command to another controlled actor (e.g. picking a truck for a mine).
    private WorldCommand? ResolveCommand(UnitAction action, FrameExchange.FrameLease frame, uint player)
    {
        var poses = frame.Poses;
        if (action.Recipients == null || !TargetContext.Contains(match.Placement.Map, action.Position) ||
            action.Target != default && _indices.Find(poses, action.Target) < 0) return null;
        foreach (var id in action.Recipients.Ids)
        {
            int index = _indices.Find(poses, id);
            if (index < 0) return null;
            ref readonly var pose = ref poses[index];
            if (pose.Presentation.Owner != player) return null;
            if (action.Kind == UnitActionKind.Custom && !match.Actions.Accepts(action, pose)) return null;
        }
        return SimulationSession.ToCommand(action);
    }
}
