using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Godot;

/// <summary>A frozen selection. A host may hold it while picking a point or an entity.</summary>
public sealed record UnitActionRequest(UnitActionButton Button, EntitySet Recipients, bool Queued)
{
    public WorldCommand Command(WorldPosition? point = null, EntityId target = default)
    {
        if (Button.IsLocal) throw new InvalidOperationException("Local tools require an input mode.");
        if (point.HasValue != (Button.Target == UnitActionTarget.Point) ||
            (target != default) != (Button.Target == UnitActionTarget.Entity))
            throw new ArgumentException($"Expected {Button.Target} for '{Button.Binding.Id}'.");
        return SimulationSession.ToCommand(new(UnitActionKind.Custom, Recipients, point ?? default, target,
            Queued && Button.IsOrder, Button.Binding.Id));
    }
}

/// <summary>Scene-thread helper. Owns only the buttons it adds to the supplied container.</summary>
public sealed class UnitActionBar(Container parent, UnitActionMenu menu, Action<UnitActionRequest> activate,
    Func<ActionButtonBinding, Button>? createButton = null)
{
    private sealed class Entry(UnitActionButton card)
    {
        internal UnitActionButton Card = card;
        internal readonly List<EntityId> Ready = [];
        internal Button? View;
        internal bool Selected;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private Entry[] _ordered = [];
    public Func<string, string>? LocalizeLabel { get; init; }
    public bool HasButtons => _ordered.Length != 0;

    /// <summary>Pass the current selection on a new frame or selection change. No poses are retained.</summary>
    public void Refresh(uint player, IEnumerable<EntityPose> selection)
    {
        foreach (var entry in _ordered)
        {
            entry.Ready.Clear();
            entry.Selected = false;
        }
        bool changed = false;
        foreach (var pose in selection)
        {
            if (player == 0 || pose.Presentation.Owner != player) continue;
            foreach (var card in menu.ForType(pose.UnitType))
            {
                if (!_entries.TryGetValue(card.Binding.Id, out var entry))
                {
                    _entries.Add(card.Binding.Id, entry = new(card));
                    changed = true;
                }
                if (!entry.Selected) entry.Card = card;
                entry.Selected = true;
                if (card.IsReady(pose)) entry.Ready.Add(pose.Id);
            }
        }
        foreach (var entry in _ordered)
            if (!entry.Selected) { _entries.Remove(entry.Card.Binding.Id); changed = true; }

        if (changed)
        {
            foreach (var entry in _ordered)
            {
                parent.RemoveChild(entry.View!);
                if (!entry.Selected) entry.View!.QueueFree();
            }
            _ordered = _entries.Values.OrderBy(e => e.Card.Binding.Order)
                .ThenBy(e => e.Card.Binding.Id, StringComparer.Ordinal).ToArray();
            foreach (var entry in _ordered)
            {
                entry.View ??= Create(entry);
                parent.AddChild(entry.View);
            }
        }
        foreach (var entry in _ordered) entry.View!.Disabled = entry.Ready.Count == 0;
    }

    public Action<Button, string>? UpdateShortcut { get; init; }
    public Func<string, string>? ShortcutLabel { get; init; }
    private string Hint(ActionButtonBinding binding, string label)
    {
        var key = binding.Shortcut.Length == 0 ? binding.Hotkey : ShortcutLabel?.Invoke(binding.Shortcut);
        return string.IsNullOrEmpty(key) ? label : $"{label} · {key}";
    }

    public bool HandleShortcut(string id, bool shift = false)
    {
        if (string.IsNullOrEmpty(id)) return false;
        foreach (var entry in _ordered)
            if (entry.Card.Binding.Shortcut == id) return Invoke(entry, shift);
        return false;
    }

    public void RefreshLabels()
    {
        foreach (var entry in _ordered)
        {
            var binding = entry.Card.Binding;
            var label = LocalizeLabel?.Invoke(binding.Label) ?? binding.Label;
            var button = entry.View!;
            button.AccessibilityName = label;
            button.TooltipText = Hint(binding, label);
            UpdateShortcut?.Invoke(button, ShortcutLabel?.Invoke(binding.Shortcut) ?? "");
            if (createButton == null) button.Text = button.TooltipText;
        }
    }

    private Button Create(Entry entry)
    {
        var binding = entry.Card.Binding;
        if (LocalizeLabel != null) binding = binding with { Label = LocalizeLabel(binding.Label) };
        var hint = Hint(binding, binding.Label);
        var button = createButton?.Invoke(binding) ?? new Button
        {
            Text = hint, FocusMode = Control.FocusModeEnum.None,
            Icon = binding.Icon == null ? null : GD.Load<Texture2D>(binding.Icon)
        };
        button.TooltipText = hint;
        UpdateShortcut?.Invoke(button, ShortcutLabel?.Invoke(binding.Shortcut) ?? "");
        button.Pressed += () => Invoke(entry, Input.IsKeyPressed(Key.Shift));
        return button;
    }

    public bool HandleKey(Key key, bool shift = false)
    {
        if (key == Key.None) return false;
        foreach (var entry in _ordered)
            if (string.Equals(entry.Card.Binding.Hotkey, key.ToString(), StringComparison.OrdinalIgnoreCase))
                return Invoke(entry, shift);
        return false;
    }

    private bool Invoke(Entry entry, bool shift)
    {
        if (!entry.Selected || entry.Ready.Count == 0) return false;
        activate(new(entry.Card, new EntitySet(entry.Ready), shift && entry.Card.IsOrder));
        return true;
    }
}
