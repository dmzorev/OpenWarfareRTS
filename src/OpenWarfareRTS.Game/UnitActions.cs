using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Game;

public sealed partial class GameRegistration
{
    /// <summary>Instant action on a trait. Return false without changing state to refuse the request.</summary>
    public void AddUnitAction<T>(string id, string traitKey, UnitActionTarget target,
        Func<T, UnitActionContext, bool> execute, Func<T, long, bool>? ready = null) where T : class, IUnitTrait
    {
        ArgumentNullException.ThrowIfNull(execute);
        Owner.Behaviors.Commands.Add(new(_id, _version, id, traitKey, target,
            (state, tick) => ready?.Invoke((T)state, tick) ?? true,
            (state, context) => execute((T)state, context), null, null) { TraitType = typeof(T) });
    }

    /// <summary>Persistent, queueable order. Start must validate before mutation. Advance calls Complete when done.</summary>
    public void AddOrder<T>(string id, string traitKey, UnitActionTarget target,
        Func<T, OrderExecution, bool> start, Action<T, OrderExecution> advance,
        Func<T, long, bool>? ready = null) where T : class, IUnitTrait
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(advance);
        Owner.Behaviors.Commands.Add(new(_id, _version, id, traitKey, target,
            (state, tick) => ready?.Invoke((T)state, tick) ?? true, null,
            (state, actor) => start((T)state, actor), (state, actor) => advance((T)state, actor)) { TraitType = typeof(T) });
    }

    /// <summary>Optional local presentation. The ID must name a registered custom action or order.</summary>
    public void AddActionButton(ActionButtonBinding button) => Owner.Behaviors.Commands.AddButton(button);
}

public sealed record UnitActionButton(ActionButtonBinding Binding, UnitActionTarget Target, bool IsOrder, int UnitType, int Slot)
{
    public bool IsLocal => Slot == -1;
    public bool IsReady(in EntityPose pose) => pose.UnitType == UnitType && (IsLocal || (pose.ReadyActions & (1UL << Slot)) != 0);
}

/// <summary>Read-only action metadata compiled for the effective map catalog, including derived types.</summary>
public sealed class UnitActionMenu
{
    private readonly Dictionary<int, IReadOnlyList<UnitActionButton>> _buttons = [];
    private readonly UnitCommandRegistry _registry;
    internal UnitCommandSet? Commands { get; }

    internal UnitActionMenu(UnitCatalog catalog, IReadOnlyCollection<UnitCommand> commands,
        IReadOnlyDictionary<string, ActionButtonBinding> buttons, UnitCommandRegistry registry)
    {
        _registry = registry;
        if (commands.Count != 0) Commands = new(catalog.Units.Count, catalog.Traits.Keys(), commands);
        if (Commands == null && registry.Local.Count == 0) return;
        var local = registry.Local.Count == 0 ? null : catalog.Traits.Keys().ToLookup(t => t.UnitType, t => t.Key);
        for (int type = 0; type < catalog.Units.Count; type++)
        {
            ReadOnlySpan<UnitCommand> entries = Commands == null ? [] : Commands.ForType(type);
            if (entries.IsEmpty && local == null) continue;
            var cards = new List<UnitActionButton>();
            var hotkeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Length; i++)
            {
                var command = entries[i];
                if (!buttons.TryGetValue(command.Id, out var button) || button.Hidden) continue;
                cards.Add(new(button, command.Target, command.IsOrder, type, i));
            }
            if (local != null)
                foreach (var (id, tool) in registry.Local)
                    if (!buttons[id].Hidden && local[type].Contains(tool.Key))
                        cards.Add(new(buttons[id], tool.Target, tool.Queueable, type, -1));
            foreach (var card in cards)
                if (card.Binding.Hotkey.Length > 0 && !hotkeys.Add(card.Binding.Hotkey))
                    throw new ArgumentException($"Duplicate custom hotkey '{card.Binding.Hotkey}' on '{catalog.Units[type].Id}'.");
            if (cards.Count != 0) _buttons.Add(type, Array.AsReadOnly(cards.OrderBy(c => c.Binding.Order)
                .ThenBy(c => c.Binding.Id, StringComparer.Ordinal).ToArray()));
        }
    }

    public IReadOnlyList<UnitActionButton> ForType(int unitType) => _buttons.GetValueOrDefault(unitType) ?? [];
    internal bool Ready(string id, in EntityPose pose)
    {
        if (_buttons.TryGetValue(pose.UnitType, out var cards))
            for (int i = 0; i < cards.Count; i++)
                if (cards[i].Binding.Id == id) return cards[i].IsReady(pose);
        return false;
    }

    internal IInputMode CreateMode(string id) => _registry.CreateMode(id);
    public CursorBinding? Cursor(string id) => _registry.Cursors.GetValueOrDefault(id);
    public bool HasButtons => _buttons.Count != 0;
}

