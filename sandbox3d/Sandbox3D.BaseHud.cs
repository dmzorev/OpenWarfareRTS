using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private readonly MatchText _matchText = new();
    private BaseMatchScenario? _baseMatch;
    private UnitCatalog _baseCatalog = null!;
    private CargoPanel _cargoPanel = null!;
    private Button _unload = null!;
    private TerminalHud _hud = null!;
    private readonly HudTiles _tiles = new();
    private bool _rightHud = true;
    private Button _switchSide = null!, _rally = null!;
    private readonly Dictionary<UnitActionKind, Button> _orderButtons = [];
    private QuickSelector _quick = null!;
    private readonly List<Control> _hudPanels = [];
    private TerminalMinimap _minimap = null!;
    private VBoxContainer _superweaponPanel = null!;
    private Vector3 _baseCameraRotation;
    private Dictionary<string, int> _baseTypes = null!;
    private string _baseNotice = "";

    private void CreateBaseHud(CanvasLayer layer, UnitCatalog catalog)
    {
        _baseCatalog = catalog;
        _baseCameraRotation = _camera.RotationDegrees;
        if (_baseMatch!.OpeningYaw is { } yaw) _baseCameraRotation.Y = yaw;
        _baseTypes = catalog.Units.Select((type, index) => (type.Id, index)).ToDictionary(entry => entry.Id, entry => entry.index);

        _unitPortrait = new(PaintModel);
        _switchSide = HudTiles.TerminalButton(!HasOpponent ? "Сторона · F8" : "Красные · ИИ",
            _baseMatch.MapName, SwitchSide);
        _switchSide.Disabled = HasOpponent;
        var navigation = new HBoxContainer();
        navigation.AddChild(_menuButton);
        navigation.AddChild(_switchSide);
        _hud = new TerminalHud(_matchText, layer, _hudPanels, _tiles,
            TerminalStyle.TeamColor,
            navigation, ToggleLayout, _orderButtons, ArmOrder, Orders, hasPings: false,
            portrait: _unitPortrait.View, northUp: true, fitCargo: width => _cargoPanel?.Fit(width) ?? 0);
        _cargoPanel = new(_hud.UnitDock, _hudPanels);
        _minimap = _hud.Minimap;
        _minimap.TextureFilter = CanvasItem.TextureFilterEnum.Nearest;
        _minimap.Navigate += CenterBaseCamera;
        _minimap.TargetingOrder = () => _groundAction is UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.Enter or UnitActionKind.UnloadAt;
        _minimap.Order += MinimapOrder;
        _actionRow = _hud.Actions;
        _unload = HudTiles.HudTile(_tiles.Glyph("action-unload"), "Высадить всех", "Q");
        _unload.TooltipText = CargoPanel.UnloadHint(Key.Q.ToString());
        CargoPanel.BindUnload(_unload, ArmOrder);
        _actionRow.AddChild(_unload);
        _superweaponPanel = HudTiles.GlobalPanel(_hud.Root);
        _hudPanels.Add(_superweaponPanel);
        _quick = new QuickSelector(_matchText, _hud.Shortcuts, _hudPanels, _tiles, this, (ids, add, primary) =>
        {
            ChangeSelection(ids, add ? SelectionChange.Add : SelectionChange.Replace);
            if (primary != default) _selection.SetPrimary(primary);
        }, ids => CenterBaseCamera(new((float)ids.Average(id => _actors[id].Pose.Current.X) / CellSize,
            (float)ids.Average(id => _actors[id].Pose.Current.Y) / CellSize)), _ =>
        {
            CancelPlacement();
            _productionTick = -1;
        });
        CreateProductionPanel();
        CreateConstructionView(_hud.Unit);
        _hudPanels.Add(_cancelProject);
        _hud.Layout(_rightHud);
    }

    private void ToggleLayout()
    {
        _rightHud = !_rightHud;
        SaveSettings();
        _hud.Layout(_rightHud);
    }

    private int FindType(string id) => _baseTypes[id];

    private ActorView? SelectedActor => _selection.Count == 1 && _actors.TryGetValue(_selection.Primary, out var actor) &&
        actor.Owner == _player ? actor : null;

    private void UpdateBaseHud(FrameExchange.FrameLease frame)
    {
        PlayerPose player = default;
        foreach (var p in frame.Players)
            if (p.Id == _player) player = p;
        _hud.ShowResources(player, player.Name);
        var selected = SelectedActor;
        var type = selected is null ? null : _baseCatalog.Units[selected.Type];
        bool truck = type?.Supply?.Role == SupplyRole.Truck;
        _quick.Update(frame, _player);
        UpdateProductionHud(frame, player.Credits);
        UpdateConstructionView(frame);
        _hud.Orders.Visible = _selection.Count > 0 && (selected is null || !IsRallyProducer(selected));
        UpdateActionHud(frame);
        _unload.Modulate = _groundAction == UnitActionKind.UnloadAt ? TerminalHud.ActiveColor : Colors.White;
        Orders.Refresh(_orderButtons, _groundAction, _hud);
        string info = selected is null ? (_selection.Count == 0 ? "Выберите юнита или здание" : $"Отряд · {_selection.Count}") :
            _baseCatalog.Presentations[selected.Type].Name;
        if (truck)
        {
            var cargo = selected!.Pose.Supply;
            info += $"   ·   Груз {cargo.Amount}/{cargo.Capacity}" + (cargo.Automatic ? "   ·   Добыча включена" : "");
        }
        if (selected?.Pose.Emitter is { StealthRange: > 0 } emitter)
        {
            long remaining = emitter.DeployStartTick + emitter.DeployTicks - frame.Tick;
            info += emitter.Moving ? " · Для маскировки остановитесь" : remaining > 0
                ? $" · Маскировка через {remaining / (double)frame.TickRate:0.0} с" : " · Маскировка активна";
        }
        if (selected is { Pose.Construction: { Active: true } site })
            info += $"   ·   Стройка {site.Work * 100 / site.Required}%";
        else if (type?.Supply?.Role == SupplyRole.Mine)
            info += $"   ·   Запас {selected!.Pose.Supply.Amount}";
        if (_selectedProject != default)
        {
            var project = _projects.First(p => p.Id == _selectedProject);
            info = $"{_baseCatalog.Presentations[project.UnitType].Name} · {(project.Clearing ? "освобождение площадки" : "проект")}";
        }
        _cancelProject.Visible = _selectedProject != default;
        UpdateUnitCard(info, selected);
        _hud.Notice.Text = _baseNotice.Length > 0 ? Loc.Text(_baseNotice) : _status.Text;
        UpdateBaseMap(frame);
        _overlay.Rally = _overlay.RallyExit = null;
        if (selected is { Pose.HasRally: true } && !_camera.IsPositionBehind(Display(selected.Pose.Rally)))
        {
            _overlay.Rally = _camera.UnprojectPosition(Display(selected.Pose.Rally));
            _overlay.RallyExit = _camera.UnprojectPosition(selected.Node.Position);
        }
    }

    private void UpdateBaseMap(FrameExchange.FrameLease frame)
    {
        _minimap.UpdateFog(frame, _fogView?.Texture);
        _minimap.UpdateMap(_bridgeGrid ?? _baseMatch!.Grid, _baseCatalog.Locomotion!, frame.Poses, frame.Tick, _camera, frame.Contacts);
        _overlay.UpdateRadarContacts(frame.Contacts, _camera, ViewRect, _identifiedInView);
        UpdateRadarModels();
    }

    private bool OverBaseHud(Vector2 pixel) => _hudPanels.Exists(panel => panel.IsVisibleInTree() && panel.GetGlobalRect().HasPoint(pixel));

    private void CenterBaseCamera(Vector2 point)
    {
        CancelDrag();
        var ground = new WorldPosition((int)(point.X * CellSize), (int)(point.Y * CellSize));
        _cameraFocus = new(point.X, _baseMatch!.Grid.SurfaceElevationAt(ground) / (float)CellSize, point.Y);
        PositionCamera();
    }

    private void FocusBase(Vector3? openingFocus = null)
    {
        _cameraFocus = openingFocus ?? Display(_baseMatch!.Base(_player));
        _cameraDistance = _baseCameraDistance * 0.58f;
        _camera.RotationDegrees = _baseCameraRotation + Vector3.Up * (180 * (_player - 1));
        PositionCamera();
    }

    private void SwitchSide()
    {
        if (HasOpponent) return;
        uint next = _player < _baseMatch!.PlayerCount ? _player + 1 : 1;
        using var frame = _session?.Frames.AcquireLatest(ObservationViewer != 0 ? next : 0);
        if (frame is null) return;
        _player = next;
        CancelDrag();
        CancelPlacement();
        _selection.Reset();
        _quick.Reset();
        _selectedProject = default;
        _groundAction = null;
        _armedAbility = null;
        _baseNotice = "";
        _combatAudio?.Clear();
        if (frame.Viewer != 0)
        {
            _firingEvents.Clear();
            _barrelShots.Clear();
            _rocketSmoke.Clear();
            _lastExhaustTick = -1;
            _battleDamage.Clear();
        }
        FocusBase();
        UpdateStatus();
        PresentObservation(frame, _verifyBase ? 1 : RenderAlpha(frame, System.Diagnostics.Stopwatch.GetTimestamp()));
    }

    private void UpdateBaseNotice(WorldEvent e)
    {
        if (e.Owner != 0 && e.Owner != _player) return;
        var actor = _actors.GetValueOrDefault(e.Entity);
        if (actor is not null && actor.Owner != _player) return;
        switch (e.Kind)
        {
            case WorldEventKind.ConstructionStarted:
                _baseNotice = actor?.Pose.Upgrade.Project is not null ? "Начато улучшение" : "Начато строительство";
                break;
            case WorldEventKind.ConstructionCompleted:
                _baseNotice = actor?.Pose.Upgrade.Completed is not null ? "Улучшение завершено" : "Строительство завершено";
                break;
            case WorldEventKind.ConstructionCancelled: _baseNotice = "Проект отменён"; break;
            case WorldEventKind.ProductionBlocked: _baseNotice = "Освободите выход производителя"; break;
            case WorldEventKind.CommandDenied:
            case WorldEventKind.ActionUnavailable: _baseNotice = "Приказ отклонён. Проверьте площадку, ресурс или очередь"; break;
            case WorldEventKind.TransportFull: _baseNotice = "Свободных мест нет"; break;
            case WorldEventKind.UnloadBlocked: _baseNotice = "Для высадки нет свободного места"; break;
            case WorldEventKind.EnteredTransport:
            case WorldEventKind.Unloaded: _baseNotice = ""; break;
            case WorldEventKind.NoRoute: _baseNotice = "Маршрут недоступен"; break;
        }
    }
}
