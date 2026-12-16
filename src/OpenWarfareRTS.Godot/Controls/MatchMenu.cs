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
        Text = "Радар в цветах игроков",
        TooltipText = "Радар сразу показывает владельца. После определения типа цели возможна автоатака. По меткам без типа стреляют только по приказу, если позволяет оружие."
    };

    internal ColorRect Root { get; }
    internal ScrollContainer MenuPage { get; }
    internal ScrollContainer SettingsPage { get; }
    internal VBoxContainer Menu { get; }
    private readonly VBoxContainer _settings = new();
    private readonly Action<VBoxContainer> _populate;

    internal MatchMenu(Node parent, Theme theme, Action resume, Action<VBoxContainer> populate)
    {
        _populate = populate;
        var layer = new CanvasLayer { Layer = 30 };
        parent.AddChild(layer);
        Root = new ColorRect { Color = new(0, 0, 0, 0.65f), Visible = false, Theme = theme };
        layer.AddChild(Root);
        Root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Menu = AddPage("MatchMenuPage", "МЕНЮ МАТЧА", 280, out var menuPage);
        MenuPage = menuPage;
        var settings = AddPage("MatchSettingsPage", "НАСТРОЙКИ", 460, out var settingsPage);
        SettingsPage = settingsPage;
        SettingsPage.Hide();
        settings.AddChild(TerminalButton("‹ Назад", "Esc", () => ShowSettings(false)));
        settings.AddChild(_settings);
        Menu.AddChild(TerminalButton("Продолжить", "Esc", resume));
        var settingsButton = TerminalButton("Настройки", "Управление и отображение", () => ShowSettings(true));
        settingsButton.Name = "MatchSettings";
        Menu.AddChild(settingsButton);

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
            column.AddChild(TerminalStyle.Heading(title));
            column.CustomMinimumSize = new(width, 0);
            return column;
        }
    }

    internal void ShowSettings(bool open)
    {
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
        var row = new HBoxContainer();
        controls.AddChild(row);
        row.AddChild(new Label { Text = "Имя игрока", VerticalAlignment = VerticalAlignment.Center });
        var field = new LineEdit
        {
            Name = "PlayerName", Text = current, MaxLength = limit, PlaceholderText = "По номеру места",
            TooltipText = $"До {limit} символов. Имя появится в лобби и чате при следующем подключении.",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClearButtonEnabled = true
        };
        row.AddChild(field);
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
        AddCheck(controls, "Показывать здоровье всех объектов", all, toggle).Name = "AllHealth";

    internal static void AddScrolling(VBoxContainer controls, bool enabled, float speed,
        Action<bool> toggle, Action<float> changeSpeed)
    {
        AddCheck(controls, "Прокрутка у края", enabled, toggle);
        controls.AddChild(new Label { Text = "Скорость прокрутки у края" });
        var slider = new HSlider { MinValue = 0.2, MaxValue = 1.4, Step = 0.1, Value = speed, FocusMode = Control.FocusModeEnum.None };
        slider.ValueChanged += value => changeSpeed((float)value);
        controls.AddChild(slider);
    }

    internal static OptionButton AddRadarStyle(VBoxContainer controls, ContactDisplayStyle current, Action<ContactDisplayStyle> change)
    {
        var option = AddChoice(controls, "Отображение радарных контактов", "RadarStyle",
            ["Иконки", "Модели зданий", "Все модели"], (int)current, value => change((ContactDisplayStyle)value));
        option.TooltipText = "В режиме «Все модели» разведанный юнит считается опознанным объектом, пока радар его сопровождает. " +
            "По нему может стрелять оружие с требованием опознания. Для оружия, требующего прямой видимости, нужен обзор.";
        return option;
    }

    internal static OptionButton AddFogStyle(VBoxContainer controls, FogDisplayStyle current, Action<FogDisplayStyle> change) =>
        AddChoice(controls, "Отображение тумана", "FogStyle",
            ["Точная сетка", "Круги обзора", "Круги и сетка", "Мягкие границы"], (int)current,
            value => change((FogDisplayStyle)value));

    internal static void AddOrderLines(VBoxContainer controls, OrderLineStyle current, Action<OrderLineStyle> change) =>
        AddChoice(controls, "Линии приказов", "OrderLineStyle", OrderLines.Labels,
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
