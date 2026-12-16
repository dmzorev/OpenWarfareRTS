#if TOOLS
using System.Text.Json;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Godot.Authoring;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Godot.Rendering;

[Tool]
public partial class Sandbox3DMapEditor : EditorPlugin
{
    private EditorDock _dock = null!;
    private VBoxContainer _tools = null!;
    private Label _status = null!;
    private EditorResourcePicker _brush = null!;
    private SpinBox _turns = null!;
    private OptionButton _mode = null!;
    private LineEdit _type = null!;
    private OpenRtsMapGizmos _gizmos = null!;
    private MeshInstance3D? _preview;
    private MeshInstance3D? _cursor;
    private Vector2I _cursorSize;
    private TerrainSurface? _surface;
    private NavigationGrid? _grid;
    private OpenRtsTerrainStroke? _stroke;
    private readonly HashSet<Vector2I> _cells = [];
    private Vector2I? _lastCell;
    private bool _refresh;
    private int _playtest = -1;
    private static OpenRtsMap? OpenMap => EditorInterface.Singleton.GetEditedSceneRoot() as OpenRtsMap;

    public override void _EnterTree()
    {
        _dock = new() { Title = "Карты OpenWarfare 3D", LayoutKey = "OpenWarfareMaps3D", DefaultSlot = EditorDock.DockSlot.LeftBr };
        var body = new VBoxContainer { CustomMinimumSize = new(250, 0) };
        _dock.AddChild(body);
        AddDock(_dock);
        Button(body, "Новая карта в пустой сцене", () =>
        {
            if (EditorInterface.Singleton.GetEditedSceneRoot() is not null)
                throw new InvalidOperationException("Сначала откройте пустую сцену.");
            EditorInterface.Singleton.AddRootNode(new Sandbox3DMapRoot
            {
                Name = "Map", ContentManifest = Sandbox3DMap.ManifestPath, TerrainId = "ground", VisualId = "ground"
            });
        });
        _tools = new VBoxContainer();
        body.AddChild(_tools);
        _mode = new OptionButton();
        foreach (string mode in new[] { "Выбор узлов", "Рисовать кистью", "Поставить старт", "Поставить объект" }) _mode.AddItem(mode);
        _mode.ItemSelected += _ => CancelStroke();
        _tools.AddChild(_mode);
        _brush = new EditorResourcePicker { BaseType = nameof(OpenRtsTerrainBrush) };
        _brush.ResourceSelected += (resource, _) => EditorInterface.Singleton.EditResource(resource);
        _tools.AddChild(_brush);
        _turns = new SpinBox { MinValue = 0, MaxValue = 3, Step = 1, Suffix = "× 90°" };
        _tools.AddChild(_turns);
        _type = new LineEdit { Text = "scout", PlaceholderText = "ID типа объекта" };
        _tools.AddChild(_type);
        Button(_tools, "Обновить рельеф", RefreshPreview);
        Button(_tools, "Собрать карту", () => Publish(play: false));
        Button(_tools, "Собрать и запустить", () => Publish(play: true));
        Button(_tools, "Остановить тестовый матч", StopPlaytest);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        body.AddChild(_status);
        _gizmos = new OpenRtsMapGizmos
        {
            MarkerHeight = node => GroundHeight(node.GlobalPosition.X, node.GlobalPosition.Z) - node.GlobalPosition.Y
        };
        AddNode3DGizmoPlugin(_gizmos);

        SetInputEventForwardingAlwaysEnabled();
        SceneChanged += SceneOpened;
        GetUndoRedo().VersionChanged += SchedulePreview;
        EditorInterface.Singleton.GetInspector().PropertyEdited += PropertyEdited;
        SceneOpened(EditorInterface.Singleton.GetEditedSceneRoot());
        var source = OS.GetCmdlineUserArgs().FirstOrDefault(arg => arg.StartsWith("--build-map=", StringComparison.Ordinal));
        if (source is not null)
            Callable.From(() => { _ = BuildFromCommandLine(source[12..]); }).CallDeferred();
    }

    public override void _ExitTree()
    {
        SceneChanged -= SceneOpened;
        GetUndoRedo().VersionChanged -= SchedulePreview;
        EditorInterface.Singleton.GetInspector().PropertyEdited -= PropertyEdited;
        ClearPreview();
        StopPlaytest();
        RemoveNode3DGizmoPlugin(_gizmos);
        _gizmos.Dispose();
        RemoveDock(_dock);
        _dock.QueueFree();
    }

    private void Button(VBoxContainer parent, string title, Action run)
    {
        var button = new Button { Text = title };
        parent.AddChild(button);
        button.Pressed += () =>
        {
            try { run(); }
            catch (Exception error) { ShowError(error); }
        };
    }

    private void SceneOpened(Node? node)
    {
        CancelStroke();
        ClearPreview();
        _mode.Select(0);
        _tools.Visible = node is OpenRtsMap;
        _status.Text = node is OpenRtsMap ? "" : "Откройте сцену с корнем OpenRtsMap.";
        SchedulePreview();
    }

    private void PropertyEdited(string property) => SchedulePreview();
    private void SchedulePreview() => _refresh = true;

    public override void _Process(double delta)
    {
        if (!_refresh) return;
        _refresh = false;
        try { RefreshPreview(); }
        catch (Exception error) { _status.Text = error.Message; }
    }

    private void RefreshPreview()
    {
        if (OpenMap is not { } root) return;
        var catalog = Sandbox3DMap.BuildGame(Sandbox3DMap.LoadManifest(root.ContentManifest)).Catalog;
        var source = MapSceneExtractor.Extract(root);
        var map = MapCompiler.Compile(source, catalog).Map;
        ClearPreview();
        _preview = new MeshInstance3D { Name = "TerrainPreview", Visible = root.DrawCompiledTerrain };
        _surface = Sandbox3DMap.CreateTerrain(map, root, _preview, out _, out _);
        _preview.Mesh = _surface.Mesh;
        BridgeArtwork? bridges = null;
        foreach (var obj in source.Objects)
            if (obj.Bridge is { } deck)
            {
                bridges ??= Sandbox3D.BridgeRenderer(null);
                float level = map.Grid.SurfaceAt(map.Grid.Index(new(deck.X, deck.Y))).Elevation / (float)WorldPosition.UnitsPerCell;
                foreach (var state in bridges.Build(deck, level, map.HasWaterUnderpass(deck))) _preview.AddChild(state);
            }
        _gizmos.Catalog = map.Catalog;
        _grid = map.Grid;
        root.AddChild(_preview, @internal: Node.InternalMode.Back);
        foreach (var node in root.FindChildren("*", "Node3D").OfType<Node3D>())
            if (node is OpenRtsMapObject or OpenRtsMapGroup or OpenRtsMapStart) node.UpdateGizmos();
        _status.Text = $"{map.Id} · {map.Grid.Width} × {map.Grid.Height}";
        if (root is Sandbox3DMapRoot { Climate: { } climate })
            _status.Text += $"\nКлимат · {climate.ResourceName}";
    }

    private void ClearPreview()
    {
        _surface = null;
        _grid = null;
        if (IsInstanceValid(_preview)) _preview!.Free();
        _preview = null;
        _cursor = null;
    }

