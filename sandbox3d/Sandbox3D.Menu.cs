using Godot;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Godot.Rendering;
using static OpenWarfareRTS.Godot.Controls.HudTiles;

public partial class Sandbox3D
{
    private MatchMenu _menu = null!;
    private Button _menuButton = null!;
    private bool MenuOpen => _menu?.Root.Visible == true;
    private bool _pauseBeforeMenu;
    private readonly FullscreenMode _fullscreen = new();
    private bool _edgeScroll = true;
    private bool _allHealth;
    private float _edgeSpeed = 0.5f;
    private FogDisplayStyle _fogStyle = FogDisplayStyle.Soft;
    private const string SettingsPath = "user://terminal.cfg";
    private bool UseSettingsFile => !_verify && !_verifyBase && !_verifyAi && !_warfareEmbedded && DisplayServer.GetName() != "headless";

    private CanvasLayer ShowMatchSetup(BaseMatchScenario match, Action start)
    {
        var layer = new CanvasLayer { Layer = 31 };
        AddChild(layer);
        var shade = new ColorRect { Color = new("#0a100dd9"), Theme = TerminalStyle.CreateTheme() };
        layer.AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer();
        shade.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", TerminalStyle.Box(new("#101712ee"), new("#697657"), 20));
        center.AddChild(panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        panel.AddChild(box);
        box.AddChild(new Label { Text = match.MapName.ToUpperInvariant() });
        var hint = new Label { Modulate = new("#b4c3a9") };
        void DescribeVisibility(int index) => hint.Text = (FogMode)index switch
        {
            FogMode.Hidden => "Открывайте местность разведкой.",
            FogMode.Explored => "Рельеф известен. Противника нужно обнаружить.",
            _ => "Видны вся карта и все объекты. Туман отключён."
        };
        var visibility = MatchMenu.AddChoice(box, "Видимость карты", "Fog",
            ["Не разведана", "Разведана", "Видима"], (int)match.Visibility, DescribeVisibility);
        visibility.FocusMode = Control.FocusModeEnum.All;
        box.AddChild(hint);
        DescribeVisibility(visibility.Selected);
        var ruleHint = new Label { Modulate = new("#b4c3a9") };
        void DescribeRules(int index) => ruleHint.Text = index == 0
            ? "С высоты видно всё ниже в радиусе обзора."
            : "Гребни перекрывают обзор даже при взгляде вниз.";
        var rules = MatchMenu.AddChoice(box, "Туман войны", "FogRules",
            ["Обычный", "Реалистичный"], match.DownhillVision ? 0 : 1, DescribeRules);
        rules.FocusMode = Control.FocusModeEnum.All;
        box.AddChild(ruleHint);
        DescribeRules(rules.Selected);
        void UpdateRules(long index)
        {
            rules.Disabled = (FogMode)index == FogMode.Visible;
            ruleHint.Visible = !rules.Disabled;
        }
        visibility.ItemSelected += UpdateRules;
        UpdateRules(visibility.Selected);
        var radar = MatchMenu.RadarOption();
        box.AddChild(radar);
        box.AddChild(new Label { Text = "Радар сразу показывает владельца.\nДля автоатаки нужно распознать тип цели.",
            Modulate = new("#b4c3a9") });
        var style = ContactDisplayStyle.BuildingModels;
        MatchMenu.AddRadarStyle(box, style, value => style = value);
        var launch = TerminalButton("Начать матч", "Правила фиксируются при старте", () =>
        {
            match.ColoredRadar = radar.ButtonPressed;
            match.RadarStyle = style;
            match.Visibility = (FogMode)visibility.Selected;
            match.DownhillVision = rules.Selected == 0;
            try { start(); }
            catch (InvalidDataException error)
            {
                hint.Text = error.Message;
                return;
            }
            shade.Hide();
            layer.QueueFree();
        });
        launch.Name = "StartLocalMatch";
        box.AddChild(launch);
        box.AddChild(TerminalButton("Выйти", "Закрыть Sandbox3D", () => GetTree().Quit()));
        launch.FocusMode = Control.FocusModeEnum.All;
        launch.GrabFocus();
        return layer;
    }

    private void CreateMatchMenu(CanvasLayer layer)
    {
        var theme = TerminalStyle.CreateTheme();
        _menu = new MatchMenu(_matchText, this, theme, ToggleMatchMenu, AddSettings, () => _saves);
        _menu.Menu.AddChild(TerminalButton("Перезапустить матч", "Сбросить текущий матч",
            () => GetTree().CallDeferred(SceneTree.MethodName.ReloadCurrentScene)));
        _menu.Menu.AddChild(TerminalButton("Выйти", "Закрыть Sandbox3D", () => GetTree().Quit()));
        _menuButton = TerminalButton("Меню", "Меню матча (Esc)", ToggleMatchMenu);
        if (_baseMatch is not null) return;
        _menuButton.Theme = theme;
        layer.AddChild(_menuButton);
        _menuButton.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight, Control.LayoutPresetMode.Minsize, 16);
        _hudPanels.Add(_menuButton);
    }

