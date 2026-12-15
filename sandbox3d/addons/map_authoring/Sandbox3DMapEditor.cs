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
        var catalog = Sandbox3DMap.LoadManifest(root.ContentManifest).LoadUnits();
        var map = MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog).Map;
        ClearPreview();
        _preview = new MeshInstance3D { Name = "TerrainPreview", Visible = root.DrawCompiledTerrain };
        _surface = Sandbox3DMap.CreateTerrain(map, root, _preview, out _);
        _preview.Mesh = _surface.Mesh;
        _gizmos.Catalog = catalog;
        _grid = map.Grid;
        root.AddChild(_preview, @internal: Node.InternalMode.Back);
        foreach (var node in root.FindChildren("*", "Node3D").OfType<Node3D>())
            if (node is OpenRtsMapObject or OpenRtsMapGroup or OpenRtsMapStart) node.UpdateGizmos();
        _status.Text = $"{map.Id} · {map.Grid.Width} × {map.Grid.Height}";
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
        var compiled = MapCompiler.Compile(MapSceneExtractor.Extract(root), manifest.LoadUnits());
        using (Sandbox3DMap.Prepare(compiled.Map, manifest).CreateWorld()) { }
        string output = root.CompiledPath[..^".ortmap.json".Length] + SceneMapBundle.Suffix;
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
        var catalog = Sandbox3DMap.LoadManifest(root.ContentManifest).LoadUnits();
        var originalResource = root.TerrainData ?? throw new InvalidDataException("Для проверки нужен внешний ресурс рельефа.");
        var original = MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog);
        VerifySurface(root, original.Map);
        if (original.Map.Id == "stone-gates")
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
            var surface = Sandbox3DMap.CreateTerrain(map, root, ground, out var grass);
            if (root is not Sandbox3DMapRoot { Appearance: { RockyCliffs: true } profile } ||
                surface.Mesh.SurfaceGetMaterial(0) is not ShaderMaterial material)
                throw new InvalidDataException("Профиль карты не назначил материал.");
            bool foothills = map.Id == "stone-gates" || root.SceneFilePath.EndsWith("/RidgeFoothills.tscn", StringComparison.Ordinal);
            bool hasCover = material.GetShaderParameter("cover_density").AsSingle() > 0;
            if (hasCover != foothills || material.GetShaderParameter("cover_pattern").AsGodotObject() is not Texture2D ||
                hasCover && material.GetShaderParameter("ground_cover").AsGodotObject() is not Texture2D)
                throw new InvalidDataException("Проверьте профиль карты, текстуры выветривания и травяного покрова.");
            if (material.GetShaderParameter("rock_heights").AsGodotObject() is not ImageTexture heights ||
                heights.GetWidth() != map.Grid.Width || heights.GetHeight() != map.Grid.Height ||
                material.GetShaderParameter("rock_contact").AsGodotObject() is not ImageTexture contact ||
                contact.GetWidth() is <= 0 or > 2048 || contact.GetHeight() is <= 0 or > 2048 ||
                contact.GetWidth() * map.Grid.Height != contact.GetHeight() * map.Grid.Width)
                throw new InvalidDataException("Проверьте карты высот и контактного затемнения скал.");
            var batches = ground.GetChildren().OfType<MultiMeshInstance3D>()
                .Where(node => node.Name.ToString().StartsWith("Scree_", StringComparison.Ordinal)).ToArray();
            int chips = batches.Sum(node => node.Multimesh.InstanceCount);
            if (chips == 0 || batches.Length >= chips || batches.Any(node => node.Owner != null))
                throw new InvalidDataException("Осыпь должна собираться временными группами MultiMesh.");

            var grid = map.Grid;
            VerifyScree(map, profile, chips);
            VerifyBeds(grid, profile);
            if (map.Id == "stone-gates")
            {
                VerifyValley(map);
                VerifyNature((Sandbox3DMapRoot)root, map, profile, ground, material, grass);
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

    private static void VerifyNature(Sandbox3DMapRoot scene, GameMap map, TerrainAppearance style,
        Node ground, ShaderMaterial terrain, ShaderMaterial? grass)
    {
        if (scene.Nature is not { } recipe || grass is null || grass == recipe.GrassMaterial ||
            grass.GetShaderParameter("map_size").AsVector2() != terrain.GetShaderParameter("map_size").AsVector2())
            throw new InvalidDataException("Проверьте материал травы и размер карты для тумана войны.");

        var grid = map.Grid;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var layout = recipe.Scatter(map, style, scene.NatureExclusions);
        timer.Stop();
        // The headless renderer returns identity for every MultiMesh transform.
        var repeat = recipe.Scatter(map, style, scene.NatureExclusions);
        var counts = new Dictionary<TerrainNature.Kind, int>();
        foreach (var (key, items) in layout)
        {
            var node = ground.GetNode<MultiMeshInstance3D>($"{key.Kind}_{key.Chunk.X}_{key.Chunk.Y}");
            var batch = node.Multimesh;
            bool blades = key.Kind == TerrainNature.Kind.Grass;
            if (!repeat.TryGetValue(key, out var copy) || !items.SequenceEqual(copy) ||
                node.Owner != null || batch.InstanceCount != items.Count || batch.UseCustomData != blades ||
                batch.Mesh.SurfaceGetMaterial(0) != (blades ? grass : terrain))
                throw new InvalidDataException($"Неверная группа декораций {node.Name}.");
            counts[key.Kind] = counts.GetValueOrDefault(key.Kind) + items.Count;
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i].Transform;
                int u = Mathf.RoundToInt(t.Origin.X * WorldPosition.UnitsPerCell);
                int v = Mathf.RoundToInt(t.Origin.Z * WorldPosition.UnitsPerCell);
                int x = u / grid.CellSize, y = v / grid.CellSize;
                int cell = grid.Index(new(x, y));
                if (!t.IsFinite() || grid.IsCliff(cell) ||
                    map.VisualAt(x, y) is "path" or "worn" || map.TerrainAt(x, y) == "water" ||
                    Math.Abs(grid.SurfaceElevationAt(cell, u, v) - t.Origin.Y * WorldPosition.UnitsPerCell) > 2)
                    throw new InvalidDataException($"Неверное размещение {node.Name} в ({x}, {y}).");
            }
        }
        foreach (var kind in Enum.GetValues<TerrainNature.Kind>())
            if (counts.GetValueOrDefault(kind) == 0) throw new InvalidDataException($"Нет декораций {kind}.");
        var area = new Rect2I(0, 0, 16, 16);
        var cleared = recipe.Scatter(map, style, [.. scene.NatureExclusions, area]);
        // A seam from an adjacent chunk may end earlier at the new boundary.
        if (cleared.Count >= layout.Count || cleared.Values.SelectMany(items => items).Any(item =>
                area.HasPoint(new((int)item.Transform.Origin.X, (int)item.Transform.Origin.Z))) ||
            layout.Any(pair => (pair.Key.Chunk.X > 1 || pair.Key.Chunk.Y > 1) &&
                (!cleared.TryGetValue(pair.Key, out var other) || !pair.Value.SequenceEqual(other))))
            throw new InvalidDataException("Исключение изменило декорации за границами участка.");
        GD.Print($"OPENRTS_NATURE: grass={counts[TerrainNature.Kind.Grass]} stones={counts[TerrainNature.Kind.Stone]} " +
            $"slabs={counts[TerrainNature.Kind.Outcrop]} batches={layout.Count} scatter_ms={timer.Elapsed.TotalMilliseconds:F2}");
    }

    private static void VerifyScree(GameMap map, TerrainAppearance profile, int chips)
    {
        var grid = map.Grid;
        var rocks = new TerrainRocks(grid, profile);
        var scatter = rocks.BuildScree(map);
        var repeat = rocks.BuildScree(map);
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
                if (!profile.Scree.Contains(map.VisualAt(x, y)) || grid.IsCliff(cell) ||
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
