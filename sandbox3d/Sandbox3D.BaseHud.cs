using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private BaseMatchScenario? _baseMatch;
    private UnitCatalog _baseCatalog = null!;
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
        _baseTypes = catalog.Units.Select((type, index) => (type.Id, index)).ToDictionary(entry => entry.Id, entry => entry.index);

        _unitPortrait = new();
        _switchSide = HudTiles.TerminalButton(_opponent is null ? "Сменить сторону · F8" : "Красные · ИИ",
            _baseMatch!.MapName, SwitchSide);
        _switchSide.Disabled = _opponent is not null;
        _hud = new TerminalHud(layer, _hudPanels, _tiles,
            owner => owner == 1 ? new("#80bbff") : owner == 2 ? new("#f28b77") : new("#f3e5b5"),
            _switchSide, ToggleLayout, _orderButtons, ArmOrder, Orders,
            portrait: _unitPortrait.View, northUp: true);
        _minimap = _hud.Minimap;
        _minimap.TextureFilter = CanvasItem.TextureFilterEnum.Nearest;
        _minimap.Navigate += CenterBaseCamera;
        _minimap.Order += MinimapOrder;
        _actionRow = _hud.Actions;
        _superweaponPanel = HudTiles.GlobalPanel(_hud.Root);
        _hudPanels.Add(_superweaponPanel);
        _quick = new QuickSelector(_hud.Shortcuts, _hudPanels, _tiles, this, (ids, add, primary) =>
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
        Orders.Refresh(_orderButtons, _groundAction, _hud);
        string info = selected is null ? (_selection.Count == 0 ? "Выберите юнита или здание" : $"Отряд · {_selection.Count}") :
            _baseCatalog.Presentations[selected.Type].Name;
        if (truck)
        {
            var cargo = selected!.Pose.Supply;
            info += $"   ·   Груз {cargo.Amount}/{cargo.Capacity}" + (cargo.Automatic ? "   ·   Добыча включена" : "");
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
        _hud.Notice.Text = _baseNotice.Length > 0 ? _baseNotice : _status.Text;
        _minimap.UpdateFog(frame, _fogView?.Texture);
        _minimap.UpdateMap(_baseMatch!.Grid, _baseCatalog.Locomotion!, frame.Poses, frame.Tick, _camera, frame.Contacts);
        _overlay.Rally = _overlay.RallyExit = null;
        if (selected is { Pose.HasRally: true } && !_camera.IsPositionBehind(Display(selected.Pose.Rally)))
        {
            _overlay.Rally = _camera.UnprojectPosition(Display(selected.Pose.Rally));
            _overlay.RallyExit = _camera.UnprojectPosition(selected.Node.Position);
        }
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
        if (_opponent is not null) return;
        uint next = _player == 1 ? 2u : 1u;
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
            case WorldEventKind.NoRoute: _baseNotice = "Маршрут недоступен"; break;
        }
    }
}