    private void ToggleMatchMenu()
    {
        if (_session is null) return;
        if (!MenuOpen)
        {
            _pauseBeforeMenu = _session.IsPaused;
            _session.SetPlayback(_session.PlaybackSpeed, true);
            _animatedScene.ProcessMode = ProcessModeEnum.Disabled;
            CancelCameraInput();
            if (IsPlacing) _sitePreview.Visible = false;
            _overlay.ShowCursor = false;
            Input.MouseMode = Input.MouseModeEnum.Visible;
            _menu.ShowSettings(false);
            _menu.Root.Show();
        }
        else
        {
            _menu.Root.Hide();
            _animatedScene.ProcessMode = ProcessModeEnum.Inherit;
            _session.SetPlayback(_session.PlaybackSpeed, _pauseBeforeMenu);
            _cursorRefresh = 0;
        }
    }

    private void AddSettings(VBoxContainer controls)
    {
        controls.AddChild(TerminalStyle.Heading("УПРАВЛЕНИЕ"));
        MatchMenu.AddScrolling(controls, _edgeScroll, _edgeSpeed,
            enabled => { _edgeScroll = enabled; SaveSettings(); },
            value => { _edgeSpeed = value; SaveSettings(); });

        controls.AddChild(TerminalStyle.Heading("ОТОБРАЖЕНИЕ"));
        MatchMenu.AddCheck(controls, "Полноэкранный режим", _fullscreen.Enabled, SetFullscreen).TooltipText = "F11";
        if (_baseMatch is not null)
            MatchMenu.AddChoice(controls, "Расположение панели строительства", "HudLayout",
                ["Справа", "Снизу"], _rightHud ? 0 : 1, value => { if (_rightHud != (value == 0)) ToggleLayout(); });
        MatchMenu.AddHealth(controls, _allHealth, enabled => { _allHealth = enabled; SaveSettings(); });
        MatchMenu.AddOrderLines(controls, _overlay.Orders.Style, style =>
        {
            _overlay.Orders.Style = style;
            _overlay.Orders.Reveal();
            SaveSettings();
        });
        if (_baseMatch?.HasLocalFog == true)
            MatchMenu.AddFogStyle(controls, _fogStyle, style => { _fogStyle = style; SaveSettings(); });
        _ranges.AddSettings(controls, SaveSettings, _orderCatalog);
    }

    private void SetFullscreen(bool enabled)
    {
        if (_fullscreen.Set(GetWindow(), enabled)) SaveSettings();
    }

    private void LoadSettings()
    {
        if (!UseSettingsFile) return;
        using var settings = new ConfigFile();
        if (settings.Load(SettingsPath) != Error.Ok)
        {
            settings.Load("user://order-lines.cfg");
            _overlay.Orders.Style = OrderLines.ReadStyle((int)settings.GetValue("view", "style", (int)_overlay.Orders.Style));
            return;
        }
        _ranges.Load(settings);
        _allHealth = (bool)settings.GetValue("hud", "all_health", false);
        _rightHud = (bool)settings.GetValue("hud", "right", true);
        _edgeScroll = (bool)settings.GetValue("camera", "edge_scroll", true);
        _edgeSpeed = Mathf.Clamp((float)settings.GetValue("camera", "edge_speed", _edgeSpeed), 0.2f, 1.4f);
        _overlay.Orders.Style = OrderLines.ReadStyle((int)settings.GetValue("view", "order_lines", (int)_overlay.Orders.Style));
        _fogStyle = (FogDisplayStyle)Math.Clamp((int)settings.GetValue("view", "terrain_fog", (int)FogDisplayStyle.Soft),
            0, (int)FogDisplayStyle.Soft);
        _fullscreen.Set(GetWindow(), (bool)settings.GetValue("display", "exclusive_fullscreen", false));
    }

    private void SaveSettings()
    {
        if (!UseSettingsFile) return;
        using var settings = new ConfigFile();
        _ranges.Save(settings);
        settings.SetValue("hud", "all_health", _allHealth);
        settings.SetValue("hud", "right", _rightHud);
        settings.SetValue("camera", "edge_scroll", _edgeScroll);
        settings.SetValue("camera", "edge_speed", _edgeSpeed);
        settings.SetValue("view", "order_lines", (int)_overlay.Orders.Style);
        settings.SetValue("view", "terrain_fog", (int)_fogStyle);
        settings.SetValue("display", "exclusive_fullscreen", _fullscreen.Enabled);
        if (settings.Save(SettingsPath) != Error.Ok) GD.PushWarning("Не удалось сохранить настройки игры.");
    }
}
