using System;
using OpenWarfareRTS.Network;
using Godot;
using OpenWarfareRTS.Godot.Rendering;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private static string TerminalSettingsPath => ProjectSettings.GetSetting("openwarfare/settings_path", "user://terminal.cfg").AsString();
    private readonly CameraPreferences _cameraPreferences = new(.7f);
    private readonly AlertPreferences _alerts = new();
    private string _playerName = "";
    private bool _followProductionSelection = true;
    private OrderLineStyle _orderLineStyle = OrderLineStyle.Dashed;
    private bool _showUnitShadows = true;
    private ScrollContainer? _matchMenuPage => _menu?.MenuPage;
    private ScrollContainer? _matchSettingsPage => _menu?.SettingsPage;
    private OptionButton? _layoutOption;
    private OptionButton? _fogStyleOption;
    private CheckButton? _fullscreenButton;

    private bool IsSettingsCheck => _verifySkirmish || _verifyMatchSetup || _verifyMenu || _verifyCampaign || _jammingScenario && _verifySimulation;

    private void LoadTerminalSettings(bool loadView)
    {
        if (IsSettingsCheck) return;
        var settings = new ConfigFile();
        settings.Load(TerminalSettingsPath);
        _playerName = PlayerNames.Clean(settings.GetValue("network", "player_name", "").AsString());
        _rightHud = (bool)settings.GetValue("hud", "right", true);
        if (!_verifyControls && !_verifyRamps) _cameraPreferences.Load(settings);
        _allHealth = (bool)settings.GetValue("hud", "all_health", false);
        _followProductionSelection = ReadFollowProductionSelection(settings);
        _alerts.Load(settings);
        _ranges.Load(settings);
        _orderLineStyle = OrderLines.ReadStyle((int)settings.GetValue("view", "order_lines", (int)_orderLineStyle));
        if ((bool)settings.GetValue("display", "exclusive_fullscreen", false))
            SetTerminalFullscreen(true, save: false);
        if (!loadView) return;
        _showUnitShadows = ReadUnitShadows(settings);

        var legacy = new ConfigFile();
        legacy.Load("user://menu.cfg");
        _fogStyle = ReadFogStyle(settings, legacy);
    }

    private FogDisplayStyle ReadFogStyle(ConfigFile settings, ConfigFile legacy) =>
        (FogDisplayStyle)Math.Clamp((int)settings.GetValue("view", "fog", legacy.GetValue("view", "fog", (int)_fogStyle)),
            0, (int)FogDisplayStyle.Soft);

    private void CycleFogStyle()
    {
        _fogStyle = _fogStyle == FogDisplayStyle.Soft ? FogDisplayStyle.Exact : _fogStyle + 1;
        if (IsInstanceValid(_fogStyleOption)) _fogStyleOption!.Select((int)_fogStyle);
    }

    private static bool ReadFollowProductionSelection(ConfigFile settings) =>
        (bool)settings.GetValue("controls", "follow_production_selection", true);

    private static bool ReadUnitShadows(ConfigFile settings) => (bool)settings.GetValue("display", "unit_shadows", true);

    private void WriteTerminalSettings(ConfigFile settings)
    {
        settings.SetValue("network", "player_name", _playerName);
        settings.SetValue("hud", "right", _rightHud);
        settings.SetValue("hud", "all_health", _allHealth);
        _cameraPreferences.Save(settings);
        settings.SetValue("controls", "follow_production_selection", _followProductionSelection);
        settings.SetValue("display", "exclusive_fullscreen", _exclusiveFullscreen);
        settings.SetValue("display", "unit_shadows", _showUnitShadows);
        settings.SetValue("view", "fog", (int)_fogStyle);
        settings.SetValue("view", "order_lines", (int)_orderLineStyle);
        Loc.Save(settings);
        _alerts.Save(settings);
        _ranges.Save(settings);
    }

    private void SaveTerminalSettings()
    {
        if (IsSettingsCheck) return;
        var settings = new ConfigFile();
        WriteTerminalSettings(settings);
        if (settings.Save(TerminalSettingsPath) != Error.Ok) GD.PushWarning(Loc.Text("settings.could-not-save-game-settings"));
    }

    private void AddSettingsControls(VBoxContainer controls, Action refreshLanguage)
    {
        var pages = new PlayerSettings(controls, SaveTerminalSettings, refreshLanguage, () => { if (MatchSettingsOpen) RefreshMatchText(false); },
            page => MatchMenu.AddChoice(page, Loc.Text("settings.build-panel-on-selection-change"), "ProductionSelection",
                [Loc.Text("settings.keep-quick-selector-choice"), Loc.Text("settings.open-selected-object-s-menu")],
                _followProductionSelection ? 1 : 0, value => { _followProductionSelection = value == 1; SaveTerminalSettings(); }));
        MatchMenu.AddPlayerName(pages.General, _playerName, PlayerNames.Limit, value =>
        {
            _playerName = PlayerNames.Clean(value);
            if (!_verifyNetwork) SaveTerminalSettings();
            return _playerName;
        });
        _cameraPreferences.AddSettings(pages.Camera, SaveTerminalSettings);

        _fullscreenButton = MatchMenu.AddCheck(pages.Graphics, Loc.Text("settings.fullscreen"), _exclusiveFullscreen, enabled => SetTerminalFullscreen(enabled));
        var fullscreen = _fullscreenButton;
        fullscreen.VisibilityChanged += () => fullscreen.TooltipText = Hotkeys.Label("fullscreen");
        MatchMenu.AddCheck(pages.Graphics, Loc.Text("settings.unit-shadows"), _showUnitShadows, enabled =>
        {
            _showUnitShadows = enabled;
            if (_sprites is not null) _sprites.ShadowsEnabled = enabled;
            if (_menuBattle is not null) _menuBattle.ShadowsEnabled = enabled;
            SaveTerminalSettings();
        }).Name = "UnitShadows";
        _layoutOption = MatchMenu.AddChoice(pages.Interface, Loc.Text("settings.build-panel-position"), "HudLayout",
            [Loc.Text("settings.right"), Loc.Text("settings.bottom")], _rightHud ? 0 : 1, value => SetTerminalLayout(value == 0));
        MatchMenu.AddHealth(pages.Interface, _allHealth, enabled => { _allHealth = enabled; SaveTerminalSettings(); });
        MatchMenu.AddOrderLines(pages.Interface, _orderLineStyle, value =>
        {
            _orderLineStyle = value;
            if (_rtsOverlay is not null)
            {
                _rtsOverlay.Orders.Style = _orderLineStyle;
                _rtsOverlay.Orders.Reveal();
            }
            SaveTerminalSettings();
        });
        _fogStyleOption = MatchMenu.AddFogStyle(pages.Graphics, _fogStyle, style => { _fogStyle = style; SaveTerminalSettings(); });
        _fogStyleOption.Disabled = _session is not null && _matchSetup is null && !PlayerFog;
        _alerts.AddSettings(pages.Alerts, SaveTerminalSettings);
        pages.Ranges.AddChild(_ranges.BuildGrid(SaveTerminalSettings, _catalog));
    }

    private bool MatchSettingsOpen => _matchMenu?.Visible == true && _matchSettingsPage?.Visible == true;
    private void ShowMatchSettings(bool open) => _menu!.ShowSettings(open);
}
