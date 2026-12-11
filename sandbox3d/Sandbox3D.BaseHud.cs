using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private BaseMatchScenario? _baseMatch;
    private UnitCatalog _baseCatalog = null!;
    private Label _baseHeader = null!, _baseDetails = null!, _baseNoticeLabel = null!, _queueText = null!;
    private Label _productionTitle = null!;
    private Button _harvest = null!, _build = null!, _train = null!, _switchSide = null!, _rally = null!;
    private readonly Dictionary<UnitActionKind, Button> _orderButtons = [];
    private readonly Dictionary<string, Button> _quickSelect = [];
    private readonly List<PanelContainer> _hudPanels = [];
    private TerminalMinimap _minimap = null!;
    private PanelContainer _production = null!;
    private HBoxContainer _orderRow = null!;
    private ProgressBar _health = null!, _queueProgress = null!;
    private MeshInstance3D _sitePreview = null!;
    private StandardMaterial3D _siteMaterial = null!;
    private Vector3 _baseCameraRotation;
    private int _barracksType, _infantryType, _buildCost, _squadCost;
    private bool _placingBarracks;
    private string _baseNotice = "";

    private void CreateBaseHud(CanvasLayer layer, UnitCatalog catalog)
    {
        _baseCatalog = catalog;
        _baseCameraRotation = _camera.RotationDegrees;
        _barracksType = FindType("match-barracks");
        _infantryType = FindType("match-infantry");
        _buildCost = catalog.Units[_barracksType].Build!.Cost;
        _squadCost = BaseMatchScenario.SquadSize * catalog.Units[_infantryType].Build!.Cost;

        const int margin = 12, width = 266;
        var terminal = new Control { Name = "MatchHud", Theme = TerminalStyle.CreateTheme(), MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(terminal);
        terminal.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var dock = new VBoxContainer { Name = "RadarAndProduction", MouseFilter = Control.MouseFilterEnum.Ignore };
        dock.AddThemeConstantOverride("separation", 6);
        terminal.AddChild(dock);
        dock.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        dock.OffsetLeft = -width - margin;
        dock.OffsetRight = -margin;
        dock.OffsetTop = margin;
        dock.OffsetBottom = margin;
        var radar = Panel(dock, "Radar", out _);
        radar.AddChild(TerminalStyle.Heading(BaseMatchScenario.Name));
        _baseHeader = new Label();
        radar.AddChild(_baseHeader);
        _minimap = new TerminalMinimap
        {
            NorthUp = true, CustomMinimumSize = new(0, 144), TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
            TeamColor = owner => owner == 1 ? new("#80bbff") : owner == 2 ? new("#f28b77") : new("#f3e5b5"),
            TooltipText = "ЛКМ или перетаскивание — обзор карты\nПКМ — приказ выбранному отряду\nShift+ПКМ — в очередь"
        };
        _minimap.Navigate += CenterBaseCamera;
        _minimap.Order += MinimapOrder;
        radar.AddChild(_minimap);
        _switchSide = AddButton(radar, "Сменить сторону · F8", SwitchSide);
        var shortcuts = new HBoxContainer();
        Panel(dock, "QuickSelector", out _).AddChild(shortcuts);
        AddShortcut("match-truck", "Снабжение", "Выбрать грузовик снабжения");
        AddShortcut("match-engineer", "Инженер", "Выбрать инженера");
        AddShortcut("match-barracks", "Казармы", "Выбрать казармы");
        var production = Panel(dock, "ProductionHud", out _production);
        _productionTitle = TerminalStyle.Heading("ПРОИЗВОДСТВО");
        production.AddChild(_productionTitle);
        _build = AddButton(production, $"Построить казармы · {_buildCost}", BeginPlacement);
        _train = AddButton(production, $"Гранатомётчики ×{BaseMatchScenario.SquadSize} · {_squadCost}", TrainSquad);
        _rally = AddButton(production, "Точка сбора · M", () => ArmOrder(UnitActionKind.Move));
        _queueText = new Label();
        production.AddChild(_queueText);
        _queueProgress = Progress();
        production.AddChild(_queueProgress);

        var details = Panel(terminal, "UnitHud", out var unitPanel);
        unitPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft);
        unitPanel.GrowVertical = Control.GrowDirection.Begin;
        unitPanel.OffsetLeft = margin;
        unitPanel.OffsetTop = unitPanel.OffsetBottom = -margin;
        details.CustomMinimumSize = new(378, 0);
        details.AddChild(TerminalStyle.Heading("ВЫБРАНО"));
        _baseDetails = new();
        details.AddChild(_baseDetails);
        _health = Progress();
        details.AddChild(_health);
        _orderRow = new HBoxContainer();
        details.AddChild(_orderRow);
        AddOrder(UnitActionKind.Move, "Идти", "M");
        AddOrder(UnitActionKind.AttackMove, "Атака", "A");
        AddOrder(UnitActionKind.Patrol, "Патруль", "G");
        AddOrder(UnitActionKind.ForceFire, "Огонь", "F");
        AddOrder(UnitActionKind.Stop, "Стоп", "S");
        AddOrder(UnitActionKind.HoldPosition, "Стоять", "H");
        _harvest = AddButton(details, "Начать добычу", BeginHarvest);
        _baseNoticeLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        details.AddChild(_baseNoticeLabel);

        var footprint = catalog.Units[_barracksType].Footprint!;
        _siteMaterial = new()
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        _sitePreview = new()
        {
            Mesh = new BoxMesh { Size = new(2 * footprint.HalfWidth / (float)CellSize, 0.06f, 2 * footprint.HalfHeight / (float)CellSize) },
            MaterialOverride = _siteMaterial, Visible = false
        };
        AddChild(_sitePreview);
        return;

        VBoxContainer Panel(Node parent, string name, out PanelContainer panel)
        {
            panel = new PanelContainer { Name = name, MouseFilter = Control.MouseFilterEnum.Stop };
            parent.AddChild(panel);
            _hudPanels.Add(panel);
            var column = new VBoxContainer();
            panel.AddChild(column);
            return column;
        }

        static ProgressBar Progress() => new() { CustomMinimumSize = new(0, 5), ShowPercentage = false };

        static Button AddButton(Container parent, string label, Action action)
        {
            var button = new Button { Text = label, FocusMode = Control.FocusModeEnum.None, Disabled = true };
            button.Pressed += action;
            parent.AddChild(button);
            return button;
        }

        void AddShortcut(string type, string label, string tooltip)
        {
            var button = AddButton(shortcuts, label, () => SelectBaseActor(type));
            button.TooltipText = tooltip;
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            _quickSelect.Add(type, button);
        }

        void AddOrder(UnitActionKind kind, string label, string key)
        {
            _orderButtons.Add(kind, AddButton(_orderRow, $"{label} · {key}", () => ArmOrder(kind)));
        }
    }

    private int FindType(string id) =>
        Enumerable.Range(0, _baseCatalog.Units.Count).First(i => _baseCatalog.Units[i].Id == id);

    private ActorView? SelectedActor => _selection.Count == 1 && _actors.TryGetValue(_selection.Primary, out var actor) &&
        actor.Owner == _player ? actor : null;

    private void UpdateBaseHud(FrameExchange.FrameLease frame)
    {
        PlayerPose player = default;
        foreach (var p in frame.Players)
            if (p.Id == _player) player = p;
        _baseHeader.Text = $"{player.Name}   ·   Ресурс {player.Credits}";
        _baseHeader.Modulate = _player == 1 ? new("#a6cfff") : new("#ffb3a5");
        _switchSide.Disabled = false;
        var selected = SelectedActor;
        var type = selected is null ? null : _baseCatalog.Units[selected.Type];
        bool truck = type?.Supply?.Role == SupplyRole.Truck;
        bool builder = type?.ConstructionRange > 0;
        bool barracks = selected?.Type == _barracksType;
        int tasks = 0, progress = 0, duration = 0;
        bool canTrain = barracks && !selected!.Pose.Construction.Active;
        if (canTrain)
        {
            foreach (var task in frame.Tasks)
            {
                if (task.Producer != selected!.Pose.Id) continue;
                if (tasks++ != 0) continue;
                progress = task.Progress;
                duration = task.Duration;
            }
        }
        _harvest.Disabled = !truck || selected!.Pose.Supply.Automatic || FindMine() == default;
        _harvest.Visible = truck;
        _production.Visible = builder || barracks;
        _productionTitle.Text = builder ? "СТРОИТЕЛЬСТВО" : "ПРОИЗВОДСТВО";
        _build.Visible = builder;
        _build.Disabled = !builder || player.Credits < _buildCost || _placingBarracks;
        _train.Visible = barracks;
        _train.Disabled = !canTrain || player.Credits < _squadCost ||
            tasks + BaseMatchScenario.SquadSize > _baseCatalog.Units[_barracksType].TaskQueues[0].Capacity;
        _rally.Visible = barracks;
        _rally.Disabled = !canTrain;
        _queueText.Visible = barracks;
        _queueText.Text = tasks == 0 ? "Очередь пуста" : $"В очереди {tasks}   ·   Выпуск {progress * 100 / duration}%";
        _queueProgress.Visible = tasks > 0;
        _queueProgress.Value = tasks == 0 ? 0 : progress * 100.0 / duration;
        _orderRow.Visible = _selection.Ids.Length > 0 && !barracks;
        foreach (var (order, button) in _orderButtons) button.Disabled = !CanIssueOrder(order);
        foreach (var (id, button) in _quickSelect) button.Disabled = FindBaseActor(id) == default;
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
        _baseDetails.Text = info;
        _health.Visible = selected is not null;
        if (selected is not null && type is not null) _health.Value = selected.Pose.Health * 100.0 / type.MaxHealth;
        _baseNoticeLabel.Visible = _baseNotice.Length != 0;
        _baseNoticeLabel.Text = _baseNotice;
        _minimap.UpdateMap(_baseMatch!.Grid, _baseCatalog.Locomotion!, frame.Poses, frame.Tick, _camera);
        _overlay.Rally = _overlay.RallyExit = null;
        if (selected is { Pose.HasRally: true } && !_camera.IsPositionBehind(Display(selected.Pose.Rally)))
        {
            _overlay.Rally = _camera.UnprojectPosition(Display(selected.Pose.Rally));
            _overlay.RallyExit = _camera.UnprojectPosition(selected.Node.Position);
        }
    }

    private bool OverBaseHud(Vector2 pixel) => _hudPanels.Exists(panel => panel.IsVisibleInTree() && panel.GetGlobalRect().HasPoint(pixel));

    private EntityId FindBaseActor(string type)
    {
        int index = FindType(type);
        foreach (var (id, actor) in _actors)
            if (actor.Type == index && actor.Owner == _player) return id;
        return default;
    }

    private void SelectBaseActor(string type)
    {
        var id = FindBaseActor(type);
        if (id == default) return;
        ChangeSelection([id], SelectionChange.Replace);
        CenterOnSelection();
    }

    private void CenterBaseCamera(Vector2 point)
    {
        CancelDrag();
        var ground = new WorldPosition((int)(point.X * CellSize), (int)(point.Y * CellSize));
        _cameraFocus = new(point.X, _baseMatch!.Grid.SurfaceElevationAt(ground) / (float)CellSize, point.Y);
        PositionCamera();
    }

    private EntityId FindMine()
    {
        foreach (var (id, actor) in _actors)
            if (actor.Owner == _player && _baseCatalog.Units[actor.Type].Supply?.Role == SupplyRole.Mine &&
                actor.Pose.Supply.Amount > 0) return id;
        return default;
    }

    private void BeginHarvest()
    {
        var mine = FindMine();
        if (_harvest.Disabled || SelectedActor is not { } truck || mine == default) return;
        StartHarvest(truck.Pose.Id, mine);
    }

    private void StartHarvest(EntityId truck, EntityId mine)
    {
        _overlay.Orders.Reveal();
        _session!.Submit(CommandKind.UseAbility, entity: truck, targetEntity: mine, action: "harvest");
        _baseNotice = "Грузовик возит ресурс с шахты в центр снабжения";
    }

    private void BeginPlacement()
    {
        if (_build.Disabled) return;
        _placingBarracks = true;
        _groundAction = null;
        _baseNotice = "";
        UpdateStatus();
    }

    private WorldPosition? SiteAt(Vector2 pixel)
    {
        if (_terrain.Pick(_camera, pixel) is not { } picked) return null;
        var footprint = _baseCatalog.Units[_barracksType].Footprint!;
        var point = new WorldPosition(Snap(picked.X, footprint.HalfWidth), Snap(picked.Y, footprint.HalfHeight));
        return point with { Elevation = _baseMatch!.Grid.SurfaceElevationAt(point) };

        static int Snap(int value, int halfSize) =>
            (int)Math.Round((value - halfSize) / (double)CellSize, MidpointRounding.AwayFromZero) * CellSize + halfSize;
    }

    private bool SiteClear(WorldPosition point)
    {
        var type = _baseCatalog.Units[_barracksType].WithRotation(BaseMatchScenario.BuildingTurns(_player));
        var footprint = type.Footprint!;
        if (!footprint.AllowsConstruction(_baseMatch!.Grid, point, type.Locomotor)) return false;
        foreach (var actor in _actors.Values)
            if (_baseCatalog.Units[actor.Type].WithRotation(actor.Pose.QuarterTurns).Footprint is { } other &&
                footprint.Overlaps(point, other, actor.Pose.Current)) return false;
        return true;
    }

    private bool UpdateSitePreview(Vector2 pixel)
    {
        var point = SiteAt(pixel);
        _sitePreview.Visible = point.HasValue;
        if (point is not { } site) return false;
        _sitePreview.Position = Display(site) + Vector3.Up * 0.045f;
        _sitePreview.Quaternion = new Quaternion(Vector3.Up, _terrain.NormalAt(site));
        bool valid = SelectedActor is not null && SiteClear(site);
        _siteMaterial.AlbedoColor = valid ? new("#80efb970") : new("#ff8c7770");
        return valid;
    }

    private void PlaceBarracks(Vector2 pixel)
    {
        if (SelectedActor is not { } builder || SiteAt(pixel) is not { } point || !SiteClear(point))
        {
            _baseNotice = "Выберите свободную площадку";
            return;
        }
        _session!.Submit(CommandKind.PlanConstruction, point, entity: builder.Pose.Id, action: "site-barracks",
            quarterTurns: BaseMatchScenario.BuildingTurns(_player));
        _baseNotice = "Инженер направляется к площадке";
        CancelPlacement();
        UpdateStatus();
    }

    private void CancelPlacement()
    {
        if (!_placingBarracks) return;
        _placingBarracks = false;
        _sitePreview.Visible = false;
    }

    private void TrainSquad()
    {
        if (_train.Disabled || SelectedActor is not { } producer) return;
        _session!.Submit(CommandKind.EnqueueTask, entity: producer.Pose.Id, action: "infantry", amount: BaseMatchScenario.SquadSize);
        _baseNotice = "Отряд поставлен в очередь";
    }

    private void FocusBase()
    {
        _cameraFocus = Display(_baseMatch!.Base(_player));
        _cameraDistance = _baseCameraDistance * 0.58f;
        _camera.RotationDegrees = _baseCameraRotation + Vector3.Up * (180 * (_player - 1));
        PositionCamera();
    }

    private void SwitchSide()
    {
        _player = _player == 1 ? 2u : 1u;
        CancelDrag();
        CancelPlacement();
        _selection.Reset();
        _groundAction = null;
        _baseNotice = "";
        FocusBase();
        UpdateStatus();
    }

    private void UpdateBaseNotice(WorldEvent e)
    {
        if (e.Owner != 0 && e.Owner != _player) return;
        if (e.Entity != default && _actors.TryGetValue(e.Entity, out var actor) && actor.Owner != _player) return;
        switch (e.Kind)
        {
            case WorldEventKind.ConstructionStarted: _baseNotice = "Казармы строятся"; break;
            case WorldEventKind.ConstructionCompleted: _baseNotice = "Казармы готовы. Выберите здание для выпуска отряда"; break;
            case WorldEventKind.ProductionBlocked: _baseNotice = "Освободите выход из казарм"; break;
            case WorldEventKind.ActionUnavailable: _baseNotice = "Приказ отклонён. Проверьте площадку, ресурс или очередь"; break;
            case WorldEventKind.NoRoute: _baseNotice = "Маршрут недоступен"; break;
        }
    }
}
