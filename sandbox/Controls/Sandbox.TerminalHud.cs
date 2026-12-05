using System;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private static readonly Color TerminalAmber = new("#efbb60");
    private static readonly Color HudCyan = new("#72e5f4");
    private const int FooterHeight = 278, BuildWidth = 272, QueueTileSize = 48, UnitWidth = 374, HudMargin = 12;
    private const string TerminalSettingsPath = "user://terminal.cfg";
    private Control? _terminal;
    private PanelContainer? _diagnostics, _terminalRadar, _terminalUnitCard, _terminalBuildPanel, _bottomResources;
    private VBoxContainer? _terminalUnit, _radarContent;
    private HBoxContainer? _terminalUnitDock;
    private HBoxContainer? _terminalNav;
    private BoxContainer? _terminalProduction;
    private ScrollContainer? _terminalBuildScroll;
    private GridContainer? _terminalOrders, _terminalActions, _terminalBuildCards;
    private TerminalMinimap? _minimap;
    private Label? _terminalBuildTitle;
    private Label? _terminalResources, _terminalSelection, _terminalNotice;
    private TextureRect? _terminalPortrait;
    private ProgressBar? _terminalHealth;
    private Control? _matchMenu;
    private Button? _layoutButton;
    private CheckButton? _fullscreenButton;
    private bool _exclusiveFullscreen, _windowedBorderless;
    private Window.ModeEnum _windowedMode = Window.ModeEnum.Windowed;
    private bool _rightHud = true, _edgeScroll = true, _allHealth, _pauseBeforeMenu, _focusStartingBase;
    private float _edgeSpeed = 0.7f;

    private Color ActiveButtonColor => HudCyan;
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

    private static Button TerminalButton(string text, string tooltip, Action action)
    {
        var button = new Button { Text = text, TooltipText = tooltip, FocusMode = Control.FocusModeEnum.None };
        button.Pressed += action;
        return button;
    }

    private void AddTerminalHud()
    {
        var settings = new ConfigFile();
        if (!_verifySkirmish && !_verifyMatchSetup && !(_jammingScenario && _verifySimulation) && settings.Load(TerminalSettingsPath) == Error.Ok)
        {
            _rightHud = (bool)settings.GetValue("hud", "right", true);
            _edgeScroll = (bool)settings.GetValue("camera", "edge_scroll", true);
            _edgeSpeed = Mathf.Clamp((float)settings.GetValue("camera", "edge_speed", 0.7f), 0.2f, 1.4f);
            _allHealth = (bool)settings.GetValue("hud", "all_health", false);
            LoadRangeSettings(settings);
            if ((bool)settings.GetValue("display", "exclusive_fullscreen", false))
                SetTerminalFullscreen(true, save: false);
        }

        var layer = new CanvasLayer { Layer = 2 };
        AddChild(layer);
        _terminal = new Control { Name = "MatchHud", Theme = TerminalTheme(), MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(_terminal);
        _terminal.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        _terminalRadar = new PanelContainer { Name = "Radar" };
        _terminal.AddChild(_terminalRadar);
        _rtsPanels.Add(_terminalRadar);
        var radar = _radarContent = new VBoxContainer();
        _terminalRadar.AddChild(radar);
        _terminalResources = new Label { Text = "Кредиты · Энергия", TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        radar.AddChild(_terminalResources);
        _minimap = new TerminalMinimap { TeamColor = TeamMarkerColor, CustomMinimumSize = new(0, 144), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _minimap.TooltipText = "ЛКМ без модификаторов или перетаскивание · переместить камеру\nПКМ или ЛКМ с модификатором · приказ\nShift + клик · добавить в очередь";
        _minimap.Navigate += CenterCamera;
        _minimap.Order += HandleMinimapOrder;
        radar.AddChild(_minimap);
        var nav = _terminalNav = new HBoxContainer();
        radar.AddChild(nav);
        _rtsPanels.Add(nav);
        nav.AddChild(TerminalButton("Меню", "Меню матча (Esc)", ToggleMatchMenu));
        _layoutButton = TerminalButton("", "Переключить расположение панели (F10)", ToggleTerminalLayout);
        nav.AddChild(_layoutButton);

        _bottomResources = new PanelContainer { Name = "Resources", Visible = false };
        _terminal.AddChild(_bottomResources);
        _bottomResources.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        _bottomResources.OffsetLeft = -272;
        _bottomResources.OffsetTop = HudMargin;
        _bottomResources.OffsetRight = -HudMargin;
        _bottomResources.OffsetBottom = 44;
        _rtsPanels.Add(_bottomResources);

        AddTerminalUnitPanel();
        AddGlobalActionPanel(_terminal);
        AddTerminalProduction();
        _terminalNotice = new Label { Position = new(12, 12), Size = new(360, 0), MouseFilter = Control.MouseFilterEnum.Ignore,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _terminal.AddChild(_terminalNotice);
        ConfigureTerminalLayout();
        _terminal.Resized += ConfigureTerminalLayout;
        AddMatchMenu();
        if (_buildings) AddFootprintView();
    }

    private void AddTerminalUnitPanel()
    {
        _terminalUnitDock = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _terminalUnitDock.AddThemeConstantOverride("separation", HudMargin / 2);
        _terminal!.AddChild(_terminalUnitDock);
        _terminalUnit = new VBoxContainer { Name = "UnitHud", Visible = false, CustomMinimumSize = new(UnitWidth, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkEnd, MouseFilter = Control.MouseFilterEnum.Ignore };
        _terminalUnitDock.AddChild(_terminalUnit);
        AddTypeStrip(_terminalUnit);
        _rtsPanels.Add(_typeScroll!);

        _terminalUnitCard = new PanelContainer();
        _terminalUnit.AddChild(_terminalUnitCard);
        _rtsPanels.Add(_terminalUnitCard);
        var card = new HBoxContainer();
        _terminalUnitCard.AddChild(card);
        var details = new VBoxContainer { CustomMinimumSize = new(114, 0) };
        card.AddChild(details);
        _terminalPortrait = new TextureRect { CustomMinimumSize = new(0, 55), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
        details.AddChild(_terminalPortrait);
        _terminalSelection = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 4,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        details.AddChild(_terminalSelection);
        _terminalHealth = new ProgressBar { CustomMinimumSize = new(0, 5), ShowPercentage = false };
        details.AddChild(_terminalHealth);

        var controls = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        card.AddChild(controls);
        _terminalActions = new GridContainer { Columns = 5, Visible = false };
        _customRow = _terminalActions;
        controls.AddChild(_terminalActions);
        _terminalOrders = new GridContainer { Columns = 5 };
        controls.AddChild(_terminalOrders);
        AddOrderButtons(_terminalOrders);
        var stances = new HBoxContainer { Name = "Stances" };
        controls.AddChild(stances);
        AddStance(UnitStance.Aggressive, "A", "Преследовать", "stance-aggressive");
        AddStance(UnitStance.Defensive, "S", "Охранять зону", "stance-defensive");
        AddStance(UnitStance.MaintainFormation, "D", "Держать строй", "stance-maintain-formation");
        AddStance(UnitStance.ReturnFire, "F", "Ответный огонь", "stance-return-fire");
        AddStance(UnitStance.HoldFire, "G", "Не атаковать", "stance-hold-fire");
        AddSelectionExtras(_terminalUnit);
        AddStoredPanel(_terminalUnitDock);
        _rtsPanels.Add(_cancelProject!);

        void AddStance(UnitStance stance, string key, string label, string icon)
        {
            var button = HudTile(HudGlyph(icon), label, $"Alt+{key}", 44, 18);
            button.TooltipText = $"{label} · Alt/Cmd+{key}";
            button.Pressed += () => SetSelectedStance(stance);
            _stanceButtons.Add(stance, button);
            stances.AddChild(button);
        }
    }

    private void AddTerminalProduction()
    {
        _terminalProduction = new BoxContainer { Name = "ProductionHud",
            MouseFilter = Control.MouseFilterEnum.Ignore };
        _terminal!.AddChild(_terminalProduction);
        _taskScroll = new ScrollContainer { Visible = false, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin, FollowFocus = false };
        _terminalProduction.AddChild(_taskScroll);
        _rtsPanels.Add(_taskScroll);
        _tasksRow = new BoxContainer { Name = "ProductionQueue" };
        _taskScroll.AddChild(_tasksRow);

        var buildColumn = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkBegin, MouseFilter = Control.MouseFilterEnum.Ignore };
        _terminalProduction.AddChild(buildColumn);
        AddQuickSelector(buildColumn);
        _terminalBuildPanel = new PanelContainer { CustomMinimumSize = new(BuildWidth, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin, Visible = false };
        buildColumn.AddChild(_terminalBuildPanel);
        _rtsPanels.Add(_terminalBuildPanel);
        var catalogue = new VBoxContainer();
        _terminalBuildPanel.AddChild(catalogue);
        _terminalBuildTitle = TerminalHeading("СТРОИТЕЛЬСТВО И УЛУЧШЕНИЯ");
        catalogue.AddChild(_terminalBuildTitle);
        _terminalBuildScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        catalogue.AddChild(_terminalBuildScroll);
        _terminalBuildCards = new GridContainer { Columns = 3 };
        _terminalBuildScroll.AddChild(_terminalBuildCards);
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

    private void ConfigureTerminalLayout()
    {
        const int radarWidth = 224;
        const int productionLeft = HudMargin * 2 + radarWidth;
        int cargoSpace = (int)_terminal!.Size.X - UnitWidth - 3 * 80 - HudMargin * 2 - (_rightHud ? 0 : productionLeft);
        int cargoWidth = FitCargoPanel(cargoSpace);
        int unitWidth = UnitWidth + (cargoWidth > 0 ? cargoWidth + HudMargin / 2 : 0);
        int productionRight = unitWidth + HudMargin * 2;
        var radar = _terminalRadar!;
        radar.SetAnchorsAndOffsetsPreset(_rightHud ? Control.LayoutPreset.TopRight : Control.LayoutPreset.BottomLeft);
        radar.OffsetLeft = _rightHud ? -358 : HudMargin;
        radar.OffsetRight = _rightHud ? -HudMargin : HudMargin + radarWidth;
        radar.OffsetTop = _rightHud ? HudMargin : -204;
        radar.OffsetBottom = _rightHud ? 240 : -HudMargin;

        var resourceParent = _rightHud ? (Control)_radarContent! : _bottomResources!;
        var navParent = _rightHud ? (Control)_radarContent! : _terminal!;
        if (_terminalResources!.GetParent() != resourceParent)
        {
            _terminalResources.Reparent(resourceParent, false);
            resourceParent.MoveChild(_terminalResources, 0);
            _terminalNav!.Reparent(navParent, false);
            if (!_rightHud)
            {
                _terminalNav.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
                _terminalNav.Position = new(HudMargin, HudMargin);
            }
        }
        _bottomResources!.Visible = !_rightHud;
        _terminalNotice!.Position = new(HudMargin, _rightHud ? HudMargin : 46);

        var unit = _terminalUnitDock!;
        unit.SetAnchorsAndOffsetsPreset(_rightHud ? Control.LayoutPreset.BottomLeft : Control.LayoutPreset.BottomRight);
        unit.GrowVertical = Control.GrowDirection.Begin;
        unit.OffsetLeft = _rightHud ? HudMargin : -(unitWidth + HudMargin);
        unit.OffsetRight = unit.OffsetLeft + unitWidth;
        unit.OffsetTop = unit.OffsetBottom = -HudMargin;
        _typeScroll!.SizeFlagsHorizontal = _rightHud ? Control.SizeFlags.ShrinkBegin : Control.SizeFlags.ShrinkEnd;

        var production = _terminalProduction!;
        production.Vertical = !_rightHud;
        production.Alignment = _rightHud ? BoxContainer.AlignmentMode.End : BoxContainer.AlignmentMode.Begin;
        production.SetAnchorsAndOffsetsPreset(_rightHud ? Control.LayoutPreset.TopRight : Control.LayoutPreset.BottomWide);
        production.GrowVertical = _rightHud ? Control.GrowDirection.End : Control.GrowDirection.Begin;
        production.OffsetLeft = _rightHud ? -(BuildWidth + QueueTileSize + 36) : productionLeft;
        production.OffsetRight = _rightHud ? -HudMargin : -productionRight;
        production.OffsetTop = production.OffsetBottom = _rightHud ? 252 : -HudMargin;

        _tasksRow!.Vertical = _rightHud;
        _taskScroll!.HorizontalScrollMode = _rightHud ? ScrollContainer.ScrollMode.Disabled : ScrollContainer.ScrollMode.Auto;
        _taskScroll.VerticalScrollMode = _rightHud ? ScrollContainer.ScrollMode.Auto : ScrollContainer.ScrollMode.Disabled;
        _taskScroll.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        _terminalBuildCards!.Columns = _rightHud ? 3 : Math.Clamp(((int)_terminal!.Size.X - productionLeft - productionRight - 28) / 80, 3, 6);
        _terminalBuildPanel!.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        _terminalBuildPanel.CustomMinimumSize = new(_rightHud ? BuildWidth : 0, 0);
        _layoutButton!.Text = _rightHud ? "Панель вниз" : "Панель вправо";
        FitTerminalProduction();
    }

    private void FitTerminalProduction()
    {
        int cards = _terminalBuildCards!.GetChildren().Count(node => ((Control)node).Visible);
        int columns = _terminalBuildCards.Columns;
        int queueCount = _tasksRow!.GetChildCount();
        int tileSpan = queueCount * (QueueTileSize + 4);
        int bottomQueueWidth = Math.Max(BuildWidth, (int)_terminalProduction!.Size.X);
        int height = _rightHud ? Math.Max(68, (int)_terminal!.Size.Y - 264) : FooterHeight - (queueCount == 0 ? 12 : 72);
        _terminalBuildPanel!.Visible = cards > 0;
        int selectorHeight = (int)(_quickSelector?.GetCombinedMinimumSize().Y ?? 0);
        _terminalBuildScroll!.CustomMinimumSize = new(0, Math.Min(Math.Max(68, height - 42 - selectorHeight), (cards + columns - 1) / columns * 68));
        _taskScroll!.CustomMinimumSize = _rightHud
            ? new(QueueTileSize + 12, Math.Min(height, tileSpan))
            : new(Math.Min(bottomQueueWidth, tileSpan), QueueTileSize + (tileSpan > bottomQueueWidth ? 10 : 0));
    }

    private void ToggleTerminalLayout()
    {
        var center = GroundPoint(Playfield().GetCenter());
        _rightHud = !_rightHud;
        ConfigureTerminalLayout();
        if (center is { } point) CenterCamera(new(point.X, point.Z));
        SaveTerminalSettings();
    }

    private void SaveTerminalSettings()
    {
        if (_verifySkirmish) return;
        var settings = new ConfigFile();
        settings.SetValue("hud", "right", _rightHud);
        settings.SetValue("hud", "all_health", _allHealth);
        settings.SetValue("camera", "edge_scroll", _edgeScroll);
        settings.SetValue("camera", "edge_speed", _edgeSpeed);
        settings.SetValue("display", "exclusive_fullscreen", _exclusiveFullscreen);
        SaveRangeSettings(settings);
        if (settings.Save(TerminalSettingsPath) != Error.Ok) GD.PushWarning("Не удалось сохранить настройки HUD.");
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
        _fullscreenButton?.SetPressedNoSignal(enabled);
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

        var scroll = new ScrollContainer();
        modal.AddChild(scroll);
        scroll.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect, margin: 16);
        var center = new CenterContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        scroll.AddChild(center);
        var menu = AddSection(center, "OPENWARFARE RTS   /   МЕНЮ МАТЧА");
        menu.CustomMinimumSize = new(280, 0);
        menu.AddChild(TerminalButton("Продолжить", "Esc", ToggleMatchMenu));
        menu.AddChild(TerminalButton("Сменить расположение панели", "F10", ToggleTerminalLayout));
        _fullscreenButton = new CheckButton
        {
            Text = "Полноэкранный режим", TooltipText = "F11", ButtonPressed = _exclusiveFullscreen,
            FocusMode = Control.FocusModeEnum.None
        };
        _fullscreenButton.Toggled += enabled => SetTerminalFullscreen(enabled);
        menu.AddChild(_fullscreenButton);
        var edge = new CheckButton { Text = "Прокрутка у края", ButtonPressed = _edgeScroll, FocusMode = Control.FocusModeEnum.None };
        edge.Toggled += enabled => { _edgeScroll = enabled; SaveTerminalSettings(); };
        menu.AddChild(edge);
        menu.AddChild(new Label { Text = "Скорость прокрутки у края" });
        var speed = new HSlider { MinValue = 0.2, MaxValue = 1.4, Step = 0.1, Value = _edgeSpeed, FocusMode = Control.FocusModeEnum.None };
        speed.ValueChanged += value => { _edgeSpeed = (float)value; SaveTerminalSettings(); };
        menu.AddChild(speed);
        var health = new CheckButton { Text = "Показывать здоровье всех объектов", ButtonPressed = _allHealth, FocusMode = Control.FocusModeEnum.None };
        health.Toggled += enabled => { _allHealth = enabled; SaveTerminalSettings(); };
        menu.AddChild(health);
        AddRangeSettings(menu);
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
    }

    private void ToggleMatchMenu()
    {
        if (_session is null) return;
        if (!_matchMenu!.Visible)
        {
            _pauseBeforeMenu = _paused;
            if (_networkMode == 0) _paused = true;
            _pointerDown = false;
            _rtsOverlay!.Marquee = null;
        }
        else _paused = _pauseBeforeMenu;
        _matchMenu.Visible = !_matchMenu.Visible;
        _rtsOverlay!.ShowCursor = !_matchMenu.Visible;
        if (DisplayServer.GetName() != "headless")
            Input.MouseMode = _matchMenu.Visible ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Hidden;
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
        if (_terminal is null) return;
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
                string playerName = DisplayPlayerName(player.Id, player.Name);
                _terminalResources!.Text = $"{playerName}  ·  {player.Credits:N0} кр.  ·  ⚡ {player.EnergyProduced}/{player.EnergyConsumed}";
                _terminalResources.TooltipText = $"{playerName}\nКредиты: {player.Credits:N0}\nЭнергия: {player.EnergyProduced} / {player.EnergyConsumed}";
                _terminalResources.Modulate = player.LowPower ? TerminalAmber : Colors.White;
                break;
            }
        _terminalNotice!.Text = _paused ? "Пауза" : _notice.Length > 0 ? _notice
            : _sitePlacement is not null || _placing ? "Выберите площадку · [ / ] повернуть · Esc отмена"
            : HasTargetingMode() && !_pointerDown ? "Укажите цель · Esc отмена" : _opponent is not null ? "Соперник: ИИ" : "";
        _terminalNotice.TooltipText = _terminalNotice.Text;

        var pose = Selected();
        _terminalUnit!.Visible = pose is not null || _selectedProject.Value != 0;
        _terminalUnitCard!.Visible = pose is not null;
        if (pose is { } selected)
        {
            string name = _catalog!.Presentations[selected.UnitType].Name;
            int max = _catalog.Units[selected.UnitType].MaxHealth;
            _terminalPortrait!.Texture = UnitIcon(selected.UnitType);
            _terminalSelection!.Text = $"{name}  ×{_selection.Count}\n{selected.Health}/{max} HP" + ConstructionStatus();
            if (_catalog.Units[selected.UnitType].Flight is not null)
                _terminalSelection.Text += $"\n{selected.Flight.Phase}" + (selected.Flight.Capacity > 0
                    ? $" · боезапас {selected.Flight.Ammo}/{selected.Flight.Capacity}" : "");
            _terminalSelection.TooltipText = _terminalSelection.Text;
            _terminalHealth!.MaxValue = max;
            _terminalHealth.Value = selected.Health;
        }
        else
        {
            _terminalPortrait!.Texture = null;
            _terminalSelection!.Text = _selectedProject.Value == 0 ? "Выберите объект" : "Проект строительства";
            _terminalSelection.TooltipText = "";
        }
        _terminalHealth!.Visible = pose is not null;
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
