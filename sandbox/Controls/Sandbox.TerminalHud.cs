using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private TerminalHud? _hud;
    private PanelContainer? _diagnostics;
    private Control? _terminal => _hud?.Root;
    private TerminalMinimap? _minimap => _hud?.Minimap;
    private GridContainer? _terminalActions => _hud?.Actions;
    private GridContainer? _terminalBuildCards => _hud?.BuildCards;
    private Label? _terminalBuildTitle => _hud?.BuildTitle;
    private Control? _matchMenu;
    private bool _exclusiveFullscreen, _windowedBorderless;
    private Window.ModeEnum _windowedMode = Window.ModeEnum.Windowed;
    private bool _rightHud = true, _edgeScroll = true, _allHealth, _pauseBeforeMenu, _focusStartingBase;
    private float _edgeSpeed = 0.7f;

    private Color ActiveButtonColor => TerminalHud.ActiveColor;
    private bool DiagnosticsVisible => _terminal is null || _diagnostics?.Visible == true;
    private bool OverRtsPanel(Vector2 pixel) => _rtsPanels.Exists(panel => panel.IsVisibleInTree() && panel.GetGlobalRect().HasPoint(pixel));

    internal static StyleBoxFlat TerminalBox(Color background, Color border, int padding = 6) => TerminalStyle.Box(background, border, padding);
    private static Theme TerminalTheme() => TerminalStyle.CreateTheme();
    internal static Label TerminalHeading(string text) => TerminalStyle.Heading(text);

    private static Texture2D TerminalIcon(Texture2D texture)
    {
        // Replace the sprite's team marker with the terminal's neutral palette once per unit type.
        using var image = texture.GetImage();
        if (image is null || image.IsEmpty()) return texture;
        if (image.IsCompressed() && image.Decompress() != Error.Ok) return texture;
        image.Convert(Image.Format.Rgba8);
        var paint = new Color("#788c56");
        for (int y = 0; y < image.GetHeight(); y++)
        for (int x = 0; x < image.GetWidth(); x++)
        {
            var pixel = image.GetPixel(x, y);
            float peak = Mathf.Max(pixel.R, pixel.B);
            float mask = Mathf.SmoothStep(0.12f, 0.35f, (Mathf.Min(pixel.R, pixel.B) - pixel.G) / Mathf.Max(peak, 0.001f));
            if (pixel.A <= 0 || mask <= 0) continue;
            var tint = paint * Mathf.Lerp(0.52f, 1.08f, peak);
            tint.A = pixel.A;
            image.SetPixel(x, y, pixel.Lerp(tint, mask));
        }
        return ImageTexture.CreateFromImage(image);
    }

    private void AddTerminalHud()
    {
        var layer = new CanvasLayer { Layer = 2 };
        AddChild(layer);
        _hud = new TerminalHud(layer, _rtsPanels, _tiles, TeamMarkerColor,
            TerminalButton("Меню", "Меню матча (Esc)", ToggleMatchMenu), ToggleTerminalLayout, _actionButtons,
            (kind, queued) => ActivateAction(kind, queued), Orders, fitCargo: FitCargoPanel);
        _hud.Minimap.Navigate += CenterCamera;
        _hud.Minimap.Order += HandleMinimapOrder;
        _typeScroll = _hud.Types;
        _typeRow = _hud.TypeRow;
        _queue = new TerminalQueue(_hud, type => _catalog!.Presentations[type].Name, UnitIcon,
            type => _catalog!.Units[type].Footprint is not null, id => _selectionPoses[id].Upgrade.Active, CancelStack);
        _tasksRow = _hud.QueueRow;
        _taskScroll = _hud.QueueScroll;
        _customRow = _hud.Actions;
        AddSelectionExtras(_hud.Unit);
        _rtsPanels.Add(_cancelProject!);
        AddStoredPanel(_hud.UnitDock);
        AddGlobalActionPanel(_hud.Root);
        AddQuickSelector(_hud.Shortcuts);
        ConfigureTerminalLayout();
        AddMatchMenu();
        if (_buildings) AddFootprintView();
    }

    private static VBoxContainer AddSection(Container parent, string heading)
    {
        var panel = new PanelContainer();
        parent.AddChild(panel);
        var column = new VBoxContainer();
        panel.AddChild(column);
        column.AddChild(TerminalHeading(heading));
        return column;
    }

    private void ConfigureTerminalLayout() => _hud!.Layout(_rightHud);
    private void FitTerminalProduction() => _hud!.FitProduction();

    private void ToggleTerminalLayout() => SetTerminalLayout(!_rightHud);

    private void SetTerminalLayout(bool right)
    {
        if (_rightHud == right) return;
        var center = _terminal is null ? null : GroundPoint(Playfield().GetCenter());
        _rightHud = right;
        if (_terminal is not null) ConfigureTerminalLayout();
        if (center is { } point) CenterCamera(new(point.X, point.Z));
        if (GodotObject.IsInstanceValid(_layoutOption)) _layoutOption!.Select(_rightHud ? 0 : 1);
        SaveTerminalSettings();
    }

    private void SetTerminalFullscreen(bool enabled, bool save = true)
    {
        if (_exclusiveFullscreen == enabled || DisplayServer.GetName() == "headless") return;
        var window = GetWindow();
        if (enabled)
        {
            _windowedMode = window.Mode == Window.ModeEnum.Maximized ? Window.ModeEnum.Maximized : Window.ModeEnum.Windowed;
            _windowedBorderless = window.Mode == Window.ModeEnum.Windowed && window.Borderless;
            window.Mode = Window.ModeEnum.ExclusiveFullscreen;
        }
        else
        {
            window.Mode = _windowedMode;
            window.Borderless = _windowedBorderless;
        }
        _exclusiveFullscreen = enabled;
        if (GodotObject.IsInstanceValid(_fullscreenButton)) _fullscreenButton!.SetPressedNoSignal(enabled);
        if (save) SaveTerminalSettings();
    }

    private void AddMatchMenu()
    {
        var layer = new CanvasLayer { Layer = 30 };
        AddChild(layer);
        var modal = new ColorRect { Color = new(0, 0, 0, 0.65f), Visible = false, Theme = _terminal!.Theme };
        layer.AddChild(modal);
        modal.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _matchMenu = modal;
        _rtsPanels.Add(modal);

        var menu = AddPage("MatchMenuPage", "МЕНЮ МАТЧА", 280, out _matchMenuPage);
        var settings = AddPage("MatchSettingsPage", "НАСТРОЙКИ", 460, out _matchSettingsPage);
        _matchSettingsPage.Hide();
        settings.AddChild(TerminalButton("‹ Назад", "Esc", () => ShowMatchSettings(false)));
        _matchSettingsControls = new VBoxContainer();
        settings.AddChild(_matchSettingsControls);
        menu.AddChild(TerminalButton("Продолжить", "Esc", ToggleMatchMenu));
        var settingsButton = TerminalButton("Настройки", "Управление и отображение", () => ShowMatchSettings(true));
        settingsButton.Name = "MatchSettings";
        menu.AddChild(settingsButton);
        menu.AddChild(TerminalButton("Консоль разработчика", "F12", () => { ToggleMatchMenu(); _diagnostics!.Visible = !_diagnostics.Visible; }));
        if (_networkMode == 0 && _session?.Replay is null) menu.AddChild(TerminalButton("Перезапустить матч", "Сбросить текущий матч", () => { ToggleMatchMenu(); StartSession(); }));
        if (_recordPlaytest) menu.AddChild(TerminalButton("Сохранить повтор и выйти", "Записать завершённые игровые тики", () =>
        {
            try { SaveLocalReplay(); GetTree().Quit(); }
            catch (Exception error) when (error is IOException or InvalidOperationException) { GD.PushError(error.Message); _notice = error.Message; ToggleMatchMenu(); }
        }));
        if (_startedFromSetup)
            menu.AddChild(TerminalButton("Новый матч", "Вернуться к выбору карты и игроков", () => GetTree().CallDeferred(SceneTree.MethodName.ReloadCurrentScene)));
        if (_session?.Network is { } network)
        {
            menu.AddChild(TerminalButton("Общая пауза / продолжить", "Согласовать паузу с участниками", () => {
                if (!network.Completion.IsCompleted) network.Pause(network.State.Phase != OpenWarfareRTS.Network.MatchPhase.Paused);
            }));
            if (network.IsHost)
            {
                foreach (var slot in network.State.Slots.Where(s => s.Player != 1 && _configuredOptions?.Seats[s.Player - 1].Controller != OpenWarfareRTS.Network.SlotController.None))
                    menu.AddChild(TerminalButton($"ИИ стороны {slot.Player}: включить / выключить", "На паузе можно передать отключённую сторону ИИ (режим Снабжение)", () => {
                        if (!network.Completion.IsCompleted && network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Paused &&
                            !network.State.Slots[(int)slot.Player - 1].Connected && _opponentProfile is not null)
                            network.SetAi(slot.Player, network.State.Slots[(int)slot.Player - 1].Controller != OpenWarfareRTS.Network.SlotController.Ai);
                    }));
                menu.AddChild(TerminalButton("Завершить матч", "Согласованно завершить матч для всех", () => { if (!network.Completion.IsCompleted) network.Stop(); }));
            }
            var message = new LineEdit { PlaceholderText = "Чат · Enter", MaxLength = 64 };
            message.TextSubmitted += text => {
                if (!network.Completion.IsCompleted && !string.IsNullOrWhiteSpace(text))
                {
                    try { network.SendChat(text); message.Clear(); }
                    catch (InvalidOperationException error) { _notice = error.Message; }
                }
            };
            menu.AddChild(message);
            _networkChatLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart }; menu.AddChild(_networkChatLabel);
            menu.AddChild(TerminalButton("Покинуть матч", "Хост завершает матч; выход гостя ставит оставшихся на общую паузу", () => { if (!network.Completion.IsCompleted) network.Leave(); }));
        }
        menu.AddChild(TerminalButton("Выйти", "Закрыть OpenWarfare RTS", () => GetTree().Quit()));

        VBoxContainer AddPage(string name, string title, int width, out ScrollContainer page)
        {
            page = new ScrollContainer { Name = name, FollowFocus = true };
            modal.AddChild(page);
            page.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect, margin: 16);
            var center = new CenterContainer
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill
            };
            page.AddChild(center);
            var column = AddSection(center, title);
            column.CustomMinimumSize = new(width, 0);
            return column;
        }
    }

    private void ToggleMatchMenu()
    {
        if (_session is null) return;
        if (!_matchMenu!.Visible)
        {
            ShowMatchSettings(false);
            _pauseBeforeMenu = _paused;
            if (_networkMode == 0) _paused = true;
            _pointerDown = false;
            _rtsOverlay!.Marquee = null;
        }
        else _paused = _pauseBeforeMenu;
        _matchMenu.Visible = !_matchMenu.Visible;
        if (DisplayServer.GetName() == "headless") _rtsOverlay!.ShowCursor = !_matchMenu.Visible;
        else UpdateRtsCursorVisibility();
        if (_networkMode == 0) _session.SetPlayback(_playbackSpeed, _paused);
    }

    private Rect2 Playfield() => GetViewport().GetVisibleRect();

    private void CenterCamera(Vector2 world)
    {
        if (GroundPoint(Playfield().GetCenter()) is { } center)
            MoveCamera(new(world.X - center.X, 0, world.Y - center.Z));
    }

    private void UpdateTerminal(FrameExchange.FrameLease frame, float alpha)
    {
        if (_hud is null) return;
        if (PlayerFog) _minimap!.UpdateFog(frame, _fogView?.Texture);
        if (_focusStartingBase && Selected() is { } startBase)
        {
            _focusStartingBase = false;
            _camera!.Size = _baseCameraSize;
            CenterCamera(new Vector2(startBase.Current.X, startBase.Current.Y) / WorldPosition.UnitsPerCell);
        }
        if (_displayBaseGrid is { } grid && _camera is not null)
            _minimap!.UpdateMap(grid, _catalog!.Locomotion!, _displayPoses.AsSpan(0, _displayCount), frame.Tick, _camera, frame.Contacts);

        foreach (var player in frame.Players)
            if (player.Id == _constructionViewer)
            {
                _hud.ShowResources(player, DisplayPlayerName(player.Id, player.Name));
                break;
            }
        _hud.Notice.Text = _paused ? "Пауза" : _notice.Length > 0 ? _notice
            : _sitePlacement is not null || _placing ? "Выберите площадку · [ / ] повернуть · Esc отмена"
            : HasTargetingMode() && !_pointerDown ? "Укажите цель · Esc отмена" : _opponent is not null ? "Соперник: ИИ" : "";
        _hud.Notice.TooltipText = _hud.Notice.Text;

        var pose = Selected();
        _hud.Portrait.Texture = pose is { } unit ? UnitIcon(unit.UnitType) : null;
        string text = "";
        int max = 0;
        if (pose is { } selected)
        {
            string name = _catalog!.Presentations[selected.UnitType].Name;
            max = _catalog.Units[selected.UnitType].MaxHealth;
            text = $"{name}  ×{_selection.Count}\n{selected.Health}/{max} HP" + ConstructionStatus();
            if (_catalog.Units[selected.UnitType].Flight is not null)
                text += $"\n{selected.Flight.Phase}" + (selected.Flight.Capacity > 0
                    ? $" · боезапас {selected.Flight.Ammo}/{selected.Flight.Capacity}" : "");
        }
        _hud.ShowSelection(pose.HasValue, _selectedProject != default, text, pose?.Health ?? 0, max);
        UpdateHealthBars(alpha, Playfield());
    }

    private void UpdateHealthBars(float alpha, Rect2 field)
    {
        var bars = _rtsOverlay!.HealthBars;
        bars.Clear();
        var upgrades = _rtsOverlay.UpgradeBars;
        upgrades.Clear();
        var captures = _rtsOverlay.CaptureBars;
        captures.Clear();
        for (int i = 0; i < _displayCount; i++)
        {
            var pose = _displayPoses[i];
            var type = _catalog!.Units[pose.UnitType].WithRotation(pose.QuarterTurns);
            bool selected = _selection.Contains(pose.Id);
            bool showHealth = pose.Health > 0 && (selected || _allHealth || pose.Health < type.MaxHealth);
            bool showCapture = pose.Capture is { Progress: > 0, Duration: > 0 };
            if (!showHealth && !pose.Upgrade.Active && !showCapture) continue;
            var position = _sprites!.DisplayPosition(pose, alpha);
            float depth = (type.Footprint?.HalfHeight ?? type.Body.HalfHeight) / 1024f;
            position.Z -= depth;
            var point = _camera!.UnprojectPosition(position);
            float width = type.Footprint is null ? 26 : 44;
            var rect = new Rect2(point.X - width / 2, point.Y - 10, width, 5);
            if (showHealth && field.Encloses(rect)) bars.Add((rect, Mathf.Clamp(pose.Health / (float)type.MaxHealth, 0, 1)));
            if (showHealth) rect.Position += new Vector2(0, -6);
            if (pose.Upgrade.Active)
            {
                if (field.Encloses(rect)) upgrades.Add((rect, pose.Upgrade.Work / (float)pose.Upgrade.Required));
                rect.Position += new Vector2(0, -6);
            }
            if (showCapture && field.Encloses(rect))
                captures.Add((rect, Mathf.Clamp(pose.Capture.Progress / (float)pose.Capture.Duration, 0, 1), TeamMarkerColor(pose.Capture.Owner)));
        }
    }
}
