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
    private readonly MatchText _matchText = new();
    private MatchMenu? _menu;
    private string? _missionHint;
    private MatchChatOverlay? _matchChat;
    private MapPingOverlay? _mapPings;
    private MatchEventLog? _eventLog;
    private Control? _matchMenu => _menu?.Root;
    private readonly FullscreenMode _fullscreen = new();
    private bool _exclusiveFullscreen => _fullscreen.Enabled;
    private bool _rightHud = true, _allHealth, _pauseBeforeMenu, _focusStartingBase;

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
        bool hasPings = _session?.Replay is null && (_networkMode == 0 || _fogViewer != 0);
        _hud = new TerminalHud(_matchText, layer, _rtsPanels, _tiles, TeamMarkerColor,
            _matchText.Button("menu.menu", "menu.match-menu-esc", ToggleMatchMenu), ToggleTerminalLayout, _actionButtons,
            (kind, queued) => ActivateAction(kind, queued), Orders, hasPings, fitCargo: FitCargoPanel);
        _hud.Minimap.Navigate += CenterCamera;
        _hud.Minimap.TargetingOrder = () => _armedAction is UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.Enter or UnitActionKind.UnloadAt;
        _hud.Minimap.Order += HandleMinimapOrder;
        if (hasPings)
            _mapPings = new(_rtsOverlay!, _hud.Minimap, _camera!);
        _typeScroll = _hud.Types;
        _typeRow = _hud.TypeRow;
        _queue = new TerminalQueue(_hud, type => Loc.Text(_catalog!.Presentations[type].Name), UnitIcon,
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
        _eventLog = new(_hud, _rtsPanels, _matchChat, _globalPanel!, CenterCamera, _alerts);
        if (_mapPings != null)
            _mapPings.Shown += (player, point) => _eventLog.Ping(_session?.Network is { } net && net.Player != player
                ? net.State.Slots[(int)player - 1].Name : null, point, player);
        if (_buildings) AddFootprintView();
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
        if (!_fullscreen.Set(GetWindow(), enabled)) return;
        if (GodotObject.IsInstanceValid(_fullscreenButton)) _fullscreenButton!.SetPressedNoSignal(enabled);
        if (save) SaveTerminalSettings();
    }

    private void AddMatchMenu()
    {
        _menu = new MatchMenu(_matchText, this, _terminal!.Theme, ToggleMatchMenu, controls => AddSettingsControls(controls, RefreshMatchLanguage),
            () => _session?.Local is { IsFinished: false } ? _saves : null);
        _rtsPanels.Add(_menu.Root);
        var menu = _menu.Menu;
        if (_campaign is { } run)
        {
            var briefing = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
            _matchText.Bind(() =>
            {
                string title = Loc.Text(run.Mission.Title);
                briefing.Text = title + "\n" + Loc.Text(run.Mission.Briefing);
                _missionHint = Loc.Format("campaign.objective", title);
            });
            menu.AddChild(briefing);
            menu.MoveChild(briefing, 0);
        }
        menu.AddChild(_matchText.Button("menu.developer-console", "@key(diagnostics)", () => { ToggleMatchMenu(); _diagnostics!.Visible = !_diagnostics.Visible; }));
        if (_networkMode == 0 && _session?.Replay is null) menu.AddChild(_matchText.Button("menu.restart-match", "menu.reset-current-match", () => { ToggleMatchMenu(); StartSession(); }));
        if (_recordPlaytest) menu.AddChild(_matchText.Button("menu.save-replay-and-quit", "menu.record-completed-ticks", () =>
        {
            try { SaveLocalReplay(); GetTree().Quit(); }
            catch (Exception error) when (error is IOException or InvalidOperationException) { GD.PushError(error.Message); _notice = error.Message; ToggleMatchMenu(); }
        }));
        if (_startedFromSetup)
            menu.AddChild(_matchText.Button("menu.new-match", "menu.return-to-map-and-player-selection", () => GetTree().CallDeferred(SceneTree.MethodName.ReloadCurrentScene)));
        if (_session?.Network is { } network)
        {
            menu.AddChild(_matchText.Button("menu.pause-resume-for-everyone", "menu.request-a-shared-pause", () => {
                if (!network.Completion.IsCompleted) network.Pause(network.State.Phase != OpenWarfareRTS.Network.MatchPhase.Paused);
            }));
            if (network.IsHost)
            {
                foreach (var slot in network.State.Slots.Where(s => _canHandOver && s.Player != 1 && _configuredOptions?.Seats[s.Player - 1].Controller != OpenWarfareRTS.Network.SlotController.None))
                    menu.AddChild(_matchText.Button("menu.toggle-ai-for-player", "menu.while-paused-assign-a-disconnected-player", () => {
                        if (!network.Completion.IsCompleted && network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Paused &&
                            !network.State.Slots[(int)slot.Player - 1].Connected)
                            network.SetAi(slot.Player, network.State.Slots[(int)slot.Player - 1].Controller != OpenWarfareRTS.Network.SlotController.Ai);
                    }, slot.Player));
                menu.AddChild(_matchText.Button("menu.end-match", "menu.end-the-match-for-everyone", () => { if (!network.Completion.IsCompleted) network.Stop(); }));
            }
            // Rejoining replaces the network session while keeping this HUD.
            _matchChat = new(_matchText, this, menu, ToggleMatchMenu, (text, allies) => _session!.Network!.SendChat(text, allies),
                network.Player == 0 ? null : () => _session?.Network is { } current &&
                    current.State.Slots.Any(s => s.Connected && s.Player != current.Player && SetupAllied(current.Player, s.Player)));
            menu.AddChild(_matchText.Button("menu.leave", "menu.if-the-host-leaves-the-match", () => { if (!network.Completion.IsCompleted) network.Leave(); }));
        }
        menu.AddChild(_matchText.Button("network.quit", "menu.quit-openwarfare-rts", () => GetTree().Quit()));
    }

    private void RefreshMatchLanguage() => RefreshMatchText(true);

    private void RefreshMatchText(bool settings)
    {
        _matchText.Refresh();
        if (settings) _menu!.RefreshSettings();
        _matchChat?.RefreshLanguage();
        _eventLog?.RefreshLanguage();
        _cargoPanel?.InvalidateLabels();
        _hud!.BuildTitle.Text = _quick?.Title ?? Loc.Text("hud.construction-and-upgrades");
        RebuildCommandPanel(preservePlacement: true);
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
        _hud.Notice.Text = _paused ? Loc.Text("network.paused") : _notice.Length > 0 ? NoticeText()
            : _sitePlacement is not null || _placing ? Loc.Text("menu.choose-site-to-rotate-esc-to")
            : HasTargetingMode() && !_pointerDown ? Loc.Text("menu.select-target-esc-to-cancel")
            : _missionHint ?? (_opponent is not null ? Loc.Text("menu.opponent-ai") : "");
        _hud.Notice.TooltipText = _hud.Notice.Text;

        var pose = Selected();
        _hud.Portrait.Texture = pose is { } unit ? UnitPortrait(unit) : null;
        string text = "";
        int max = 0;
        if (pose is { } selected)
        {
            string name = Loc.Text(_catalog!.Presentations[selected.UnitType].Name);
            max = _catalog.Units[selected.UnitType].MaxHealth;
            text = $"{name}  ×{_selection.Count}\n{selected.Health}/{max} HP" + ConstructionStatus();
            if (_catalog.Units[selected.UnitType].Flight is not null)
                text += $"\n{selected.Flight.Phase}";
            text += TerminalStyle.AmmoStatus(selected.Ammo);
            if (_selection.Count == 1 && selected.Presentation.Owner == CommandOwner &&
                _catalog.Units[selected.UnitType].Veterancy is { } veterancy)
            {
                var (rank, next) = veterancy.Progress(selected.Experience);
                text += $"\n{Loc.Text("unit.xp")} {selected.Experience}";
                if (next.HasValue) text += $"/{next.Value}";
                if (rank != null) text += $" · {Loc.Text(rank)}";
            }
        }
        _hud.ShowSelection(pose.HasValue, _selectedProject != default, text, pose?.Health ?? 0, max);
        UpdateHealthBars(alpha, Playfield());
    }

    private void UpdateHealthBars(float alpha, Rect2 field)
    {
        _rtsOverlay!.ClearBars();
        for (int i = 0; i < _displayCount; i++)
        {
            var pose = _displayPoses[i];
            var type = _catalog!.Units[pose.UnitType].WithRotation(pose.QuarterTurns);
            bool selected = _selection.Contains(pose.Id);
            bool showHealth = RtsOverlay.ShowHealth(pose, type, selected, _allHealth);
            if (!showHealth && !RtsOverlay.HasProgress(pose)) continue;
            var position = _sprites!.DisplayPosition(pose, alpha);
            float depth = (type.Footprint?.HalfHeight ?? type.Body.HalfHeight) / 1024f;
            position.Z -= depth;
            var point = _camera!.UnprojectPosition(position);
            _rtsOverlay.AddBars(pose, type, point, field, showHealth,
                pose.Capture.Progress > 0 ? TeamMarkerColor(pose.Capture.Owner) : default);
        }
    }
}