    public override int _Forward3DGuiInput(Camera3D camera, InputEvent input)
    {
        int pass = (int)AfterGuiInput.Pass, stop = (int)AfterGuiInput.Stop;
        if (_mode.Selected == 0 || OpenMap is not { } root) return pass;
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            CancelStroke();
            _mode.Select(0);
            return stop;
        }
        if (input is InputEventWithModifiers { AltPressed: true }) { CancelStroke(); return pass; }
        if (input is not InputEventMouse mouse) return pass;
        try
        {
            var hitCell = CellAt(root, camera, mouse.Position);
            if (_mode.Selected == 1) UpdateBrushCursor(root, hitCell);
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
            {
                if (!button.Pressed) { CommitStroke(root); return stop; }
                if (hitCell is not { } cell) return stop;
                if (_mode.Selected != 1)
                {
                    AddMarker(root, cell, start: _mode.Selected == 2);
                    _mode.Select(0);
                    return stop;
                }
                if (_brush.EditedResource is not OpenRtsTerrainBrush brush)
                    throw new InvalidOperationException("Выберите ресурс кисти.");
                _stroke = new OpenRtsTerrainStroke { StrokeId = Guid.NewGuid().ToString("N"),
                    Brush = brush.Snapshot(), QuarterTurns = (int)_turns.Value };
                AddCells(root, cell);
                return stop;
            }
            if (_stroke is not null && input is InputEventMouseMotion)
            {
                if ((mouse.ButtonMask & MouseButtonMask.Left) == 0) CommitStroke(root);
                else if (hitCell is { } cell) AddCells(root, cell);
                else _lastCell = null;
                return stop;
            }
        }
        catch (Exception error) { CancelStroke(); ShowError(error); return stop; }
        return pass;
    }

    private float GroundHeight(float x, float z)
    {
        if (_grid is not { } grid || x < 0 || z < 0 || x >= grid.Width || z >= grid.Height) return 0;
        int size = WorldPosition.UnitsPerCell;
        return grid.SurfaceElevationAt(new WorldPosition((int)(x * size), (int)(z * size))) / (float)size;
    }

    private void UpdateBrushCursor(OpenRtsMap root, Vector2I? hit)
    {
        var brush = _stroke?.Brush ?? _brush.EditedResource as OpenRtsTerrainBrush;
        if (hit is not { } cell || brush is null || _preview is null || !_preview.Visible)
        {
            if (_cursor is not null) _cursor.Visible = false;
            return;
        }
        if (_cursor is null)
        {
            _cursor = new MeshInstance3D { MaterialOverride = new StandardMaterial3D
                { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, NoDepthTest = true } };
            _preview.AddChild(_cursor);
        }
        int turns = _stroke?.QuarterTurns ?? (int)_turns.Value;
        Vector2I size = turns % 2 == 0 ? brush.Size : new(brush.Size.Y, brush.Size.X);
        if (_cursor.Mesh is null || _cursorSize != size)
        {
            var lines = new ImmediateMesh();
            lines.SurfaceBegin(Mesh.PrimitiveType.Lines);
            foreach (var point in MapPreviewGeometry.Box(0, 0, size.X, size.Y)) lines.SurfaceAddVertex(point);
            lines.SurfaceEnd();
            _cursor.Mesh = lines;
            _cursorSize = size;
        }
        _cursor.Visible = true;
        _cursor.Position = new(cell.X, GroundHeight(cell.X + 0.5f, cell.Y + 0.5f), cell.Y);
        ((StandardMaterial3D)_cursor.MaterialOverride).AlbedoColor =
            MapTerrain.Fits(cell, root.Size, brush.Size, turns) ? Colors.Yellow : Colors.Red;
    }

    private Vector2I? CellAt(OpenRtsMap root, Camera3D camera, Vector2 pixel)
    {
        Vector3 hit;
        if (_surface is { } surface)
        {
            var picked = surface.Pick(camera, pixel, out float depth, out hit);
            if (picked is { } point)
                return new(point.X / WorldPosition.UnitsPerCell, point.Y / WorldPosition.UnitsPerCell);
            if (float.IsFinite(depth)) return Inside(hit);
        }
        var origin = camera.ProjectRayOrigin(pixel);
        var direction = camera.ProjectRayNormal(pixel);
        if (Math.Abs(direction.Y) < 0.000001f || -origin.Y / direction.Y < 0) return null;
        return Inside(origin - direction * (origin.Y / direction.Y));

        Vector2I? Inside(Vector3 position) =>
            position.X >= 0 && position.Z >= 0 && position.X < root.Size.X && position.Z < root.Size.Y
                ? new((int)position.X, (int)position.Z)
                : null;
    }

    private void AddCells(OpenRtsMap root, Vector2I cell)
    {
        var stroke = _stroke!;
        foreach (var stamp in MapTerrain.Line(_lastCell ?? cell, cell))
            if (MapTerrain.Fits(stamp, root.Size, stroke.Brush!.Size, stroke.QuarterTurns) && _cells.Add(stamp))
                stroke.Cells.Add(stamp);
        _lastCell = cell;
        _status.Text = $"Кисть · {cell.X}, {cell.Y} · отметок: {_cells.Count}";
    }

    private void CommitStroke(OpenRtsMap root)
    {
        var stroke = _stroke;
        CancelStroke();
        if (stroke is null || stroke.Cells.Count == 0) return;
        MapTerrain.CommitStroke(root, stroke, GetUndoRedo());
    }

    private void CancelStroke()
    {
        _stroke = null;
        _lastCell = null;
        _cells.Clear();
        if (_cursor is not null) _cursor.Visible = false;
    }

    private void AddMarker(OpenRtsMap root, Vector2I cell, bool start)
    {
        string id = (start ? "start-" : "object-") + Guid.NewGuid().ToString("N")[..8];
        Node3D marker = start
            ? root.IsSkirmish ? new OpenRtsMapStart { StartId = id } : throw new InvalidOperationException("Старт доступен для skirmish.")
            : new OpenRtsMapObject { ObjectId = id, TypeId = _type.Text.Trim(), Order = NextOrder(root),
                OwnerSlot = root.IsSkirmish ? "neutral" : root.FixtureSlots[0] };
        marker.Name = id;
        int size = WorldPosition.UnitsPerCell;
        var point = new WorldPosition(cell.X * size + size / 2, cell.Y * size + size / 2);
        if (marker is OpenRtsMapObject obj)
        {
            var type = _gizmos.Catalog?.Units.FirstOrDefault(candidate => candidate.Id == obj.TypeId);
            if (type is null)
            {
                marker.Free();
                throw new ArgumentException($"Неизвестный тип объекта '{obj.TypeId}'.");
            }
            if (type.Footprint is { } footprint) point = BuildingPlacement.Snap(point, footprint, size);
        }
        marker.Position = new(point.X / (float)size, 0, point.Y / (float)size);
        var undo = GetUndoRedo();
        undo.CreateAction(start ? "Add map start" : "Add map object", customContext: root);
        undo.AddDoMethod(root, Node.MethodName.AddChild, marker, true);
        undo.AddDoMethod(marker, Node.MethodName.SetOwner, root);
        undo.AddUndoMethod(root, Node.MethodName.RemoveChild, marker);
        undo.AddDoReference(marker);
        undo.CommitAction();
        var selection = EditorInterface.Singleton.GetSelection();
        selection.Clear();
        selection.AddNode(marker);
        EditorInterface.Singleton.EditNode(marker);

        static int NextOrder(OpenRtsMap map)
        {
            int order = -1;
            foreach (var node in map.GetChildren())
                order = Math.Max(order, node switch { OpenRtsMapObject obj => obj.Order, OpenRtsMapGroup group => group.Order, _ => -1 });
            return checked(order + 1);
        }
    }

    private void Publish(bool play)
    {
        var root = OpenMap ?? throw new InvalidOperationException("Откройте карту OpenRtsMap.");
        if (!SceneMapBundle.ResourcePath(root.SceneFilePath, ".tscn"))
            throw new InvalidOperationException("Сохраните сцену в проекте.");
        if (root.TerrainData is { } terrain && SceneMapBundle.ResourcePath(terrain.ResourcePath, ".tres") &&
            ResourceSaver.Save(terrain) != Error.Ok)
            throw new IOException($"Не удалось сохранить {terrain.ResourcePath}.");
        if (EditorInterface.Singleton.SaveScene() != Error.Ok)
            throw new IOException($"Не удалось сохранить {root.SceneFilePath}.");
        string path = Build(root);
        _status.Text = $"Собрана {path}";
        if (!play) return;
        StopPlaytest();
        _playtest = OS.CreateProcess(OS.GetExecutablePath(),
            ["--path", ProjectSettings.GlobalizePath("res://"), "res://Main.tscn", "--", "--map=" + path]);
        if (_playtest < 0) throw new IOException("Не удалось запустить тестовый матч.");
    }

    private static string Build(OpenRtsMap root)
    {
        if (!SceneMapBundle.ResourcePath(root.CompiledPath, ".ortmap.json"))
            throw new ArgumentException("CompiledPath должен быть путём res:// с расширением .ortmap.json.");
        var dependencies = SceneMapFiles.SceneDependencies(root.SceneFilePath);
        var manifest = Sandbox3DMap.LoadManifest(root.ContentManifest);
        var game = Sandbox3DMap.BuildGame(manifest);
        var compiled = MapCompiler.Compile(MapSceneExtractor.Extract(root), game.Catalog);
        string output = root.CompiledPath[..^".ortmap.json".Length] + SceneMapBundle.Suffix;
        var authored = Sandbox3DMap.LoadInputs(game, manifest, compiled, output, root, withBot: false);
        var scenario = new BaseMatchScenario(compiled.Map.Catalog, authored: authored)
            { Visibility = OpenWarfareRTS.Core.Visibility.FogMode.Visible };
        using (scenario.PrepareAuthored().CreateWorld()) { }
        string absolute = ProjectSettings.GlobalizePath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        SceneMapFiles.PublishBundle(root, absolute, compiled, dependencies, default);
        GD.Print("OPENRTS_MAP_BUILD:" + JsonSerializer.Serialize(new { Path = output, Mod = root.ContentManifest, Format = "bundle" }));
        return output;
    }

    private async Task BuildFromCommandLine(string scene)
    {
        try
        {
            if (!SceneMapBundle.ResourcePath(scene, ".tscn") || !ResourceLoader.Exists(scene, "PackedScene"))
                throw new ArgumentException("Укажите res:// путь к сцене карты.");
            for (int frame = 0; frame < 300 && EditorInterface.Singleton.GetEditedSceneRoot()?.SceneFilePath != scene; frame++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (OpenMap is not { } root || root.SceneFilePath != scene)
                throw new IOException($"Не удалось открыть карту {scene}.");
            if (OS.GetCmdlineUserArgs().Contains("--verify-authoring")) VerifyAuthoring(root);
            Build(root);
            GetTree().Quit();
        }
        catch (Exception error) { ShowError(error); GetTree().Quit(1); }
    }

    private void VerifyAuthoring(OpenRtsMap root)
    {
        var catalog = Sandbox3DMap.BuildGame(Sandbox3DMap.LoadManifest(root.ContentManifest)).Catalog;
        var originalResource = root.TerrainData ?? throw new InvalidDataException("Для проверки нужен внешний ресурс рельефа.");
        var original = MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog);
        VerifySurface(root, original.Map);
        if (original.Map.Id is "stone-gates" or "river-bend")
        {
            GD.Print("OPENRTS_MAP3D_AUTHORING:PASS");
            return;
        }
        if (original.Map.Grid.SurfaceRiseAt(original.Map.Grid.Index(new(11, 10))).X != 256 ||
            !original.Map.Grid.IsCliff(original.Map.Grid.Index(new(21, 12))))
            throw new InvalidDataException("Рампа или обрыв не попали в игровую проекцию.");

        _stroke = new OpenRtsTerrainStroke
        {
            StrokeId = "verify-visual", Brush = new OpenRtsTerrainBrush { Terrain = [""], Visual = ["test-soil"] },
            Cells = new() { new(2, 2) }
        };
        CommitStroke(root);
        var painted = MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog);
        if (painted.GameplayFingerprint != original.GameplayFingerprint || painted.DataFingerprint == original.DataFingerprint)
            throw new InvalidDataException("Визуальная кисть изменила игровую проекцию или не попала в сборку.");
        string copy = $"res://artifacts/maps/terrain-check-{Guid.NewGuid():N}.tres";
        string absolute = ProjectSettings.GlobalizePath(copy);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        var undo = GetUndoRedo().GetHistoryUndoRedo(GetUndoRedo().GetObjectHistoryId(root));
        try
        {
            if (ResourceSaver.Save(originalResource, copy) != Error.Ok)
                throw new IOException("Не удалось сохранить проверочную копию рельефа.");
            root.TerrainData = ResourceLoader.Load<OpenRtsTerrainData>(copy, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            if (MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog).DataFingerprint != painted.DataFingerprint)
                throw new InvalidDataException("Сохранённый мазок изменился после повторного открытия.");
        }
        finally
        {
            root.TerrainData = originalResource;
            undo.Undo();
            File.Delete(absolute);
        }
        if (MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog).DataFingerprint != original.DataFingerprint)
            throw new InvalidDataException("Undo не восстановил исходный рельеф.");

        var cliff = new OpenRtsTerrainStroke
        {
            StrokeId = "verify-geometry", Brush = new OpenRtsTerrainBrush
            {
                Terrain = ["mountains"], Visual = [""], Surface = new() { new(512, 0, 0) }
            },
            Cells = new() { new(2, 2) }
        };
        var raised = MapCompiler.Compile(MapSceneExtractor.Extract(root, cliff), catalog);
        if (!raised.Map.Grid.IsCliff(raised.Map.Grid.Index(new(2, 2))) || raised.GameplayFingerprint == original.GameplayFingerprint)
            throw new InvalidDataException("Кисть рельефа не изменила игровую проекцию.");

        var ramp = ResourceLoader.Load<OpenRtsTerrainBrush>("res://content/terrain/brushes/ramp.tres");
        var rotated = new OpenRtsTerrainStroke { StrokeId = "verify-rotation", Brush = ramp, QuarterTurns = 1,
            Cells = new() { new(2, 2) } };
        var rotatedSurface = MapTerrain.Compose(root, rotated).Surface!;
        if (rotatedSurface[5 * root.Size.X + 2] != new MapSurfaceCell(896, 0, 256))
            throw new InvalidDataException("Поворот кисти не повернул форму рампы и направление уклона.");

        AddMarker(root, new(3, 3), start: true);
        var marker = root.GetChildren().OfType<OpenRtsMapStart>().Last();
        bool savedMarker = marker.Owner == root && MapSceneExtractor.Extract(root).Slots.Count == original.Source.Slots.Count + 1;
        undo.Undo();
        if (!savedMarker || MapSceneExtractor.Extract(root).Slots.Count != original.Source.Slots.Count)
            throw new InvalidDataException("Стартовый маркер не принадлежит сцене или Undo не удалил его.");
        GD.Print("OPENRTS_MAP3D_AUTHORING:PASS");
    }

    private static void VerifySurface(OpenRtsMap root, GameMap map)
    {
        var ground = new MeshInstance3D();
        try
        {
            var clearings = new TerrainClearings();
            var surface = Sandbox3DMap.CreateTerrain(map, root, ground, out var grass, out _, clearings);
            if (root is not Sandbox3DMapRoot { SurfaceStyle: { RockyCliffs: true } profile } scene ||
                surface.Mesh.SurfaceGetMaterial(0) is not ShaderMaterial material)
                throw new InvalidDataException("Профиль карты не назначил материал.");
            var sun = scene.Sun ?? ground.GetChildren().OfType<DirectionalLight3D>().SingleOrDefault()
                ?? throw new InvalidDataException("Нет солнца для профиля карты.");
            if (scene.Climate == null || sun.Owner != null ||
                sun.GetChildren().OfType<WorldEnvironment>().SingleOrDefault()?.Environment == null ||
                (grass != null) != (scene.Vegetation != null))
                throw new InvalidDataException("Проверьте климат, освещение и растительность карты.");
            if (map.Id == "stone-gates") VerifyClimate(scene, sun);
            bool foothills = map.Id is "stone-gates" or "river-bend" || root.SceneFilePath.EndsWith("/RidgeFoothills.tscn", StringComparison.Ordinal);
            bool hasCover = material.GetShaderParameter("cover_density").AsSingle() > 0;
            if (hasCover != foothills || material.GetShaderParameter("cover_pattern").AsGodotObject() is not Texture2D ||
                hasCover && material.GetShaderParameter("ground_cover").AsGodotObject() is not Texture2D)
                throw new InvalidDataException("Проверьте профиль карты, текстуры выветривания и травяного покрова.");
            var grid = map.WaterBridgeFloor ?? map.Grid;
            var horizon = scene.Occlusion > 0 ? new TerrainHorizon(grid) : null;
            if (material.GetShaderParameter("rock_heights").AsGodotObject() is not ImageTexture heights ||
                heights.GetWidth() != (horizon?.Width ?? grid.Width) || heights.GetHeight() != (horizon?.Height ?? grid.Height) ||
                material.GetShaderParameter("terrain_occlusion").AsVector2().X != scene.Occlusion ||
                material.GetShaderParameter("rock_contact").AsGodotObject() is not ImageTexture contact ||
                contact.GetWidth() is <= 0 or > 2048 || contact.GetHeight() is <= 0 or > 2048 ||
                Math.Abs(contact.GetWidth() * map.Grid.Height - contact.GetHeight() * map.Grid.Width) >= Math.Max(map.Grid.Width, map.Grid.Height))
                throw new InvalidDataException("Проверьте карты высот и контактного затемнения скал.");
            var batches = ground.GetChildren().OfType<MultiMeshInstance3D>()
                .Where(node => node.Name.ToString().StartsWith("Scree_", StringComparison.Ordinal)).ToArray();
            int chips = batches.Sum(node => node.Multimesh.InstanceCount);
            if (chips == 0 || batches.Length >= chips || batches.Any(node => node.Owner != null))
                throw new InvalidDataException("Осыпь должна собираться временными группами MultiMesh.");

            var timer = System.Diagnostics.Stopwatch.StartNew();
            var roads = scene.Roads?.Bake(grid);
            timer.Stop();
            if (roads != null)
            {
                VerifyRoads(map, material, roads);
                GD.Print($"OPENRTS_ROADS: bake_ms={timer.Elapsed.TotalMilliseconds:F2}");
            }
            else if (map.Id == "stone-gates") throw new InvalidDataException("Нет дорожной сети Stone Gates.");
            VerifyScree(map, profile, chips, roads);
            VerifyBeds(grid, profile);
            if (material.GetShaderParameter("has_regions").AsBool() != scene.HasMoisture)
                throw new InvalidDataException("Проверьте включение природных областей в материале карты.");
            if (map.Id == "stone-gates")
            {
                VerifyValley(map);
                VerifyBackdrop(grid, ground, surface, material, grass);
                VerifyHorizon(grid, profile, scene, sun, horizon, heights, grass);
                VerifyNature(scene, map, profile, sun, ground, material, grass, roads, clearings);
            }
            else if (map.Id == "river-bend")
            {
                if (roads == null || map.WaterBridgeFloor == null || !material.GetShaderParameter("has_water").AsBool())
                    throw new InvalidDataException("Проверьте дороги, воду и проходы под мостами.");
                VerifyBackdrop(grid, ground, surface, material, grass);
            }
            else VerifyPass(surface, grid);

            float sky = surface.Mesh.GetAabb().End.Y + 1;
            int peaks = 0;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    int cell = grid.Index(new(x, y));
                    var point = surface.PickRay(new(x + .5f, sky, y + .5f), Vector3.Down, out float depth, out var hit);
                    if (grid.IsCliff(cell))
                    {
                        if (point != null || !float.IsFinite(depth))
                            throw new InvalidDataException($"Обрыв ({x}, {y}) пропустил луч.");
                        if (hit.Y > grid.SurfaceAt(cell).Elevation / (float)WorldPosition.UnitsPerCell + .02f) peaks++;
                    }
                    else
                    {
                        int px = x * grid.CellSize + grid.CellSize / 2, py = y * grid.CellSize + grid.CellSize / 2;
                        if (point != new WorldPosition(px, py, grid.SurfaceElevationAt(cell, px, py)))
                            throw new InvalidDataException($"Камни перекрыли центр клетки ({x}, {y}).");
                        // Check the shoulders as well as the centre at diagonal joints and overhangs.
                        for (int j = -1; j <= 1; j += 2)
                            for (int i = -1; i <= 1; i += 2)
                            {
                                int u = px + i * grid.CellSize / 4, v = py + j * grid.CellSize / 4;
                                var origin = new Vector3(x + .5f + i * .25f, sky, y + .5f + j * .25f);
                                var groundHit = surface.PickRay(origin, Vector3.Down, out _, out _);
                                if (groundHit != new WorldPosition(u, v, grid.SurfaceElevationAt(cell, u, v)))
                                    throw new InvalidDataException($"Скала закрыла поверхность у края клетки ({x}, {y}) в ({u}, {v}).");
                            }
                    }
                }
            if (peaks == 0) throw new InvalidDataException("Выступы над гребнем не попали в геометрию выбора.");
            GD.Print($"OPENRTS_RIDGE: peaks={peaks} chips={chips} batches={batches.Length}");
        }
        finally { ground.Free(); }
    }

    private static void VerifyClimate(Sandbox3DMapRoot scene, DirectionalLight3D sun)
    {
        var temperate = scene.Climate!;
        var dry = GD.Load<ClimateProfile>("res://content/terrain/climates/arid-ridge.tres");
        var probe = new Sandbox3DMapRoot { Climate = temperate };
        try
        {
            if (probe.SurfaceStyle != scene.SurfaceStyle || probe.Vegetation != scene.Vegetation ||
                !probe.HasMoisture || probe.Moisture != scene.Moisture || probe.MoistureSeed != scene.MoistureSeed ||
                probe.Erosion != scene.Erosion || probe.Occlusion != scene.Occlusion)
                throw new InvalidDataException("Новая карта не наследует настройки предгорья.");
            var copy = probe.CreateLight(probe);
            if (copy == null || copy == sun || copy.Transform != sun.Transform ||
                copy.GetChildren().OfType<WorldEnvironment>().Single().Environment ==
                sun.GetChildren().OfType<WorldEnvironment>().Single().Environment)
                throw new InvalidDataException("Освещение должно принадлежать отдельному экземпляру карты.");

            probe.Climate = dry;
            if (probe.SurfaceStyle == scene.SurfaceStyle || probe.Vegetation != null ||
                probe.Moisture >= scene.Moisture || probe.Erosion != 0 || probe.Occlusion != 0)
                throw new InvalidDataException("Смена климата не обновила настройки карты.");
            probe.Appearance = temperate.Appearance;
            probe.Nature = temperate.Nature;
            probe.Regions = new TerrainRegions { BaseMoisture = .75f, Seed = 19 };
            if (probe.SurfaceStyle != scene.SurfaceStyle || probe.Vegetation != scene.Vegetation ||
                probe.Moisture != .75f || probe.MoistureSeed != 19 || dry.Nature != null)
                throw new InvalidDataException("Локальная настройка карты изменила профиль.");
            probe.Climate = temperate;
            probe.DisableNature = probe.DisableMoisture = true;
            probe.ErosionStrength = probe.TerrainOcclusion = 0;
            if (probe.Vegetation != null || probe.HasMoisture || probe.Erosion != 0 || probe.Occlusion != 0 ||
                scene.Vegetation == null || !scene.HasMoisture || scene.Erosion == 0 || scene.Occlusion == 0)
                throw new InvalidDataException("Отключение слоёв затронуло другую карту.");
            probe.DisableNature = probe.DisableMoisture = false;
            probe.Appearance = null;
            probe.Nature = null;
            probe.Regions.BaseMoisture = probe.Regions.Seed = -1;
            probe.ErosionStrength = probe.TerrainOcclusion = -1;
            if (probe.SurfaceStyle != temperate.Appearance || probe.Vegetation != temperate.Nature ||
                !probe.HasMoisture || probe.Moisture != temperate.BaseMoisture || probe.MoistureSeed != temperate.MoistureSeed ||
                probe.Erosion != temperate.ErosionStrength || probe.Occlusion != temperate.TerrainOcclusion)
                throw new InvalidDataException("После сброса локальных настроек карта не вернулась к климату.");
            GD.Print("OPENRTS_CLIMATE:PASS");
        }
        finally { probe.Free(); }
    }

    private static void VerifyBackdrop(NavigationGrid grid, Node ground, TerrainSurface surface,
        ShaderMaterial terrain, ShaderMaterial? grass)
    {
        var rim = ground.GetNodeOrNull<MeshInstance3D>("TerrainBackdrop");
        float width = terrain.GetShaderParameter("backdrop_width").AsSingle();
        if (rim?.Mesh is not ArrayMesh mesh || rim.Owner != null || mesh.SurfaceGetMaterial(0) != terrain ||
            width <= 0 || grass == null || grass.GetShaderParameter("backdrop_width").AsSingle() != width ||
            !rim.GetChildren().OfType<MultiMeshInstance3D>().Any(m => m.Multimesh.InstanceCount > 0))
            throw new InvalidDataException("Проверьте окружение карты и материалы растительности.");

        // A projecting rock bed can intersect the perimeter anywhere. Only
        // the underlying fan and ground triangles meet the backdrop mesh.
        var edge = new HashSet<Vector3>();
        for (int i = 0; i < surface.Mesh.GetSurfaceCount(); i++)
        {
            using var arrays = surface.Mesh.SurfaceGetArrays(i);
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var colors = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
            for (int j = 0; j < vertices.Length; j++)
            {
                var p = vertices[j];
                if (colors[j].A > 0 && (p.X == 0 || p.X == grid.Width || p.Z == 0 || p.Z == grid.Height))
                    edge.Add(p);
            }
        }
        if (edge.Count == 0) throw new InvalidDataException("Нет границы рельефа.");
        var triangles = mesh.GetFaces();
        for (int i = 0; i < triangles.Length; i += 3)
        {
            var a = triangles[i];
            var b = triangles[i + 1];
            var c = triangles[i + 2];
            var min = a.Min(b).Min(c);
            var max = a.Max(b).Max(c);
            if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite() ||
                min.X < grid.Width && max.X > 0 && min.Z < grid.Height && max.Z > 0)
                throw new InvalidDataException($"Окружение перекрывает карту около {a}.");
        }
        // GetFaces rounds coordinates. Compare the original vertices on both meshes.
        using var rimArrays = mesh.SurfaceGetArrays(0);
        edge.ExceptWith(rimArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array());
        if (edge.Count > 0) throw new InvalidDataException($"Разрыв на границе карты около {edge.First()}.");
        surface.PickRay(new(-.5f, mesh.GetAabb().End.Y + 1, grid.Height * .5f), Vector3.Down, out float depth, out _);
        if (float.IsFinite(depth)) throw new InvalidDataException("Декоративный склон попал в геометрию выбора.");
        GD.Print($"OPENRTS_BACKDROP: width={width} triangles={triangles.Length / 3} batches={rim.GetChildCount()}");
    }

    private static void VerifyRoads(GameMap map, ShaderMaterial terrain, RoadMask roads)
    {
        if (!terrain.GetShaderParameter("has_roads").AsBool() ||
            terrain.GetShaderParameter("road_mask").AsGodotObject() is not ImageTexture mask ||
            mask.GetWidth() is <= 0 or > 2048 || mask.GetHeight() is <= 0 or > 2048)
            throw new InvalidDataException("Не назначена маска дорог.");
        if (map.Id != "stone-gates") return;
        var grid = map.Grid;
        // Single pass at the mine and on the hillside, two passes in the canyon.
        CheckRuts(new(5.65f, 9.1f), Vector2.Right, 1);
        CheckRuts(new(14.6f, 19.1f), Vector2.Down, 1);
        CheckRuts(new(52, 25.5f), Vector2.Down, 2);

        void CheckRuts(Vector2 center, Vector2 across, int pairs)
        {
            // The six-wheel chassis has a 1.18 axle track over 1.553 total width.
            float gauge = ActorDimensions.For("supply-truck").Cells * (1.18f / 1.553f);
            float step = grid.Width / (float)mask.GetWidth();
            var centers = new List<float>();
            int limit = Mathf.CeilToInt(1.25f / step);
            for (int i = -limit; i <= limit; i++)
            {
                if (roads.Sample(center + across * (i * step)).Rut <= 90) continue;
                int first = i;
                while (i <= limit && roads.Sample(center + across * (i * step)).Rut > 90) i++;
                if ((i - first) * step > .25f)
                    throw new InvalidDataException($"Слишком широкий след шины в {center}.");
                centers.Add((first + i - 1) * .5f * step);
            }
            if (centers.Count != pairs * 2)
                throw new InvalidDataException($"Ожидалось пар колей в {center}: {pairs}, найдено следов: {centers.Count}.");
            for (int i = 0; i < centers.Count; i += 2)
                if (Math.Abs(centers[i + 1] - centers[i] - gauge) > step)
                    throw new InvalidDataException($"Колея в {center} не совпадает с шириной шасси грузовика.");
        }
        foreach (float x in new[] { 5.5f, 90.5f })
        foreach (float y in new[] { 8f, 48f })
        {
            bool haul = false;
            for (int i = -16; i <= 16; i++)
                haul |= roads.Sample(new(x + i / 16f, y)).Haul > 120;
            if (!haul) throw new InvalidDataException($"Нет следов грузового транспорта у шахты ({x}, {y}).");
        }
        // Follow the painted surface at quarter-cell resolution, including the ramp bends.
        const int steps = 4;
        int width = grid.Width * steps, height = grid.Height * steps;
        var visited = new bool[width * height];
        var queue = new Queue<Vector2I>();
        Vector2I At(WorldPosition pos) => new(pos.X * steps / grid.CellSize, pos.Y * steps / grid.CellSize);
        queue.Enqueue(At(map.StartPosition("west")));
        while (queue.TryDequeue(out var p))
        {
            if ((uint)p.X >= width || (uint)p.Y >= height || visited[p.Y * width + p.X] ||
                grid.IsCliff(grid.Index(new(p.X / steps, p.Y / steps)))) continue;
            var mark = roads.Sample(((Vector2)p + Vector2.One * .5f) / steps);
            if (mark.Lane < 100 && mark.Yard < 128) continue;
            visited[p.Y * width + p.X] = true;
            queue.Enqueue(p + Vector2I.Left); queue.Enqueue(p + Vector2I.Right);
            queue.Enqueue(p + Vector2I.Up); queue.Enqueue(p + Vector2I.Down);
        }
        foreach (var site in map.ObjectPositions.Concat(map.Slots.Select(map.StartPosition)))
        {
            var p = At(site);
            var mark = roads.Sample((Vector2)p / steps);
            if (!visited[p.Y * width + p.X] || mark.Yard < 200 || mark.Rut != 0 || mark.Haul != 0)
                throw new InvalidDataException($"Проверьте подъезд и площадку в {site}.");
        }
    }

    private static TerrainErosion? VerifyErosion(GameMap map, int seed, float strength, ShaderMaterial terrain)
    {
        if (terrain.GetShaderParameter("has_erosion").AsBool() != (strength > 0))
            throw new InvalidDataException("Проверьте включение микрорельефа в материале карты.");
        if (strength <= 0) return null;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var mask = new TerrainErosion(map, seed, strength);
        timer.Stop();
        if (terrain.GetShaderParameter("erosion_mask").AsGodotObject() is not ImageTexture texture ||
            texture.GetWidth() > 2048 || texture.GetHeight() > 2048 ||
            texture.GetWidth() * texture.GetHeight() * 4 != mask.Pixels.Length ||
            !mask.Pixels.SequenceEqual(new TerrainErosion(map, seed, strength).Pixels))
            throw new InvalidDataException("Размер или повторяемость маски эрозии нарушены.");
        var counts = new int[4];
        for (int i = 0; i < mask.Pixels.Length; i++)
            if (mask.Pixels[i] > 64 * strength) counts[i % 4]++;
        if (counts.Contains(0)) throw new InvalidDataException("В маске эрозии Stone Gates пустой слой.");
        foreach (var pos in map.ObjectPositions.Concat(map.Slots.Select(map.StartPosition)))
            if (mask.Sample(new Vector2(pos.X, pos.Y) / map.Grid.CellSize) != default)
                throw new InvalidDataException($"Следы эрозии под объектом или стартом в {pos}.");
        GD.Print($"OPENRTS_EROSION: pixels={string.Join(',', counts)} bake_ms={timer.Elapsed.TotalMilliseconds:F2}");
        return mask;
    }

    private static TerrainMoisture VerifyRegions(Sandbox3DMapRoot scene, NavigationGrid grid, DirectionalLight3D sun,
        TerrainErosion? erosion, ShaderMaterial terrain)
    {
        var source = scene.Regions ?? throw new InvalidDataException("Нет природных областей Stone Gates.");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        TerrainMoisture Bake(TerrainRegions areas) => TerrainRegions.Bake(grid, erosion, sun, scene.Moisture, scene.MoistureSeed, areas);
        var map = Bake(source);
        timer.Stop();
        if (terrain.GetShaderParameter("nature_map").AsGodotObject() is not ImageTexture texture ||
            texture.GetWidth() is <= 0 or > 1024 || texture.GetHeight() is <= 0 or > 1024 ||
            texture.GetWidth() * texture.GetHeight() * 4 != map.Pixels.Length ||
            !map.Pixels.SequenceEqual(Bake(source).Pixels))
            throw new InvalidDataException("Размер или повторяемость карты влажности нарушены.");
        if (map.Sample(new(18, 30)).R < map.Sample(new(37, 42)).R + .35f ||
            map.Sample(new(27, 16)).G < .8f || map.Sample(new(11, 46)).B < .8f || map.Sample(new(48, 25)).A < .8f)
            throw new InvalidDataException("Проверьте луга, нагорья, каменистые склоны, опушки и наносы Stone Gates.");
        using var edit = (TerrainRegions)source.Duplicate(true);
        edit.WetMeadows.Clear();
        var changed = Bake(edit);
        if (changed.Sample(new(18, 30)).R >= map.Sample(new(18, 30)).R ||
            changed.Sample(new(37, 42)) != map.Sample(new(37, 42)))
            throw new InvalidDataException("Изменение лугов должно действовать локально.");
        GD.Print($"OPENRTS_REGIONS: {texture.GetWidth()}x{texture.GetHeight()} bake_ms={timer.Elapsed.TotalMilliseconds:F2}");
        return map;
    }

    private static void VerifyNature(Sandbox3DMapRoot scene, GameMap map, TerrainAppearance style,
        DirectionalLight3D sun, Node ground, ShaderMaterial terrain, ShaderMaterial? grass, RoadMask? roads, TerrainClearings clearings)
    {
        if (scene.Vegetation is not { } recipe || grass is null || grass == recipe.GrassMaterial ||
            grass.GetShaderParameter("map_size").AsVector2() != terrain.GetShaderParameter("map_size").AsVector2())
            throw new InvalidDataException("Проверьте материал травы и размер карты для тумана войны.");

        var rim = ground.GetNode<MeshInstance3D>("TerrainBackdrop");
        using var rimData = rim.Mesh.SurfaceGetArrays(0);
        var litter = rimData[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        if (!litter.Any(v => v.X > .5f) || !litter.Any(v => v.Y > .5f))
            throw new InvalidDataException("В рощах за краем Stone Gates не хватает листвы или хвои.");
        var plants = rim.GetChildren().OfType<MultiMeshInstance3D>().Select(m => m.Name.ToString().Split('_')[0]).ToHashSet();
        if (!plants.IsSupersetOf(["Grass", "FineGrass", "Herbs", "DryStems"]))
            throw new InvalidDataException("За границей Stone Gates отсутствуют луговые растения.");

        var grid = map.Grid;
        var erosion = VerifyErosion(map, style.RockSeed, scene.Erosion, terrain);
        var regions = VerifyRegions(scene, grid, sun, erosion, terrain);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var layout = recipe.Scatter(map, style, scene.NatureExclusions, scene.Groves, roads, erosion, regions);
        timer.Stop();
        // The headless renderer returns identity for every MultiMesh transform.
        var repeat = recipe.Scatter(map, style, scene.NatureExclusions, scene.Groves, roads, erosion, regions);
        var counts = new Dictionary<TerrainNature.Kind, int>();
        foreach (var (key, items) in layout)
        {
            var node = ground.GetNode<MultiMeshInstance3D>($"{key.Kind}_{key.Chunk.X}_{key.Chunk.Y}");
            var batch = node.Multimesh;
            bool plant = TerrainNature.IsPlant(key.Kind);
            if (!repeat.TryGetValue(key, out var copy) || !items.SequenceEqual(copy))
                throw new InvalidDataException($"Размещение {node.Name} изменилось при повторной сборке.");
            if (node.Owner != null || batch.InstanceCount != items.Count || batch.UseCustomData != plant ||
                batch.Mesh.SurfaceGetMaterial(0) != (plant ? grass : terrain))
                throw new InvalidDataException($"Неверная группа декораций {node.Name} ({batch.InstanceCount} из {items.Count}).");
            counts[key.Kind] = counts.GetValueOrDefault(key.Kind) + items.Count;
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i].Transform;
                int u = Mathf.RoundToInt(t.Origin.X * WorldPosition.UnitsPerCell);
                int v = Mathf.RoundToInt(t.Origin.Z * WorldPosition.UnitsPerCell);
                int x = u / grid.CellSize, y = v / grid.CellSize;
                int cell = grid.Index(new(x, y));
                var rise = grid.SurfaceRiseAt(cell);
                bool verge = TerrainNature.IsRoadside(key.Kind);
                if (plant && !verge && !recipe.Meadow.Contains(map.VisualAt(x, y)) ||
                    key.Kind == TerrainNature.Kind.Shrub && new Vector2(rise.X, rise.Y).Length() > .12f * grid.CellSize)
                    throw new InvalidDataException($"Растение {node.Name} вне допустимого участка в ({x}, {y}).");
                var point = new Vector2(t.Origin.X, t.Origin.Z) * WorldPosition.UnitsPerCell / grid.CellSize;
                if (TerrainNature.IsTree(key.Kind))
                {
                    if (!scene.Groves.Any(area => area.Abs().HasPoint(point)) ||
                        !t.Basis.Y.Normalized().IsEqualApprox(Vector3.Up) ||
                        new Vector2(rise.X, rise.Y).Length() > .12f * grid.CellSize ||
                        node.CastShadow != GeometryInstance3D.ShadowCastingSetting.On ||
                        roads?.Occupied(t.Origin, wide: true) == true)
                        throw new InvalidDataException($"Проверьте границы рощи и наклон дерева {node.Name} в ({x}, {y}).");
                }
                bool misplaced = verge ? roads == null || !TerrainNature.FitsVerge(roads, point)
                    : roads?.Occupied(t.Origin) == true || map.VisualAt(x, y) is "path" or "worn";
                if (!t.IsFinite() || grid.IsCliff(cell) || misplaced || map.TerrainAt(x, y) == "water" ||
                    Math.Abs(grid.SurfaceElevationAt(cell, u, v) - t.Origin.Y * WorldPosition.UnitsPerCell) > 2)
                    throw new InvalidDataException($"Неверное размещение {node.Name} в ({x}, {y}).");
            }
        }
        foreach (var kind in Enum.GetValues<TerrainNature.Kind>())
            if (counts.GetValueOrDefault(kind) == 0) throw new InvalidDataException($"Нет декораций {kind}.");
        float AverageMoisture(TerrainNature.Kind kind) => layout.Where(pair => pair.Key.Kind == kind)
            .SelectMany(pair => pair.Value).Average(item => regions.Sample(
                new Vector2(item.Transform.Origin.X, item.Transform.Origin.Z) * WorldPosition.UnitsPerCell / grid.CellSize).R);
        float flowers = AverageMoisture(TerrainNature.Kind.Herbs), straw = AverageMoisture(TerrainNature.Kind.DryStems);
        if (flowers < straw + .15f)
            throw new InvalidDataException("Разнотравье и сухие стебли не следуют карте влажности.");
        GD.Print($"OPENRTS_MOISTURE: herbs={flowers:F2} dry_stems={straw:F2}");
        var noGroves = recipe.Scatter(map, style, scene.NatureExclusions, [], roads, erosion, regions);
        if (noGroves.Keys.Any(key => TerrainNature.IsForest(key.Kind)) ||
            layout.Any(pair => !TerrainNature.IsForest(pair.Key.Kind) &&
                (!noGroves.TryGetValue(pair.Key, out var other) || !pair.Value.SequenceEqual(other))))
            throw new InvalidDataException("Удаление рощ изменило размещение других декораций.");
        using var bare = (TerrainNature)recipe.Duplicate();
        bare.GrassDensity = bare.DryStemDensity = bare.HerbDensity = bare.ShrubDensity = bare.TreeDensity = 0;
        var stones = bare.Scatter(map, style, scene.NatureExclusions, scene.Groves, roads, erosion, regions);
        if (stones.Keys.Any(k => TerrainNature.IsPlant(k.Kind)) ||
            layout.Any(pair => !TerrainNature.IsPlant(pair.Key.Kind) &&
                (!stones.TryGetValue(pair.Key, out var other) || !pair.Value.SequenceEqual(other))))
            throw new InvalidDataException("Отключение растительности изменило размещение камней.");
        var area = new Rect2I(0, 0, 16, 16);
        var cleared = recipe.Scatter(map, style, [.. scene.NatureExclusions, area], scene.Groves, roads, erosion, regions);
        // A seam from an adjacent chunk may end earlier at the new boundary.
        if (cleared.Count >= layout.Count || cleared.Values.SelectMany(items => items).Any(item =>
                area.HasPoint(new((int)item.Transform.Origin.X, (int)item.Transform.Origin.Z))) ||
            layout.Any(pair => (pair.Key.Chunk.X > 1 || pair.Key.Chunk.Y > 1) &&
                (!cleared.TryGetValue(pair.Key, out var other) || !pair.Value.SequenceEqual(other))))
            throw new InvalidDataException("Исключение изменило декорации за границами участка.");
        if (terrain.GetShaderParameter("forest_floor").AsGodotObject() is not ImageTexture)
            throw new InvalidDataException("Нет маски лесной подстилки.");
        var barracks = map.Catalog.Units.First(u => u.Id == "match-barracks");
        foreach (var kind in new[] { TerrainNature.Kind.Pine, TerrainNature.Kind.Oak, TerrainNature.Kind.Log, TerrainNature.Kind.Stump })
        {
            var (key, items) = layout.First(pair => pair.Key.Kind == kind);
            var mesh = ground.GetNode<MultiMeshInstance3D>($"{kind}_{key.Chunk.X}_{key.Chunk.Y}").Multimesh;
            var point = items[0].Transform.Origin * WorldPosition.UnitsPerCell;
            // Two adjacent buildings, sharing a boundary through the decoration.
            int x = Mathf.RoundToInt(point.X), y = Mathf.RoundToInt(point.Z);
            var west = new WorldPosition(x - barracks.Footprint!.HalfWidth, y);
            var east = new WorldPosition(x + barracks.WithRotation(1).Footprint!.HalfWidth, y);
            clearings.Include(barracks, west, 0);
            clearings.Include(barracks, east, 1);
            clearings.Apply();
            if (mesh.VisibleInstanceCount < 0 || mesh.VisibleInstanceCount >= items.Count)
                throw new InvalidDataException($"Застройка не скрыла {kind}.");
            clearings.Include(barracks, east, 1);
            clearings.Apply();
            if (mesh.VisibleInstanceCount >= items.Count)
                throw new InvalidDataException($"{kind} появился под соседним зданием.");
            clearings.Apply();
            if (mesh.VisibleInstanceCount != items.Count)
                throw new InvalidDataException($"После освобождения участка не восстановлен {kind}.");
            // A loading apron can extend past the last occupied cell.
            var origin = items[0].Transform.Origin;
            var apron = new Rect2(origin.X - 5, origin.Z - 1, 5.2f, 2);
            clearings.Include(barracks, west with { X = west.X - 3 * WorldPosition.UnitsPerCell }, 0, apron);
            clearings.Apply();
            if (mesh.VisibleInstanceCount >= items.Count)
                throw new InvalidDataException($"Декорация {kind} пересекает выступающую часть здания.");
            clearings.Apply();
        }
        GD.Print("OPENRTS_NATURE: " + string.Join(" ", counts.Select(pair => $"{pair.Key}={pair.Value}")) +
            $" batches={layout.Count} scatter_ms={timer.Elapsed.TotalMilliseconds:F2}");
    }

    private static void VerifyScree(GameMap map, TerrainAppearance profile, int chips, RoadMask? roads)
    {
        var grid = map.Grid;
        var rocks = new TerrainRocks(grid, profile);
        var scatter = rocks.BuildScree(map, roads);
        var repeat = rocks.BuildScree(map, roads);
        float size = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        float min = size, max = 0;
        foreach (var (chunk, instances) in scatter)
        {
            if (!repeat.TryGetValue(chunk, out var other) || !instances.SequenceEqual(other))
                throw new InvalidDataException("Положение обломков изменилось при повторной сборке.");
            chips -= instances.Count;
            foreach (var instance in instances)
            {
                var p = instance.Origin / size;
                int x = (int)p.X, y = (int)p.Z;
                int cell = grid.Index(new(x, y));
                var rise = grid.SurfaceRiseAt(cell);
                var slope = new Vector2(rise.X, rise.Y) / grid.CellSize;
                float height = grid.SurfaceAt(cell).Elevation / (float)grid.CellSize + slope.Dot(new(p.X - x - .5f, p.Z - y - .5f));
                if (!profile.Scree.Contains(map.VisualAt(x, y)) || grid.IsCliff(cell) || roads?.Occupied(instance.Origin) == true ||
                    slope.LengthSquared() > .25f * .25f || Math.Abs(height - p.Y) > .0001f)
                    throw new InvalidDataException($"Обломок вне поверхности осыпи в ({x}, {y}).");
                float radius = instance.Basis.X.Length();
                min = Math.Min(min, radius);
                max = Math.Max(max, radius);
            }
        }
        if (chips != 0 || min <= 0 || max < 4 * min)
            throw new InvalidDataException("Проверьте число и разброс размеров обломков в осыпи.");
    }

    private static void VerifyHorizon(NavigationGrid grid, TerrainAppearance profile, Sandbox3DMapRoot scene,
        DirectionalLight3D sun, TerrainHorizon? horizon, ImageTexture texture, ShaderMaterial? grass)
    {
        if (horizon == null || grass == null ||
            grass.GetShaderParameter("rock_heights").AsGodotObject() != texture ||
            grass.GetShaderParameter("terrain_occlusion").AsVector2().X != scene.Occlusion)
            throw new InvalidDataException("Проверьте общую карту затенения склонов и растительности Stone Gates.");
        var rocks = new TerrainRocks(grid, profile, horizon: horizon);
        int recesses = 0;
        for (int i = 0; i < grid.CellCount; i++)
            if (grid.IsCliff(i))
                rocks.BuildCliff(i % grid.Width, i / grid.Width, (_, _, _, color) =>
                {
                    if (color.A == 0 && color.G < .6f) recesses++;
                });
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var shade = horizon.Bake(sun.Transform.Basis.Z);
        timer.Stop();
        if (!shade.AsSpan().SequenceEqual(horizon.Bake(sun.Transform.Basis.Z, parallel: false)))
            throw new InvalidDataException("Параллельное затенение отличается от последовательного.");
        var noon = horizon.Bake(Vector3.Up);
        int open = 0, sheltered = 0, cast = 0;
        for (int i = 0; i < shade.Length; i++)
        {
            var value = shade[i];
            if (!value.IsFinite() || value.X is < 0 or > 1 || value.Y is < 0 or > 1 ||
                noon[i].X != value.X || noon[i].Y != 0)
                throw new InvalidDataException("Рассеянная тень должна быть независима от направления солнца.");
            if (value.X < .01f) open++;
            if (value.X > .3f) sheltered++;
            if (value.Y > .4f) cast++;
        }
        if (open == 0 || sheltered == 0 || cast == 0 || recesses == 0)
            throw new InvalidDataException("Проверьте затенение равнин, каньона и скальных пластов.");
        GD.Print($"OPENRTS_HORIZON: open={open} sheltered={sheltered} cast={cast} recesses={recesses} rays_ms={timer.Elapsed.TotalMilliseconds:F2}");
    }

    private static void VerifyBeds(NavigationGrid grid, TerrainAppearance profile)
    {
        // Interior edges cancel in opposite directions, including at a join
        // emitted by separate cells. A changed profile on one side leaves a seam.
        var rocks = new TerrainRocks(grid, profile);
        using var intact = new TerrainAppearance { RockSeed = profile.RockSeed };
        var reference = new TerrainRocks(grid, intact);
        var edges = new Dictionary<(Vector3, Vector3), int>();
        int connections = 0, faces = 0, intactFaces = 0;
        bool spansCells = false;
        for (int i = 0; i < grid.CellCount; i++)
        {
            if (!grid.IsCliff(i)) continue;
            var cell = new Vector2I(i % grid.Width, i / grid.Width);
            connections += rocks.BuildBeds(cell, Face);
            reference.BuildBeds(cell, CountIntact);
            spansCells |= edges.Count > 0;
        }
        if (!spansCells) throw new InvalidDataException("Скальные пласты не продолжаются между клетками.");
        if (edges.Count != 0)
            throw new InvalidDataException($"В скальных пластах осталось незамкнутых рёбер {edges.Count}. Первый стык {edges.First().Key}.");
        // A lightly weathered short ridge can have no fissures for some seeds.
        if (profile.Weathering >= .5f && faces <= intactFaces)
            throw new InvalidDataException("Выветривание не сформировало трещин в скальных пластах.");
        GD.Print($"OPENRTS_BEDS: spans={connections / 2} faces={faces} intact={intactFaces}");

        void CountIntact(Vector3 a, Vector3 b, Vector3 c, Color tint)
        {
            if (a != b && b != c && c != a) intactFaces++;
        }

        void Face(Vector3 a, Vector3 b, Vector3 c, Color tint)
        {
            if (a == b || b == c || c == a) return;
            faces++;
            Edge(a, b);
            Edge(b, c);
            Edge(c, a);
        }

        void Edge(Vector3 a, Vector3 b)
        {
            if (edges.TryGetValue((b, a), out int count))
            {
                if (count == 1) edges.Remove((b, a));
                else edges[(b, a)] = count - 1;
            }
            else edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
        }
    }

    private static void VerifyPass(TerrainSurface surface, NavigationGrid grid)
    {
        foreach (float z in new[] { 8.5f, 15.5f })
        {
            var point = surface.PickRay(new(14.5f, .5f, z), Vector3.Right, out float depth, out var hit);
            if (point != null || !Mathf.IsEqualApprox(depth, .25f) || !Mathf.IsEqualApprox(hit.X, 15))
                throw new InvalidDataException("У стыка рампы и плато луч прошёл через стенку.");
        }

        var navigator = new GridNavigator(grid);
        for (int row = 10; row <= 13; row++)
        {
            int entry = grid.Index(new(10, row)), exit = grid.Index(new(15, row));
            navigator.Prepare([exit]);
            if (!navigator.TryDistance(exit, entry, out int steps) || steps != 5)
                throw new InvalidDataException($"Нет прямого проезда по рампе в строке {row}.");
        }
    }

    private static void VerifyValley(GameMap map)
    {
        var grid = map.Grid;
        int start = grid.CellAt(map.StartPosition("west")), end = grid.CellAt(map.StartPosition("east"));
        var navigator = new GridNavigator(grid);
        navigator.Prepare([start, end]);
        // A shortest route between bases must cross the floor of the central canyon.
        if (!navigator.TryDistance(start, end, out int shortest) || shortest < 0 ||
            !Enumerable.Range(22, 7).Any(y =>
            {
                int cell = grid.Index(new(grid.Width / 2, y));
                return navigator.TryDistance(start, cell, out int west) && west >= 0 &&
                    navigator.TryDistance(end, cell, out int east) && east >= 0 && west + east == shortest;
            }))
            throw new InvalidDataException("Кратчайший путь между базами должен идти по дну каньона.");
        int size = grid.CellSize, reachable = 0;
        for (int i = 0; i < grid.CellCount; i++)
        {
            if (grid.IsCliff(i)) continue;
            if (!navigator.TryDistance(start, i, out int steps) || steps < 0)
                throw new InvalidDataException($"Недоступная площадка в клетке {i}.");
            reachable++;
            int x = i % grid.Width, y = i / grid.Width;
            if (x + 1 < grid.Width) CheckEdge(i, i + 1, (x + 1) * size, y * size, 0, size);
            if (y + 1 < grid.Height) CheckEdge(i, i + grid.Width, x * size, (y + 1) * size, size, 0);
        }
        GD.Print($"OPENRTS_STONE_GATES: reachable={reachable} cliffs={grid.CellCount - reachable} shortest={shortest}");

        void CheckEdge(int a, int b, int x, int y, int dx, int dy)
        {
            if (grid.IsCliff(b)) return;
            if (grid.SurfaceElevationAt(a, x, y) != grid.SurfaceElevationAt(b, x, y) ||
                grid.SurfaceElevationAt(a, x + dx, y + dy) != grid.SurfaceElevationAt(b, x + dx, y + dy))
                throw new InvalidDataException($"Разрыв высоты между проезжими клетками {a} и {b}.");
        }
    }

    private void StopPlaytest()
    {
        if (_playtest > 0 && OS.IsProcessRunning(_playtest)) OS.Kill(_playtest);
        _playtest = -1;
    }

    private void ShowError(Exception error)
    {
        _status.Text = error.Message;
        GD.PushError(error.ToString());
    }
}
#endif
