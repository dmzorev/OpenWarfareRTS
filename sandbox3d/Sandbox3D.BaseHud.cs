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
    private Button _switchSide = null!, _rally = null!;
    private readonly Dictionary<UnitActionKind, Button> _orderButtons = [];
    private StancePanel _stancePanel = null!;
    private Label _mixedStances = null!;
    private readonly Dictionary<string, Button> _quickSelect = [];
    private readonly List<PanelContainer> _hudPanels = [];
    private TerminalMinimap _minimap = null!;
    private PanelContainer _production = null!, _constructionPanel = null!, _superweaponPanel = null!;
    private GridContainer _orderRow = null!;
    private ProgressBar _health = null!;
    private Vector3 _baseCameraRotation;
    private Dictionary<string, int> _baseTypes = null!;
    private string _baseNotice = "";

    private void CreateBaseHud(CanvasLayer layer, UnitCatalog catalog)
    {
        _baseCatalog = catalog;
        _baseCameraRotation = _camera.RotationDegrees;
        _baseTypes = catalog.Units.Select((type, index) => (type.Id, index)).ToDictionary(entry => entry.Id, entry => entry.index);

        const int margin = 12, width = 288;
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
        radar.AddChild(TerminalStyle.Heading(_baseMatch!.MapName));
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
        _switchSide = AddButton(radar, _opponent is null ? "Сменить сторону · F8" : "Красные · ИИ", SwitchSide);
        _switchSide.Disabled = _opponent is not null;
        var shortcuts = new HBoxContainer();
        Panel(dock, "QuickSelector", out _).AddChild(shortcuts);
        AddShortcut("match-truck", "Снабжение", "Выбрать грузовик снабжения");
        AddShortcut("match-engineer", "Инженер", "Выбрать инженера");
        AddShortcut("match-barracks", "Казармы", "Выбрать казармы");
        CreateSuperweaponPanel(Panel(dock, "SuperweaponHud", out _superweaponPanel));
        var construction = Panel(dock, "ConstructionHud", out _constructionPanel);
        CreateProductionPanel(Panel(dock, "ProductionHud", out _production), construction);

        var details = Panel(terminal, "UnitHud", out var unitPanel);
        unitPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft);
        unitPanel.GrowVertical = Control.GrowDirection.Begin;
        unitPanel.OffsetLeft = margin;
        unitPanel.OffsetTop = unitPanel.OffsetBottom = -margin;
        details.CustomMinimumSize = new(378, 0);
        details.AddChild(TerminalStyle.Heading("ЮНИТ"));
        _baseDetails = new();
        CreateUnitCard(details, _baseDetails);
        _health = Progress();
        details.AddChild(_health);
        _orderRow = new GridContainer { Columns = 4 };
        details.AddChild(_orderRow);
        AddOrder(UnitActionKind.Move, "Идти", "M");
        AddOrder(UnitActionKind.AttackMove, "Атака", "A");
        AddOrder(UnitActionKind.Patrol, "Патруль", "G");
        AddOrder(UnitActionKind.Defend, "Охрана", "D");
        AddOrder(UnitActionKind.ForceFire, "Огонь", "F");
        AddOrder(UnitActionKind.Stop, "Стоп", "S");
        AddOrder(UnitActionKind.HoldPosition, "Стоять", "H");
        var stances = new GridContainer { Name = "Stances", Columns = 3 };
        details.AddChild(stances);
        _stancePanel = new(stances, binding => new Button
        {
            Text = binding.Label, FocusMode = Control.FocusModeEnum.None, TooltipText = $"Alt+{binding.Key}"
        }, stance => SetSelectedStance(stance), new Color("#72e5f4"));
        _mixedStances = new Label { Text = "Разные боевые режимы", Visible = false };
        details.AddChild(_mixedStances);
        _actionRow = new HBoxContainer { Name = "Actions", Visible = false };
        details.AddChild(_actionRow);
        _baseNoticeLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        details.AddChild(_baseNoticeLabel);

        CreateConstructionView(details);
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

    private int FindType(string id) => _baseTypes[id];

    private ActorView? SelectedActor => _selection.Count == 1 && _actors.TryGetValue(_selection.Primary, out var actor) &&
        actor.Owner == _player ? actor : null;

    private void UpdateBaseHud(FrameExchange.FrameLease frame)
    {
        PlayerPose player = default;
        foreach (var p in frame.Players)
            if (p.Id == _player) player = p;
        _baseHeader.Text = $"{player.Name} · Ресурс {player.Credits}";
        if (player.EnergyProduced != 0 || player.EnergyConsumed != 0)
            _baseHeader.Text += $" · ⚡ {player.EnergyProduced}/{player.EnergyConsumed}";
        _baseHeader.Modulate = player.LowPower ? new("#ffcf82") : _player == 1 ? new("#a6cfff") : new("#ffb3a5");
        var selected = SelectedActor;
        var type = selected is null ? null : _baseCatalog.Units[selected.Type];
        bool truck = type?.Supply?.Role == SupplyRole.Truck;
        UpdateProductionHud(frame, player.Credits);
        UpdateConstructionView(frame);
        _orderRow.Visible = _selection.Count > 0 && (selected is null || !IsRallyProducer(selected));
        foreach (var (order, button) in _orderButtons) button.Disabled = !CanIssueOrder(order);
        _mixedStances.Visible = _stancePanel.Refresh(StanceRecipients(), hideWhenUnavailable: true);
        UpdateActionHud(frame);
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
        if (_selectedProject != default)
        {
            var project = _projects.First(p => p.Id == _selectedProject);
            info = $"{_baseCatalog.Presentations[project.UnitType].Name} · {(project.Clearing ? "освобождение площадки" : "проект")}";
        }
        _cancelProject.Visible = _selectedProject != default;
        UpdateUnitCard(info, selected);
        _baseNoticeLabel.Visible = _baseNotice.Length != 0;
        _baseNoticeLabel.Text = _baseNotice;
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
