using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private readonly record struct BuildingOrder(ProductionDefinition Recipe, int UnitType, TaskPose? Task);
    private BuildingOrder? _placement;
    private int _placementTurns;
    private (WorldPosition Anchor, Vector2 Pixel, int OriginalTurns)? _placementDrag;
    private Node3D? _siteGhost;
    private readonly StandardMaterial3D _ghostMaterial = new()
    {
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
    };
    private long _placeRequestTick = -1;
    private MeshInstance3D _sitePreview = null!, _projectView = null!;
    private (WorldPosition Position, int Type, int Turns, bool Valid)? _previewStamp;
    private readonly List<ConstructionProjectPose> _projects = [];
    private EntityId _selectedProject;
    private Button _cancelProject = null!;
    private long _projectTick = -1;
    private uint _projectViewer;
    private EntityId _highlightedProject;
    private NavigationGrid SiteGrid => _baseMatch!.Grid;
    private bool IsPlacing => _placement.HasValue;

    private void CreateConstructionView(VBoxContainer details)
    {
        _cancelProject = new Button { Text = "Отменить проект", Visible = false, FocusMode = Control.FocusModeEnum.None };
        _cancelProject.Pressed += CancelProject;
        details.AddChild(_cancelProject);
        var material = new StandardMaterial3D
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true
        };
        _sitePreview = new MeshInstance3D { Mesh = new ImmediateMesh(), MaterialOverride = material, Visible = false };
        _projectView = new MeshInstance3D { Mesh = new ImmediateMesh(), MaterialOverride = material, Visible = false };
        AddChild(_sitePreview);
        AddChild(_projectView);
    }

    private void BeginPlacement(ProductionDefinition recipe, TaskPose? task)
    {
        CancelPlacement();
        CancelAbility();
        CancelDrag();
        _groundAction = null;
        _placement = new(recipe, task?.UnitType ?? FindType(recipe.Unit), task);
        _placementTurns = BaseMatchScenario.BuildingTurns(_player);
        _siteGhost = _models[_placement.Value.UnitType].Scene.Instantiate<Node3D>();
        _siteGhost.ProcessMode = ProcessModeEnum.Disabled;
        foreach (MeshInstance3D mesh in _siteGhost.FindChildren("*", "MeshInstance3D", recursive: true, owned: false))
        {
            mesh.MaterialOverride = _ghostMaterial;
            mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        }
        _sitePreview.AddChild(_siteGhost);
        _baseNotice = "";
        UpdateStatus();
    }

    private void UpdatePlacementDrag(Vector2 pixel)
    {
        if (_placementDrag is not { } drag) return;
        var anchor = Display(drag.Anchor);
        _placementTurns = PlanarCamera.GroundPoint(_camera, pixel, anchor.Y) is { } end
            ? BuildingPlacement.DragTurns(drag.OriginalTurns, drag.Pixel.DistanceTo(pixel), end.X - anchor.X, end.Z - anchor.Z)
            : drag.OriginalTurns;
        _cursorRefresh = 0;
    }

    private void HandlePlacement(InputEventMouseButton button)
    {
        if (button.Pressed)
        {
            if (_terrain.Pick(_camera, button.Position) is { } anchor)
                _placementDrag = (anchor, button.Position, _placementTurns);
        }
        else if (_placementDrag.HasValue)
        {
            UpdatePlacementDrag(button.Position);
            PlaceBuilding(button.Position, button.ShiftPressed);
            _placementDrag = null;
        }
    }

    private WorldPosition? SiteAt(Vector2 pixel)
    {
        if (_placement is not { } site || (_placementDrag?.Anchor ?? _terrain.Pick(_camera, pixel)) is not { } picked) return null;
        var footprint = _baseCatalog.Units[site.UnitType].WithRotation(_placementTurns).Footprint!;
        var point = BuildingPlacement.Snap(picked, footprint, SiteGrid.CellSize);
        return point with { Elevation = SiteGrid.SurfaceElevationAt(point) };
    }

    private string? SiteProblem(BuildingOrder site, WorldPosition point, UnitDefinition type)
    {
        var footprint = type.Footprint!;
        if (!footprint.AllowsConstruction(SiteGrid, point, type.Locomotor))
            return "Для основания нужна ровная свободная площадка";
        foreach (var actor in _actors.Values)
            if (BuildingPlacement.OverlapsStationary(footprint, point, _baseCatalog.Units[actor.Type], actor.Pose))
                return "Площадка занята зданием";

        if (site.Task is { } task)
        {
            if (!BrowsingProducer(task.Producer) || !OwnsActor(task.Producer) ||
                !_selectedTasks.Any(entry => entry.Id == task.Id && entry.Ready)) return "Готовый заказ недоступен";
            var producer = _actors[task.Producer].Pose;
            var from = _baseCatalog.Units[producer.UnitType].WithRotation(producer.QuarterTurns);
            long radius = RecipeBuild(_baseCatalog.Units[producer.UnitType].Products[task.Product]).PlacementRadius;
            if (ObjectGeometry.DistanceSquared(from, producer.Current, type, point, out _, out _) > radius * radius)
                return "Площадка вне радиуса размещения";
        }
        else if (!SiteBuilders(site, point).Any())
            return "Для площадки нужен доступный строитель и ресурс";
        return null;
    }

    private IEnumerable<ActorView> SiteBuilders(BuildingOrder site, WorldPosition point) =>
        ProductRecipients(site.Recipe).Where(actor => CanOrderProduct(actor, site.Recipe) && CanBuildAt(actor, point));

    private bool CanBuildAt(ActorView actor, WorldPosition point)
    {
        var type = _baseCatalog.Units[actor.Type];
        long range = type.ConstructionRange;
        return range > 0 && (type.Movable || MovementMath.DistanceSquared(actor.Pose.Current, point) <= range * range);
    }

    private bool UpdateSitePreview(Vector2 pixel)
    {
        var point = SiteAt(pixel);
        _sitePreview.Visible = point.HasValue;
        if (_placement is not { } order || point is not { } site) return false;
        var type = _baseCatalog.Units[order.UnitType].WithRotation(_placementTurns);
        bool valid = SiteProblem(order, site, type) is null;
        var stamp = (site, order.UnitType, _placementTurns, valid);
        if (_previewStamp != stamp)
        {
            _previewStamp = stamp;
            _siteGhost!.Position = Display(site);
            _siteGhost.Rotation = new(0, -_placementTurns * Mathf.Pi / 2, 0);
            _ghostMaterial.AlbedoColor = valid ? new("#80efb960") : new("#ff8c7760");
            var mesh = (ImmediateMesh)_sitePreview.Mesh;
            mesh.ClearSurfaces();
            mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
            var footprint = type.Footprint!;
            AddFootprint(mesh, footprint, site, valid ? new("#80efb970") : new("#ff8c7770"), 0.045f);
            // The front of the unrotated model faces +Z. Keep this marker outside the footprint.
            var forward = _siteGhost.Basis.Z.Normalized();
            var side = _siteGhost.Basis.X.Normalized() * 0.42f;
            float depth = (_placementTurns % 2 == 0 ? footprint.HalfHeight : footprint.HalfWidth) / (float)CellSize;
            var edge = Display(site) + Vector3.Up * 0.09f + forward * (depth + 0.06f);
            mesh.SurfaceSetColor(valid ? new Color("#c4ffde") : new Color("#ffb198"));
            mesh.SurfaceAddVertex(edge - side);
            mesh.SurfaceAddVertex(edge + side);
            mesh.SurfaceAddVertex(edge + forward * 0.65f);
            mesh.SurfaceEnd();
        }
        return valid;
    }

    private void PlaceBuilding(Vector2 pixel, bool queued)
    {
        if (_placement is not { } order || SiteAt(pixel) is not { } point) return;
        var type = _baseCatalog.Units[order.UnitType].WithRotation(_placementTurns);
        if (SiteProblem(order, point, type) is { } problem)
        {
            _baseNotice = problem;
            return;
        }

        if (order.Task is { } task)
        {
            if (_productionTick == _placeRequestTick) return;
            SubmitCommand(CommandKind.PlaceProduced, point, entity: task.Producer, action: order.Recipe.Id,
                taskId: task.Id, quarterTurns: _placementTurns);
            _placeRequestTick = _productionTick;
        }
        else
        {
            var ids = SiteBuilders(order, point).Select(actor => actor.Pose.Id).ToArray();
            SubmitCommand(CommandKind.PlanConstruction, point, recipients: new(ids), queued: queued,
                action: order.Recipe.Id, quarterTurns: _placementTurns);
            if (!queued) CancelPlacement();
        }
        _baseNotice = "";
        _overlay.Orders.Reveal();
        UpdateStatus();
    }

    private bool RotatePlacement(Key key)
    {
        if (!IsPlacing || _placementDrag.HasValue || key is not (Key.Bracketleft or Key.Bracketright)) return false;
        _placementTurns = (_placementTurns + (key == Key.Bracketright ? 1 : 3)) % 4;
        _cursorRefresh = 0;
        return true;
    }

    private void CancelPlacement()
    {
        if (!IsPlacing) return;
        _placement = null;
        _placementDrag = null;
        _siteGhost?.QueueFree();
        _siteGhost = null;
        _placeRequestTick = -1;
        _sitePreview.Visible = false;
        _previewStamp = null;
    }

    private void UpdateConstructionView(FrameExchange.FrameLease frame)
    {
        if (_projectTick == frame.Tick && _projectViewer == _player && _highlightedProject == _selectedProject) return;
        _projectTick = frame.Tick;
        _projectViewer = _player;
        _projects.Clear();
        foreach (var project in frame.ConstructionProjects)
            if (project.Owner == _player) _projects.Add(project);
        if (!_projects.Any(project => project.Id == _selectedProject)) _selectedProject = default;
        _highlightedProject = _selectedProject;

        var mesh = (ImmediateMesh)_projectView.Mesh;
        mesh.ClearSurfaces();
        _projectView.Visible = _projects.Count > 0;
        if (!_projectView.Visible) return;
        mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);
        foreach (var project in _projects)
        {
            var footprint = _baseCatalog.Units[project.UnitType].WithRotation(project.QuarterTurns).Footprint!;
            var color = project.Id == _selectedProject ? new Color("#a5dfe6a8") :
                project.Clearing ? new Color("#f9e58b60") : new Color(TerminalStyle.TeamColor(project.Owner), 0.38f);
            AddFootprint(mesh, footprint, project.Position, color, 0.025f);
        }
        mesh.SurfaceEnd();
    }

    private void AddFootprint(ImmediateMesh mesh, FootprintDefinition footprint, WorldPosition center, Color color, float height)
    {
        var grid = SiteGrid;
        int step = grid.CellSize;
        foreach (var stamp in footprint.Cells)
        {
            var box = footprint.Bounds(stamp, center);
            int top = Math.Max(0, box.MinY), left = Math.Max(0, box.MinX);
            int bottom = Math.Min(grid.Height * step, box.MaxY), right = Math.Min(grid.Width * step, box.MaxX);
            for (int y = top; y < bottom; y += step)
                for (int x = left; x < right; x += step)
                {
                    int cell = y / step * grid.Width + x / step;
                    int x1 = Math.Min(x + step, right), y1 = Math.Min(y + step, bottom);
                    var a = FootprintVertex(cell, x, y);
                    var b = FootprintVertex(cell, x1, y);
                    var c = FootprintVertex(cell, x, y1);
                    var d = FootprintVertex(cell, x1, y1);
                    mesh.SurfaceSetColor(color);
                    mesh.SurfaceAddVertex(a);
                    mesh.SurfaceAddVertex(b);
                    mesh.SurfaceAddVertex(c);
                    mesh.SurfaceAddVertex(b);
                    mesh.SurfaceAddVertex(d);
                    mesh.SurfaceAddVertex(c);
                }
        }

        Vector3 FootprintVertex(int cell, int x, int y) =>
            Display(new(x, y, grid.SurfaceElevationAt(cell, x, y))) + Vector3.Up * height;
    }

    private ConstructionProjectPose? PickProject(WorldPosition? point)
    {
        if (point is not { } location) return null;
        foreach (var project in _projects)
        {
            var type = _baseCatalog.Units[project.UnitType].WithRotation(project.QuarterTurns);
            if (BuildingPlacement.Contains(type.Footprint!, project.Position, location)) return project;
        }
        return null;
    }

    private void SelectProject(ConstructionProjectPose project)
    {
        ChangeSelection([], SelectionChange.Replace);
        _selectedProject = project.Id;
    }

    private void CancelProject()
    {
        if (_selectedProject == default) return;
        SubmitCommand(CommandKind.CancelConstruction, owner: _player, targetEntity: _selectedProject);
        _selectedProject = default;
    }

    private EntityId[] Assistants(EntityId target, WorldPosition? point, out EntityId site)
    {
        site = default;
        if (_baseMatch is null) return [];
        WorldPosition position;
        if (_actors.TryGetValue(target, out var actor) && actor.Owner == _player && actor.Pose.Construction.Active)
        {
            site = target;
            position = actor.Pose.Current;
        }
        else if (target == default && PickProject(point) is { } project)
        {
            site = project.Id;
            position = project.Position;
        }
        else return [];
        return SelectedProductionActors(useCatalogue: false).Where(builder => CanBuildAt(builder, position)).Select(builder => builder.Pose.Id).ToArray();
    }
}
