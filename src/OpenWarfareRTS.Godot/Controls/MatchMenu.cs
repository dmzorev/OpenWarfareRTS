using Godot;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Rendering;
using static OpenWarfareRTS.Godot.Controls.HudTiles;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class MatchMenu
{
    internal static CheckButton RadarOption() => new()
    {
        Name = "ColoredRadar",
        Text = Loc.Text("settings.use-player-colors-on-radar"),
        TooltipText = Loc.Text("settings.radar-help")
    };

    internal ColorRect Root { get; }
    internal ScrollContainer MenuPage { get; }
    internal ScrollContainer SettingsPage { get; }
    internal VBoxContainer Menu { get; }
    private readonly VBoxContainer _settings = new();
    private readonly Action<VBoxContainer> _populate;

    internal MatchMenu(MatchText text, Node parent, Theme theme, Action resume, Action<VBoxContainer> populate,
        Func<LocalSaveControls?>? saves = null)
    {
        _populate = populate;
        var layer = new CanvasLayer { Layer = 30 };
        parent.AddChild(layer);
        Root = new ColorRect { Color = new(0, 0, 0, 0.65f), Visible = false, Theme = theme };
        layer.AddChild(Root);
        Root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Menu = AddPage("MatchMenuPage", "settings.match-menu", 280, out var menuPage);
        MenuPage = menuPage;
        var settings = AddPage("MatchSettingsPage", "settings.heading", 460, out var settingsPage);
        SettingsPage = settingsPage;
        SettingsPage.Hide();
        settings.AddChild(text.Button("settings.back", "Esc", () => ShowSettings(false)));
        settings.AddChild(_settings);
        Menu.AddChild(text.Button("settings.resume", "Esc", resume));
        var settingsButton = text.Button("settings.open-settings", "settings.controls-and-display", () => ShowSettings(true));
        settingsButton.Name = "MatchSettings";
        Menu.AddChild(settingsButton);
        if (saves != null)
        {
            var slots = new VBoxContainer { Visible = false };
            Menu.AddChild(slots);
            void Slot(string name, string label, string tip, Action<LocalSaveControls> run)
            {
                var button = text.Button(label, tip, () =>
                {
                    if (saves() is not { Busy: false } controls) return;
                    resume();
                    run(controls);
                });
                button.Name = name;
                slots.AddChild(button);
            }
            Slot("QuickSave", "menu.quick-save", "Ctrl+F5", c => c.Save());
            Slot("QuickLoad", "menu.quick-load", "Ctrl+F9", c => c.Load());
            Slot("LoadAutosave", "menu.load-autosave", "Ctrl+Shift+F9", c => c.Load(true));
            Root.VisibilityChanged += () => slots.Visible = Root.Visible && saves() != null;
        }

        VBoxContainer AddPage(string name, string title, int width, out ScrollContainer page)
        {
            page = new ScrollContainer { Name = name, FollowFocus = true };
            Root.AddChild(page);
            page.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect, margin: 16);
            var center = new CenterContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            };
            page.AddChild(center);
            var panel = new PanelContainer();
            center.AddChild(panel);
            var column = new VBoxContainer();
            panel.AddChild(column);
            var heading = TerminalStyle.Heading("");
            text.Bind(() => heading.Text = Loc.Text(title));
            column.AddChild(heading);
            column.CustomMinimumSize = new(width, 0);
            return column;
        }
    }

    internal void RefreshSettings()
    {
        if (!SettingsPage.Visible) return;
        int scroll = SettingsPage.ScrollVertical;
        ShowSettings(true);
        SettingsPage.ScrollVertical = scroll;
    }

    internal void ShowSettings(bool open)
    {
        if (!open && !HotkeyEditor.ConfirmLeave(() => ShowSettings(false))) return;
        if (open)
        {
            foreach (var child in _settings.GetChildren())
            {
                _settings.RemoveChild(child);
                child.QueueFree();
            }
            _populate(_settings);
            SettingsPage.ScrollVertical = 0;
        }
        MenuPage.Visible = !open;
        SettingsPage.Visible = open;
    }

    internal static void AddPlayerName(VBoxContainer controls, string current, int limit, Func<string, string> save)
    {
        controls.AddChild(new Label { Text = Loc.Text("settings.player-name") });
        var field = new LineEdit
        {
            Name = "PlayerName", Text = current, MaxLength = limit, PlaceholderText = Loc.Text("settings.use-slot-number"),
            ClearButtonEnabled = true
        };
        controls.AddChild(field);
        controls.AddChild(new Label
        {
            Text = Loc.Format("settings.player-name-help", limit), Modulate = new("#aac4cb"),
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        });
        void Commit()
        {
            if (field.Text != current) field.Text = current = save(field.Text);
        }
        field.TextSubmitted += _ => Commit();
        field.FocusExited += Commit;
        field.VisibilityChanged += () => { if (!field.IsVisibleInTree()) Commit(); };
    }

    internal static CheckButton AddCheck(VBoxContainer controls, string label, bool current, Action<bool> change)
    {
        var button = new CheckButton { Text = label, ButtonPressed = current, FocusMode = Control.FocusModeEnum.None };
        button.Toggled += value => change(value);
        controls.AddChild(button);
        return button;
    }

    internal static void AddHealth(VBoxContainer controls, bool all, Action<bool> toggle) =>
        AddCheck(controls, Loc.Text("settings.show-all-health-bars"), all, toggle).Name = "AllHealth";

    internal static void AddScrolling(VBoxContainer controls, bool enabled, float speed,
        Action<bool> toggle, Action<float> changeSpeed)
    {
        AddCheck(controls, Loc.Text("settings.edge-scrolling"), enabled, toggle).Name = "EdgeScrolling";
        controls.AddChild(new Label { Text = Loc.Text("settings.edge-scroll-speed") });
        var slider = new HSlider { MinValue = 0.2, MaxValue = 1.4, Step = 0.1, Value = speed, FocusMode = Control.FocusModeEnum.None };
        slider.ValueChanged += value => changeSpeed((float)value);
        controls.AddChild(slider);
    }

    internal static OptionButton AddRadarStyle(VBoxContainer controls, ContactDisplayStyle current, Action<ContactDisplayStyle> change)
    {
        var option = AddChoice(controls, Loc.Text("settings.radar-contacts"), "RadarStyle",
            [Loc.Text("settings.icons"), Loc.Text("settings.building-models"), Loc.Text("settings.all-models")], (int)current, value => change((ContactDisplayStyle)value));
        option.TooltipText = Loc.Text("settings.radar-tracking") +
            Loc.Text("settings.radar-targeting");
        return option;
    }

    internal static OptionButton AddFogStyle(VBoxContainer controls, FogDisplayStyle current, Action<FogDisplayStyle> change) =>
        AddChoice(controls, Loc.Text("settings.fog-of-war-display"), "FogStyle",
            [Loc.Text("settings.exact-grid"), Loc.Text("settings.vision-circles"), Loc.Text("settings.circles-and-grid"), Loc.Text("settings.soft-edges")], (int)current,
            value => change((FogDisplayStyle)value));

    internal static void AddOrderLines(VBoxContainer controls, OrderLineStyle current, Action<OrderLineStyle> change) =>
        AddChoice(controls, Loc.Text("settings.order-lines"), "OrderLineStyle", OrderLines.Labels,
            Array.IndexOf(OrderLines.Styles, current), value => change(OrderLines.Styles[value]));

    internal static OptionButton AddChoice(VBoxContainer controls, string label, string name, string[] items,
        int current, Action<int> change)
    {
        controls.AddChild(new Label { Text = label });
        var option = new OptionButton { Name = name, FocusMode = Control.FocusModeEnum.None };
        foreach (var item in items) option.AddItem(item);
        option.Select(current);
        option.ItemSelected += value => change((int)value);
        controls.AddChild(option);
        return option;
    }
}
