using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Local history of visible events. Store ground positions, never references to actors or frames.</summary>
internal sealed class MatchEventLog
{
    internal enum Kind { BaseAttack, Attack, BuildingLost, UnitLost, Captured, Lost, Built, Interception, Ping }
    private readonly record struct Entry(Kind Kind, double Seconds, WorldPosition Point, string Key,
        string? Sender = null, uint Player = 0, int Count = 1)
    {
        internal string Text => Sender == null ? Loc.Text(Key) : Loc.Format(Key, Loc.Player(Player, Sender));
    }
    private readonly AlertPreferences _preferences;
    private readonly MatchAlerts _alerts;
    private const int Capacity = 32, PageSize = 4;
    private readonly List<Entry> _entries = new(Capacity);
    private readonly Action<Vector2> _center;
    private readonly PanelContainer _panel = new()
    {
        Name = "MatchEvents", Visible = false, CustomMinimumSize = new(346, 0),
        SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin
    };
    private readonly Button _title, _newer, _older;
    private readonly Button[] _rows = new Button[PageSize];
    private int _first, _selected = -1;
    private bool _collapsed, _dirty;
    private double _seconds;

    internal MatchEventLog(TerminalHud hud, List<Control> panels, MatchChatOverlay? chat, Control globalActions, Action<Vector2> center, AlertPreferences preferences)
    {
        _center = center;
        _preferences = preferences;
        _alerts = new(hud);
        var stack = chat?.Stack ?? new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        if (chat == null) hud.Root.AddChild(stack);
        void Layout() => stack.Position = new(globalActions.Visible ? globalActions.OffsetRight + 8 : 14, 88);
        globalActions.VisibilityChanged += Layout;
        globalActions.Resized += Layout;
        Layout();
        stack.AddChild(_panel);
        stack.MoveChild(_panel, 0);
        panels.Add(_panel);
        _panel.AddThemeStyleboxOverride("panel", TerminalStyle.Box(new("#091820dc"), new("#3d626b"), 5));
        var list = new VBoxContainer();
        list.AddThemeConstantOverride("separation", 2);
        _panel.AddChild(list);
        var header = new HBoxContainer();
        list.AddChild(header);
        _title = ButtonFor("EventHeader");
        _title.Alignment = HorizontalAlignment.Left;
        _title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _title.Pressed += () => { _collapsed = !_collapsed; Refresh(); };
        header.AddChild(_title);
        _newer = ButtonFor("NewerEvents");
        _newer.Text = "‹";
        _newer.Pressed += () => { _first -= PageSize; Refresh(); };
        header.AddChild(_newer);
        _older = ButtonFor("OlderEvents");
        _older.Text = "›";
        _older.Pressed += () => { _first += PageSize; Refresh(); };
        header.AddChild(_older);
        for (int i = 0; i < PageSize; i++)
        {
            int row = i;
            var button = _rows[i] = ButtonFor($"MatchEvent{i}");
            button.Alignment = HorizontalAlignment.Left;
            button.ClipText = true;
            button.Pressed += () => Jump(_first + row);
            list.AddChild(button);
        }
        RefreshLanguage();
    }

    private static Button ButtonFor(string name) => new()
    {
        Name = name, FocusMode = Control.FocusModeEnum.None, Flat = true,
        CustomMinimumSize = new(26, 24), MouseDefaultCursorShape = Control.CursorShape.PointingHand
    };

    internal void RefreshLanguage()
    {
        _title.TooltipText = Loc.Text("events.toggle-log");
        _newer.TooltipText = Loc.Text("events.newer-events");
        _older.TooltipText = Loc.Text("events.older-events");
        if (_entries.Count != 0) Refresh();
    }

    internal void Clear()
    {
        _entries.Clear();
        _alerts.Clear();
        _first = 0;
        _selected = -1;
        _seconds = 0;
        _panel.Hide();
        _dirty = false;
    }

    internal void Ping(string? sender, WorldPosition point, uint player = 0)
    {
        Add(new(Kind.Ping, _seconds, point, sender == null ? "events.your-ping" : "events.ally-ping", sender, player));
        Refresh();
    }