internal sealed class UnitCommandRegistry
{
    private readonly Dictionary<string, UnitCommand> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActionButtonBinding> _buttons = new(StringComparer.Ordinal);
    private UnitCommand[] _active = [];
    internal readonly Dictionary<string, CursorBinding> Cursors = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, (string Key, UnitActionTarget Target, bool Queueable)> Local = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<IInputMode>> _modes = new(StringComparer.Ordinal);

    internal void AddCursor(CursorBinding cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (!MatchRule.ValidId(cursor.Id) || !Cursors.TryAdd(cursor.Id, cursor))
            throw new ArgumentException($"Invalid or duplicate cursor '{cursor.Id}'.");
    }

    internal void AddMode(string id, Func<IInputMode> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        if (!MatchRule.ValidId(id) || !_modes.TryAdd(id, create))
            throw new ArgumentException($"Invalid or duplicate input mode '{id}'.");
    }

    internal void AddLocal(ActionButtonBinding button, string key, UnitActionTarget target, Func<IInputMode> create, bool queueable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (target is not (UnitActionTarget.Point or UnitActionTarget.Entity))
            throw new ArgumentOutOfRangeException(nameof(target));
        AddButton(button);
        AddMode(button.Id, create);
        Local.Add(button.Id, (key, target, queueable));
    }

    internal IInputMode CreateMode(string id) => _modes.TryGetValue(id, out var create)
        ? create() ?? throw new InvalidOperationException($"Null input mode for '{id}'.") : new TargetSelector();

    internal void Add(UnitCommand command)
    {
        if (!MatchRule.ValidId(command.Id) || !Enum.IsDefined(command.Target) ||
            string.IsNullOrWhiteSpace(command.TraitKey) || !_definitions.TryAdd(command.Id, command))
            throw new ArgumentException($"Invalid or duplicate custom action '{command.Id}'.");
    }

    internal void AddButton(ActionButtonBinding button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!MatchRule.ValidId(button.Id) || string.IsNullOrWhiteSpace(button.Label) || button.Cursor == null || button.Hotkey is null or { Length: > 32 } ||
            !_buttons.TryAdd(button.Id, button))
            throw new ArgumentException($"Invalid or duplicate action button '{button.Id}'.");
    }

    internal ILookup<string, UnitCommand> Resolve(UnitTraits traits, UnitBehaviors behaviors)
    {
        foreach (var (id, tool) in Local)
        {
            var parts = tool.Key.Split('@');
            if (_definitions.ContainsKey(id) || parts.Length > 2 || parts.Any(string.IsNullOrWhiteSpace) ||
                !behaviors.Bindings.ContainsKey(parts[0]))
                throw new ArgumentException($"Input mode '{id}' conflicts with a command or requires an unknown trait '{tool.Key}'.");
        }
        foreach (var (id, button) in _buttons)
        {
            if (!_definitions.ContainsKey(id) && !Local.ContainsKey(id))
                throw new ArgumentException($"Button refers to unknown action '{id}'.");
            if (button.Cursor.Length != 0 && !Cursors.ContainsKey(button.Cursor))
                throw new ArgumentException($"Button '{id}' refers to unknown cursor '{button.Cursor}'.");
        }
        foreach (var id in _modes.Keys)
            if (!Local.ContainsKey(id) && (!_buttons.ContainsKey(id) || _definitions[id].Target == UnitActionTarget.None))
                throw new ArgumentException($"Input mode '{id}' needs a targeted action button.");
        foreach (var command in _definitions.Values)
        {
            var parts = command.TraitKey.Split('@');
            if (parts.Length > 2 || parts.Any(string.IsNullOrWhiteSpace) || !behaviors.Bindings.ContainsKey(parts[0]))
                throw new ArgumentException($"Action '{command.Id}' requires a stateful trait '{command.TraitKey}'.");
        }
        if (_definitions.Count > 0)
        {
            var keys = traits.Keys().Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
            _active = _definitions.Values.Where(c => keys.Contains(c.TraitKey)).OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
        }
        return _active.ToLookup(c => c.Module);
    }

    internal UnitActionMenu ForMap(UnitCatalog catalog) => new(catalog, _active, _buttons, this);
}
