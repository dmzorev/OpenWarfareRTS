using System;
using Godot;
using OpenWarfareRTS.Godot.Rendering;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private const string TerminalSettingsPath = "user://terminal.cfg";
    private bool _followProductionSelection = true;
    private OrderLineStyle _orderLineStyle = OrderLineStyle.Dashed;
    private bool _showUnitShadows = true;
    private ScrollContainer? _matchMenuPage, _matchSettingsPage;
    private VBoxContainer? _matchSettingsControls;
    private OptionButton? _layoutOption;
    private CheckButton? _fullscreenButton;

    private bool IsSettingsCheck => _verifySkirmish || _verifyMatchSetup || _verifyMenu || _jammingScenario && _verifySimulation;

    private void LoadTerminalSettings(bool loadView)
    {
        if (IsSettingsCheck) return;
        var settings = new ConfigFile();
        settings.Load(TerminalSettingsPath);
        _rightHud = (bool)settings.GetValue("hud", "right", true);
        _edgeScroll = (bool)settings.GetValue("camera", "edge_scroll", true);
        _edgeSpeed = Mathf.Clamp((float)settings.GetValue("camera", "edge_speed", 0.7f), 0.2f, 1.4f);
        _allHealth = (bool)settings.GetValue("hud", "all_health", false);
        _followProductionSelection = ReadFollowProductionSelection(settings);
        LoadRangeSettings(settings);
        _orderLineStyle = OrderLines.ReadStyle((int)settings.GetValue("view", "order_lines", (int)_orderLineStyle));
        if ((bool)settings.GetValue("display", "exclusive_fullscreen", false))
            SetTerminalFullscreen(true, save: false);
        if (!loadView) return;
        _showUnitShadows = ReadUnitShadows(settings);

        var legacy = new ConfigFile();
        legacy.Load("user://menu.cfg");
        _fogStyle = (FogDisplayStyle)Math.Clamp((int)settings.GetValue("view", "fog", legacy.GetValue("view", "fog", (int)_fogStyle)), 0, 2);
        _radarStyle = (ContactDisplayStyle)Math.Clamp((int)settings.GetValue("view", "radar", legacy.GetValue("view", "radar", (int)_radarStyle)), 0, 2);
    }

    private static bool ReadFollowProductionSelection(ConfigFile settings) =>
        (bool)settings.GetValue("controls", "follow_production_selection", true);

    private static bool ReadUnitShadows(ConfigFile settings) => (bool)settings.GetValue("display", "unit_shadows", true);

    private void WriteTerminalSettings(ConfigFile settings)
    {
        settings.SetValue("hud", "right", _rightHud);
        settings.SetValue("hud", "all_health", _allHealth);
        settings.SetValue("camera", "edge_scroll", _edgeScroll);
        settings.SetValue("camera", "edge_speed", _edgeSpeed);
        settings.SetValue("controls", "follow_production_selection", _followProductionSelection);
        settings.SetValue("display", "exclusive_fullscreen", _exclusiveFullscreen);
        settings.SetValue("display", "unit_shadows", _showUnitShadows);
        settings.SetValue("view", "fog", (int)_fogStyle);
        settings.SetValue("view", "radar", (int)_radarStyle);
        settings.SetValue("view", "order_lines", (int)_orderLineStyle);
        SaveRangeSettings(settings);
    }

    private void SaveTerminalSettings()
    {
        if (IsSettingsCheck) return;
        var settings = new ConfigFile();
        WriteTerminalSettings(settings);
        if (settings.Save(TerminalSettingsPath) != Error.Ok) GD.PushWarning("Не удалось сохранить настройки игры.");
    }

    private void AddSettingsControls(VBoxContainer controls)
    {
        controls.AddChild(TerminalHeading("УПРАВЛЕНИЕ"));
        AddSettingsChoice(controls, "Панель строительства при смене выделения", "ProductionSelection",
            ["Сохранять выбор Quick Selector", "Открывать меню выделенного объекта"],
            _followProductionSelection ? 1 : 0, value => { _followProductionSelection = value == 1; SaveTerminalSettings(); });
        AddCheck("Прокрутка у края", _edgeScroll, enabled => { _edgeScroll = enabled; SaveTerminalSettings(); });
        controls.AddChild(new Label { Text = "Скорость прокрутки у края" });
        var speed = new HSlider { MinValue = 0.2, MaxValue = 1.4, Step = 0.1, Value = _edgeSpeed, FocusMode = Control.FocusModeEnum.None };
        speed.ValueChanged += value => { _edgeSpeed = (float)value; SaveTerminalSettings(); };
        controls.AddChild(speed);

        controls.AddChild(TerminalHeading("ОТОБРАЖЕНИЕ"));
        _fullscreenButton = AddCheck("Полноэкранный режим", _exclusiveFullscreen, enabled => SetTerminalFullscreen(enabled));
        _fullscreenButton.TooltipText = "F11";
        AddCheck("Тени юнитов", _showUnitShadows, enabled =>
        {
            _showUnitShadows = enabled;
            if (_sprites is not null) _sprites.ShadowsEnabled = enabled;
            if (_menuBattle is not null) _menuBattle.ShadowsEnabled = enabled;
            SaveTerminalSettings();
        }).Name = "UnitShadows";
        _layoutOption = AddSettingsChoice(controls, "Расположение панели строительства", "HudLayout",
            ["Справа", "Снизу"], _rightHud ? 0 : 1, value => SetTerminalLayout(value == 0));
        AddCheck("Показывать здоровье всех объектов", _allHealth, enabled => { _allHealth = enabled; SaveTerminalSettings(); });
        AddSettingsChoice(controls, "Линии приказов", "OrderLineStyle", OrderLines.Labels, Array.IndexOf(OrderLines.Styles, _orderLineStyle), value =>
        {
            _orderLineStyle = OrderLines.Styles[value];
            if (_rtsOverlay is not null)
            {
                _rtsOverlay.Orders.Style = _orderLineStyle;
                _rtsOverlay.Orders.Reveal();
            }
            SaveTerminalSettings();
        });
        var fog = AddSettingsChoice(controls, "Отображение тумана", "FogStyle",
            ["Точная сетка", "Круги обзора", "Круги и сетка"], (int)_fogStyle,
            value => { _fogStyle = (FogDisplayStyle)value; SaveTerminalSettings(); });
        fog.Disabled = _session is not null && _matchSetup is null && !PlayerFog;
        AddSettingsChoice(controls, "Отображение радарных контактов", "RadarStyle",
            ["Иконки", "Модели зданий", "Все модели"], (int)_radarStyle,
            value => { _radarStyle = (ContactDisplayStyle)value; SaveTerminalSettings(); });
        AddRangeSettings(controls);

        CheckButton AddCheck(string label, bool current, Action<bool> change)
        {
            var button = new CheckButton { Text = label, ButtonPressed = current, FocusMode = Control.FocusModeEnum.None };
            button.Toggled += value => change(value);
            controls.AddChild(button);
            return button;
        }
    }

    private static OptionButton AddSettingsChoice(VBoxContainer controls, string label, string name, string[] items,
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

    private bool MatchSettingsOpen => _matchMenu?.Visible == true && _matchSettingsPage?.Visible == true;

    private void ShowMatchSettings(bool open)
    {
        if (open)
        {
            ClearChildren(_matchSettingsControls!);
            AddSettingsControls(_matchSettingsControls!);
            _matchSettingsPage!.ScrollVertical = 0;
        }
        _matchMenuPage!.Visible = !open;
        _matchSettingsPage!.Visible = open;
    }
}
