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
    private MatchMenu? _menu;
    private Control? _matchMenu => _menu?.Root;
    private readonly FullscreenMode _fullscreen = new();
    private bool _exclusiveFullscreen => _fullscreen.Enabled;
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
        _hud.Minimap.TargetingOrder = () => _armedAction is UnitActionKind.Attack or UnitActionKind.AttackMove;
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
        _menu = new MatchMenu(this, _terminal!.Theme, ToggleMatchMenu, AddSettingsControls);
        _rtsPanels.Add(_menu.Root);
        var menu = _menu.Menu;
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