    // Hosts pass events after applying the viewer's fog and observation rules.
    internal void Accept(in WorldEvent e, uint player, UnitCatalog catalog, int tickRate)
    {
        bool lost = e.Kind == WorldEventKind.OwnerChanged && e.PreviousOwner == player;
        if (player == 0 || e.Owner != player && !lost) return;
        double seconds = e.Tick / (double)tickRate;
        bool building = (uint)e.UnitType < catalog.Units.Count && catalog.Units[e.UnitType].Footprint != null;
        switch (e.Kind)
        {
            case WorldEventKind.Damaged:
                Add(new(building ? Kind.BaseAttack : Kind.Attack, seconds, e.Position,
                    building ? "events.our-base-is-under-attack" : "events.our-forces-are-under-attack"));
                break;
            case WorldEventKind.Destroyed:
                Add(new(building ? Kind.BuildingLost : Kind.UnitLost, seconds, e.Position,
                    building ? "events.structure-destroyed" : "events.unit-lost"));
                break;
            case WorldEventKind.OwnerChanged:
                Add(e.Owner == player ? new(Kind.Captured, seconds, e.Position, "events.structure-captured") :
                    new(Kind.Lost, seconds, e.Position, "events.we-lost-control-of-a-structure"));
                break;
            case WorldEventKind.ConstructionCompleted:
                Add(new(Kind.Built, seconds, e.Position, "events.construction-complete"));
                break;
            case WorldEventKind.ProjectileIntercepted:
                Add(new(Kind.Interception, seconds, e.Position, "events.missile-intercepted"));
                break;
        }
    }

    private void Add(Entry entry)
    {
        // Group volleys and nearby casualties, but keep distinct fronts and individual pings.
        if (entry.Kind != Kind.Ping)
        {
            const long radius = 8 * WorldPosition.UnitsPerCell;
            for (int i = 0; i < _entries.Count; i++)
            {
                var other = _entries[i];
                if (entry.Seconds - other.Seconds >= _preferences.EventSeconds) break;
                if (entry.Kind != other.Kind) continue;
                long dx = entry.Point.X - other.Point.X, dy = entry.Point.Y - other.Point.Y;
                if (dx * dx + dy * dy > radius * radius) continue;
                if (entry.Kind is not (Kind.BaseAttack or Kind.Attack))
                {
                    _entries[i] = other with { Count = other.Count + 1 };
                    _dirty = true;
                }
                return;
            }
        }
        _alerts.Notify(entry.Kind, entry.Point);
        if (_entries.Count == Capacity) _entries.RemoveAt(Capacity - 1);
        _entries.Insert(0, entry);
        _first = 0;
        _selected = -1;
        _dirty = true;
    }

    internal void Update(long tick, int tickRate)
    {
        _seconds = tick / (double)tickRate;
        Advance(Time.GetTicksMsec());
        if (_dirty) Refresh();
    }

    internal void Advance(ulong now) => _alerts.Advance(now, _preferences.SoundSeconds);

    internal bool JumpBack()
    {
        if (_entries.Count == 0) return false;
        Jump((_selected + 1) % _entries.Count);
        return true;
    }

    private void Jump(int index)
    {
        _selected = index;
        _first = index / PageSize * PageSize;
        var point = _entries[index].Point;
        _center(new Vector2(point.X, point.Y) / WorldPosition.UnitsPerCell);
        Refresh();
    }

    private void Refresh()
    {
        _dirty = false;
        _panel.Show();
        _title.Text = Loc.Format("events.heading", (_collapsed ? "▸" : "▾"), _first + 1, Math.Min(_first + PageSize, _entries.Count), _entries.Count);
        _newer.Disabled = _first == 0;
        _older.Disabled = _first + PageSize >= _entries.Count;
        _newer.Visible = _older.Visible = !_collapsed && _entries.Count > PageSize;
        for (int i = 0; i < PageSize; i++)
        {
            var row = _rows[i];
            int index = _first + i;
            row.Visible = !_collapsed && index < _entries.Count;
            if (!row.Visible) continue;
            var entry = _entries[index];
            long seconds = (long)entry.Seconds;
            string count = entry.Count > 1 ? $" ×{entry.Count}" : "";
            string text = entry.Text;
            row.Text = $"{seconds / 60:00}:{seconds % 60:00}    {text}{count}";
            row.TooltipText = Loc.Format("events.focus", text);
            row.Modulate = entry.Kind switch
            {
                Kind.BaseAttack or Kind.Attack or Kind.BuildingLost or Kind.UnitLost or Kind.Lost => new("#ffae91"),
                Kind.Ping => new("#78e7fa"),
                _ => new("#97efbd")
            };
            row.Flat = index != _selected;
        }
    }
}
