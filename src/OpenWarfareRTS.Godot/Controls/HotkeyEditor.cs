using Godot;
using OpenWarfareRTS.Game;
using static OpenWarfareRTS.Godot.Controls.Hotkeys;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class HotkeyEditor
{
    // One foreground settings page per client. Keep no scene references after it disappears.
    private static HotkeyEditor? _visible;
    private readonly Action _save;
    private Profile _draft = Current.Copy();
    private readonly string[] _presets = Presets.Keys.ToArray();
    private readonly OptionButton _preset = new() { Name = "HotkeyPreset", FitToLongestItem = false };
    private readonly LineEdit _search = new() { Name = "HotkeySearch", ClearButtonEnabled = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly VBoxContainer _rows = new();
    private readonly Label _message = new() { Name = "HotkeyMessage", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly HBoxContainer _choices = new();
    private readonly Button _apply, _undo, _reset;
    private readonly Dictionary<Slot, Button> _cells = [];
    private readonly Dictionary<string, Button> _resets = [];
    private Slot? _recording;
    private bool _prompt;

    internal HotkeyEditor(VBoxContainer page, Action save)
    {
        _save = save;
        _message.AddThemeFontSizeOverride("font_size", 14);
        var top = new HBoxContainer();
        foreach (var id in _presets) _preset.AddItem(Loc.Text(Presets[id].Name));
        _preset.CustomMinimumSize = new(160, 0);
        _preset.ItemSelected += i => { _draft.Preset = _presets[i]; Refresh(); };
        _search.AddThemeFontSizeOverride("font_size", 14);
        _search.PlaceholderText = Loc.Text("hotkeys.search");
        _search.TextChanged += _ => Filter();
        top.AddChild(_preset);
        top.AddChild(_search);
        page.AddChild(top);
        var header = new HBoxContainer();
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        foreach (string key in new[] { "primary", "secondary" })
            header.AddChild(new Label { Text = Loc.Text("hotkeys." + key), CustomMinimumSize = new(106, 0), HorizontalAlignment = HorizontalAlignment.Center });
        header.AddChild(new Control { CustomMinimumSize = new(36, 0) });
        page.AddChild(header);
        var scroll = new ScrollContainer { Name = "HotkeyScroll", CustomMinimumSize = new(0, 204),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        _rows.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(_rows);
        page.AddChild(scroll);
        page.AddChild(_message);
        page.AddChild(_choices);
        var bottom = new HBoxContainer();
        _reset = Add(bottom, "reset", () => { _draft.Maps[_draft.Preset] = new(Defaults[_draft.Preset]); Refresh(); });
        bottom.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _undo = Add(bottom, "cancel", () => { _draft = Current.Copy(); Refresh(); });
        _apply = Add(bottom, "apply", () => Commit());
        page.AddChild(bottom);

        page.VisibilityChanged += () =>
        {
            if (page.IsVisibleInTree())
            {
                _visible = this;
                if (_cells.Count == 0) BuildRows();
                _draft = Current.Copy();
                Refresh();
            }
            else if (_visible == this) _visible = null;
        };
        page.TreeExiting += () => { if (_visible == this) _visible = null; };
        if (page.IsInsideTree()) page.GetWindow().FocusExited += CancelRecording;
        else page.Ready += () => page.GetWindow().FocusExited += CancelRecording;
        page.TreeExiting += () => page.GetWindow().FocusExited -= CancelRecording;
    }

    private void CancelRecording()
    {
        if (_recording != null) Refresh();
    }

    private static Button Add(Container parent, string key, Action action)
    {
        var b = HudTiles.TerminalButton(Loc.Text("hotkeys." + key), "", action);
        b.Name = "Hotkey" + char.ToUpperInvariant(key[0]) + key[1..];
        parent.AddChild(b);
        return b;
    }

    private void BuildRows()
    {
        foreach (var group in Actions.GroupBy(p => p.Value.Group))
        {
            var heading = new Label { Text = Loc.Text("hotkeys.group-" + group.Key), Modulate = new("#90f5e5") };
            _rows.AddChild(heading);
            foreach (var (id, def) in group)
            {
                var row = new HBoxContainer();
                var label = new Label { Text = Loc.Text(def.Name), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = Control.MouseFilterEnum.Pass,
                    TooltipText = $"{Loc.Text(def.Name)} · {id}\n{Loc.Text("hotkeys.context-" + def.Context)}" +
                        (def.Queue ? "\n" + Loc.Text("hotkeys.queue") : "") };
                label.AddThemeFontSizeOverride("font_size", 14);
                row.AddChild(label);
                for (int i = 0; i < 2; i++)
                {
                    var slot = new Slot(id, i);
                    var cell = HudTiles.TerminalButton("", "", () => Record(slot));
                    cell.Name = "Bind-" + id.Replace('.', '-') + "-" + i;
                    cell.CustomMinimumSize = new(106, 32);
                    cell.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    cell.AddThemeFontSizeOverride("font_size", 13);
                    row.AddChild(cell);
                    _cells.Add(slot, cell);
                }
                var reset = HudTiles.TerminalButton("↶", Loc.Text("hotkeys.reset"), () => ResetRow(id));
                reset.CustomMinimumSize = new(32, 0);
                _resets.Add(id, reset);
                row.AddChild(reset);
                _rows.AddChild(row);
            }
        }
        _rows.AddChild(new Label { Text = Loc.Text("hotkeys.empty") });
    }

    private void Filter()
    {
        string query = _search.Text.Trim().Replace(" ", "");
        bool found = false;
        int n = 0;
        foreach (var group in Actions.GroupBy(p => p.Value.Group))
        {
            var heading = _rows.GetChild<Label>(n++);
            heading.Visible = false;
            foreach (var (id, def) in group)
            {
                bool match = Contains(id) || Contains(Loc.Text(def.Name)) || Contains(heading.Text) ||
                    Contains(Display(_draft.Map[new(id, 0)])) || Contains(Display(_draft.Map[new(id, 1)]));
                _rows.GetChild<Control>(n++).Visible = match;
                if (match) heading.Visible = found = true;
            }
        }
        _rows.GetChild<Control>(n).Visible = !found;
        bool Contains(string value) => value.Replace(" ", "").Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void Refresh()
    {
        _recording = null;
        _prompt = false;
        foreach (var child in _choices.GetChildren()) { _choices.RemoveChild(child); child.QueueFree(); }
        _message.Visible = _choices.Visible = false;
        _search.Editable = true;
        _preset.Select(Array.IndexOf(_presets, _draft.Preset));
        foreach (var (id, reset) in _resets) reset.Disabled = true;
        foreach (var (slot, cell) in _cells)
        {
            var value = _draft.Map[slot];
            bool changed = value != Defaults[_draft.Preset][slot];
            if (changed) _resets[slot.Id].Disabled = false;
            cell.Modulate = changed ? new("#90f5e5") : Colors.White;
            cell.Text = value == default ? "+" : Display(value);
            cell.TooltipText = Loc.Text(Actions[slot.Id].Name) + " · " + (value == default ? Loc.Text("hotkeys.unbound") : cell.Text);
        }
        _reset.Disabled = _resets.Values.All(b => b.Disabled);
        _apply.Disabled = _undo.Disabled = !_draft.Changed;
        Filter();
    }

    private void Prompt(string text)
    {
        _prompt = true;
        _message.Text = text;
        _message.Visible = _choices.Visible = true;
        _apply.Disabled = _undo.Disabled = _reset.Disabled = true;
    }

    private void Record(Slot slot)
    {
        _search.ReleaseFocus();
        Refresh();
        _recording = slot;
        _search.Editable = false;
        _cells[slot].Text = "…";
        Prompt(Loc.Format("hotkeys.capture-key", Loc.Text(Actions[slot.Id].Name)));
        Add(_choices, "clear", () => { _draft.Map[slot] = default; Refresh(); });
        Add(_choices, "cancel", Refresh);
    }

    internal static bool Handle(InputEvent input, Viewport viewport)
    {
        if (_visible is not { _prompt: true } editor || input is not InputEventKey { Pressed: true } key) return false;
        viewport.SetInputAsHandled();
        if (key.Echo) return true;
        var code = Code(key);
        if (code == Key.Escape) editor.Refresh();
        else if (editor._recording is { } slot && Assignable(code)) editor.Change(slot, Capture(key));
        return true;
    }

    private void Change(Slot slot, Hotkey value)
    {
        Refresh();
        var map = _draft.Map;
        var conflicts = Conflicts(map, slot, value).ToArray();
        if (conflicts.Length == 0) { map[slot] = value; Refresh(); return; }
        Prompt(Loc.Format("hotkeys.conflict", Display(value), Loc.Text(Actions[slot.Id].Name),
            string.Join(", ", conflicts.Select(c => Loc.Text(Actions[c.Id].Name)))));
        var old = map[slot];
        if (conflicts.Length == 1 && old != default && !Conflicts(map, conflicts[0], old).Any(c => c != slot))
            Add(_choices, "swap", () => { map[conflicts[0]] = old; map[slot] = value; Refresh(); });
        Add(_choices, "replace", () =>
        {
            foreach (var other in conflicts) map[other] = default;
            map[slot] = value;
            Refresh();
        });
        Add(_choices, "cancel", Refresh);
    }

    private void ResetRow(string id)
    {
        Refresh();
        var candidate = new Dictionary<Slot, Hotkey>(_draft.Map);
        Slot[] slots = [new(id, 0), new(id, 1)];
        foreach (var slot in slots) candidate[slot] = Defaults[_draft.Preset][slot];
        foreach (var slot in slots)
        {
            var conflicts = Conflicts(candidate, slot, candidate[slot]).ToArray();
            if (conflicts.Length == 0) continue;
            Prompt(Loc.Format("hotkeys.conflict", Display(candidate[slot]), Loc.Text(Actions[id].Name),
                string.Join(", ", conflicts.Select(c => Loc.Text(Actions[c.Id].Name)))));
            Add(_choices, "replace", () =>
            {
                foreach (var target in slots)
                    foreach (var other in Conflicts(candidate, target, candidate[target]).ToArray()) candidate[other] = default;
                _draft.Maps[_draft.Preset] = candidate;
                Refresh();
            });
            Add(_choices, "cancel", Refresh);
            return;
        }
        _draft.Maps[_draft.Preset] = candidate;
        Refresh();
    }

    private bool Commit()
    {
        if (!Apply(_draft))
        {
            _message.Text = Loc.Text("settings.could-not-save-game-settings");
            _message.Visible = true;
            return false;
        }
        _save();
        Refresh();
        return true;
    }

    internal static bool ConfirmLeave(Action leave)
    {
        if (_visible is not { } editor) return true;
        editor.Refresh();
        if (!editor._draft.Changed) return true;
        editor.Prompt(Loc.Text("hotkeys.unsaved"));
        Add(editor._choices, "apply", () => { if (editor.Commit()) leave(); });
        Add(editor._choices, "discard", () => { editor._draft = Current.Copy(); editor.Refresh(); leave(); });
        Add(editor._choices, "cancel", editor.Refresh);
        return false;
    }
}
