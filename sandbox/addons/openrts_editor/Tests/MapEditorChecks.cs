#if TOOLS
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Authoring;

internal static class MapEditorChecks
{
    private static bool _running;
    internal static async Task Run(OpenRtsEditorPlugin plugin)
    {
        if (_running) return;
        _running = true;
        var tree = plugin.GetTree(); int checks = 0;
        void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); checks++; }
        try
        {
            var editor = EditorInterface.Singleton;
            editor.OpenSceneFromPath("res://content/labs/maps/AuthoringMap.tscn");
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            OpenRtsMap? root = null;
            for (int i = 0; i < 120 && root is null; i++)
            {
                root = editor.GetEditedSceneRoot() as OpenRtsMap;
                if (root is null) await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            if (root is null) throw new InvalidOperationException("Sample did not load as a tool OpenRtsMap.");
            await CheckMap2D(plugin, tree, Check, "InitialPropertiesMap2D", isometric: false);
            await CheckDecorationMap(plugin, tree, Check);
            await CheckIsometricForest(plugin, tree, Check);
            await CheckIsometricMountains(plugin, tree, Check);
            await CheckIsometricHighway(plugin, tree, Check);
            editor.OpenSceneFromPath("res://content/labs/maps/AuthoringMap.tscn");
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            root = editor.GetEditedSceneRoot() as OpenRtsMap
                ?? throw new InvalidOperationException("The 3D sample did not reopen after the 2D check.");
            plugin.ShowDock(); Check(plugin.DockAttached, "Editor dock was not attached.");
            root.CompiledPath = "res://artifacts/maps/editor-check.ortmap.json";
            var original = MapSceneExtractor.Extract(root).Write();
            MapTerrainEditorChecks.Run(plugin, root, Check);
            var undo = plugin.GetUndoRedo().GetHistoryUndoRedo(plugin.GetUndoRedo().GetObjectHistoryId(root));
            editor.GetSelection().Clear();
            var obj = new OpenRtsMapObject { TypeId = "rifleman" };
            plugin.AddMarker(obj);
            Check(obj.GetParent() == root && obj.Owner == root && obj.ObjectId.Length != 0, "Add marker ownership/ID failed.");
            string id = obj.ObjectId;
            undo.Undo(); Check(obj.GetParent() is null, "Add undo failed.");
            undo.Redo(); Check(obj.ObjectId == id && obj.GetParent() == root, "Add redo changed identity.");
            var manager = plugin.GetUndoRedo();
            manager.CreateAction("Inspector position check", customContext: root);
            manager.AddDoProperty(obj, Node3D.PropertyName.Position, new Vector3(7.25f, 0, 8.5f));
            manager.AddUndoProperty(obj, Node3D.PropertyName.Position, obj.Position); manager.CommitAction();
            Check(MapSceneExtractor.Extract(root).Objects.Single(o => o.Id == id).Position == new OpenWarfareRTS.Core.WorldPosition(7424, 8704), "Inspector position was not extracted exactly.");
            undo.Undo();
            editor.GetSelection().Clear(); editor.GetSelection().AddNode(obj);
            plugin.DuplicateSelected();
            Check(MapSceneExtractor.Extract(root).Objects.Count == 5, "Duplicate action failed.");
            undo.Undo(); Check(MapSceneExtractor.Extract(root).Objects.Count == 4, "Duplicate undo failed.");
            undo.Undo(); Check(MapSceneExtractor.Extract(root).Write() == original, "Add undo did not restore original data.");

            var group = root.GetNode<OpenRtsMapGroup>("Patrol");
            editor.GetSelection().Clear(); editor.GetSelection().AddNode(group);
            plugin.DuplicateSelected();
            Check(MapSceneExtractor.Extract(root).Objects.Count == 6, "Prefab duplication lost descendants/IDs.");
            using (var packed = new PackedScene())
            {
                Check(packed.Pack(root) == Error.Ok, "Duplicated prefab scene could not be packed.");
                var copy = packed.Instantiate<OpenRtsMap>();
                Check(MapSceneExtractor.Extract(copy).Write() == MapSceneExtractor.Extract(root).Write(), "Duplicated prefab IDs/children were not saved.");
                copy.Free();
            }
            undo.Undo(); Check(MapSceneExtractor.Extract(root).Write() == original, "Prefab duplicate undo changed source.");

            var invalid = new OpenRtsMapObject(); root.AddChild(invalid); invalid.Owner = root;
            plugin.RepairIdentities();
            Check(invalid.ObjectId.Length > 0 && MapSceneExtractor.Extract(root).Objects.Count == 4, "Repair failed.");
            string repaired = invalid.ObjectId;
            undo.Undo(); Check(invalid.ObjectId == "", "Repair undo failed.");
            undo.Redo(); Check(invalid.ObjectId == repaired, "Repair redo generated another ID.");
            root.RemoveChild(invalid); invalid.Free();

            string saved = "res://artifacts/maps/editor-saved.tscn";
            Directory.CreateDirectory(Path.GetDirectoryName(ProjectSettings.GlobalizePath(saved))!);
            editor.SaveSceneAs(saved);
            var reopened = GD.Load<PackedScene>(saved).Instantiate<OpenRtsMap>();
            Check(MapSceneExtractor.Extract(reopened).Write() == original, "Saved scene lost marker data or prefab ownership.");
            reopened.Free();

            var verifiedBundle = await plugin.BuildAsync(bundle: true, verify: true, selectedStarts: ["west"],
                selectedStartSet: MapScenario.InfantryStartSet);
            Check(verifiedBundle?.Verification is { Tick: 8, EntityCount: 6 }, "3D bundle verification failed: " + plugin.Status);
            string bundlePath = ProjectSettings.GlobalizePath(root.CompiledPath).Replace(".ortmap.json", SceneMapBundle.Suffix, StringComparison.Ordinal);
            Check(plugin.Status.StartsWith("Compiled ", StringComparison.Ordinal) && File.Exists(bundlePath), "Bundle build failed: " + plugin.Status);
            string published = File.ReadAllText(bundlePath);
            var bundle = SceneMapBundle.Read(new(bundlePath, published));
            SceneMapFiles.CheckSceneMapDependencies(bundle);
            Check(bundle.Scene == saved && bundle.LoadMap(bundlePath, file => new(file, File.ReadAllText(file)), OpenRtsEditorPlugin.LoadCatalog(root)).Map.Id == root.MapId,
                "Bundle does not pair the saved scene and its map.");
            var staleBuild = plugin.BuildAsync(bundle: true, saveScene: false);
            root.GetNode<OpenRtsMapGroup>("Patrol").Position += Vector3.Right;
            await staleBuild;
            root.GetNode<OpenRtsMapGroup>("Patrol").Position -= Vector3.Right;
            Check(File.ReadAllText(bundlePath) == published, "A stale authoring edit replaced the bundle pointer.");

            string path = ProjectSettings.GlobalizePath(root.CompiledPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "previous-file");
            var pending = plugin.BuildAsync(); root.MapId += "-changed";
            await pending;
            Check(File.ReadAllText(path) == "previous-file", "Stale job replaced the current artifact.");
            root.MapId = "scene-authoring-sample";
            pending = plugin.BuildAsync(); plugin.Invalidate("Test cancellation"); await pending;
            Check(File.ReadAllText(path) == "previous-file", "Cancelled job replaced the current artifact.");
            await plugin.BuildAsync();
            Check(plugin.Status.StartsWith("Compiled", StringComparison.Ordinal), "Editor compile failed: " + plugin.Status);
            var compiled = MapCompiler.Read(new(path, File.ReadAllText(path)), OpenRtsEditorPlugin.LoadCatalog(root));
            Check(compiled.Source.Objects.Count == 3, "Editor output did not contain three types.");
            await plugin.BuildAsync(sourceOnly: true);
            Check(File.Exists(path.Replace(".ortmap.json", ".mapsource.json", StringComparison.Ordinal)), "Source extraction did not write a document.");
            await MapTerrainEditorChecks.Build(plugin, root, Check);
            string good = File.ReadAllText(path); root.GetNode<OpenRtsMapGroup>("Patrol").GetNode<OpenRtsMapObject>("Tank").TypeId = "missing";
            await plugin.BuildAsync();
            Check(File.ReadAllText(path) == good && plugin.Status.StartsWith("Failed", StringComparison.Ordinal), "Failed compile overwrote artifact.");
            plugin.SelectErrorSource();
            Check(editor.GetSelection().GetSelectedNodes().Single() == root.GetNode("Patrol/Tank"), "Diagnostic did not select its source marker.");
            root.GetNode<OpenRtsMapGroup>("Patrol").GetNode<OpenRtsMapObject>("Tank").TypeId = "tank";
            string editedScenePath = root.SceneFilePath;
            await CheckMap2D(plugin, tree, Check, "InitialPropertiesMapIsometric", isometric: true);
            await CheckReliefMap(plugin, tree, Check);
            editor.OpenSceneFromPath(editedScenePath);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(editor.GetEditedSceneRoot() == root, "The 3D sample was not restored for the cancellation check.");
            var playedBundle = await plugin.BuildAsync(play: true, selectedStarts: ["west"], selectedStartSet: MapScenario.InfantryStartSet);
            var bundleChild = plugin.Playtest!;
            Check(playedBundle is not null && playedBundle.Path.EndsWith(SceneMapBundle.Suffix, StringComparison.Ordinal),
                "3D playtest did not launch its bundle: " + plugin.Status);
            await WaitForPlaytest(tree, bundleChild);
            Check(bundleChild.State.Ready, "3D bundle did not start: " + bundleChild.Diagnostics);
            pending = plugin.BuildAsync();
            editor.SetPluginEnabled("openrts_editor", false);
            await pending;
            Check(await bundleChild.Completion.WaitAsync(TimeSpan.FromSeconds(10)) == 0 && !bundleChild.State.Forced,
                "Disabling the plugin did not stop its playtest cleanly: " + bundleChild.Diagnostics);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(!editor.IsPluginEnabled("openrts_editor") && File.ReadAllText(path) == good, "Plugin disable did not cancel its pending job.");
            editor.SetPluginEnabled("openrts_editor", true);
            Check(editor.IsPluginEnabled("openrts_editor"), "Plugin could not be enabled again.");
            // Do not save the edited example; all check outputs live in ignored artifacts/.
            GD.Print($"OPENRTS_MAP_EDITOR_CHECKS:{checks} passed"); tree.Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); tree.Quit(1); }
    }

    private static async Task CheckDecorationMap(OpenRtsEditorPlugin plugin, SceneTree tree, Action<bool, string> check)
    {
        const string scenePath = "res://content/labs/maps/TerrainDecorationMap.tscn";
        var editor = EditorInterface.Singleton;
        editor.OpenSceneFromPath(scenePath);
        for (int i = 0; i < 120 && editor.GetEditedSceneRoot()?.SceneFilePath != scenePath; i++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (editor.GetEditedSceneRoot() is not OpenRtsMap2D map || map.SceneFilePath != scenePath)
            throw new InvalidOperationException("The decoration sample did not open in Godot.");
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var catalog = OpenRtsEditorPlugin.LoadCatalog(map);
        var manual = new GridCell(11, 4);
        var cell = new Vector2I(manual.X, manual.Y);
        var exclusion = new GridCell(3, 3);
        plugin.RefreshPreview2D(map);
        var layout = plugin.Preview2D!.DecorationLayout.ToArray();
        check(layout.Length > 2 && layout.Single(item => item.Cell == manual).Variant == "cliff" &&
            layout.All(item => item.Cell != exclusion), "Preview did not apply the manual stamp and exclusion.");

        var automatic = layout.First(item => item.Cell != manual).Cell;
        var painted = new Vector2I(automatic.X, automatic.Y);
        var layer = map.Terrain!;
        var before = layer.GetCellAtlasCoords(painted);
        var undoManager = plugin.GetUndoRedo();
        var undo = undoManager.GetHistoryUndoRedo(undoManager.GetObjectHistoryId(map));
        undoManager.CreateAction("Paint sample terrain", customContext: map);
        undoManager.AddDoMethod(layer, TileMapLayer.MethodName.SetCell, painted, 0, Vector2I.Zero, 0);
        undoManager.AddUndoMethod(layer, TileMapLayer.MethodName.SetCell, painted, 0, before, 0);
        undoManager.CommitAction();
        plugin._Process(0.16);
        check(plugin.Preview2D?.DecorationLayout is { Count: > 0 } current &&
            current.All(item => item.Cell != automatic), "Painting the native Terrain did not refresh the decoration preview.");
        undo.Undo();

        map.DecorationSeed = -1;
        plugin.RefreshPreview2D(map);
        check(plugin.Preview2D!.DecorationLayout.Count == 1, "Disabling automatic decoration affected the manual stamp.");
        plugin.GenerateDecorations(map);
        plugin.RefreshPreview2D(map);
        check(map.DecorationSeed == 1 && plugin.Preview2D!.DecorationLayout.Count > 1, "An existing map could not be decorated.");
        undo.Undo();
        check(map.DecorationSeed == -1, "Undo did not disable automatic decoration.");
        map.DecorationSeed = 41;
        plugin.SetDecorationStamp(map, cell, "cliff", 1.4, 3);
        plugin._Process(0.16);
        check(plugin.Preview2D!.DecorationLayout.Single(item => item.Cell == manual) == new MapDecoration(manual, "cliff", 1.4, 3),
            "The preview lost the manual scale or angle.");
        undo.Undo();
        plugin.SetDecorationStamp(map, cell, null);
        plugin._Process(0.16);
        check(plugin.Preview2D!.DecorationLayout.All(item => item.Cell != manual), "Removing a stamp did not expose its original grass.");
        undo.Undo();
        plugin.RefreshPreview2D(map);
        check(plugin.Preview2D!.DecorationLayout.SequenceEqual(layout), "Undo did not restore the exact decoration layout.");
        undo.Redo();
        check(map.DecorationStamps.Count == 1, "Redo did not clear the stamp.");
        undo.Undo();

        using var packed = new PackedScene();
        check(packed.Pack(map) == Error.Ok, "The decoration map could not be packed.");
        var reopened = packed.Instantiate<OpenRtsMap2D>();
        try
        {
            check(reopened.DecorationSeed == map.DecorationSeed && reopened.DecorationStamps.OrderBy(item => item.Key.X)
                .SequenceEqual(map.DecorationStamps.OrderBy(item => item.Key.X)), "Save/reopen lost decoration authoring data.");
        }
        finally { reopened.Free(); }

        var verified = await plugin.BuildAsync(verify: true);
        check(verified?.Verification is { Tick: 8, EntityCount: 2 }, "Decorated game launch failed: " + plugin.Status);
        string path = ProjectSettings.GlobalizePath(map.CompiledPath);
        var compiled = MapCompiler.Read(new(path, File.ReadAllText(path)), catalog);
        check(compiled.Map.Decorations.SequenceEqual(layout) && compiled.Map.TerrainAt(manual.X, manual.Y) == "mountains",
            "The verified game did not receive the exact preview layout and stamped terrain.");
        GD.Print($"OPENRTS_DECORATION_EDITOR:{layout.Length} decorations, data={compiled.DataFingerprint}");
    }

    private static async Task CheckIsometricForest(OpenRtsEditorPlugin plugin, SceneTree tree, Action<bool, string> check)
    {
        const string scenePath = "res://content/labs/maps/IsometricForest.tscn";
        var editor = EditorInterface.Singleton;
        editor.OpenSceneFromPath(scenePath);
        for (int i = 0; i < 120 && editor.GetEditedSceneRoot()?.SceneFilePath != scenePath; i++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (editor.GetEditedSceneRoot() is not OpenRtsMap2D map || map.SceneFilePath != scenePath)
            throw new InvalidOperationException("The isometric forest sample did not open.");
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

        var catalog = OpenRtsEditorPlugin.LoadCatalog(map);
        var flat = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
        plugin.RefreshPreview2D(map);
        var layout = plugin.Preview2D!.DecorationLayout.ToArray();
        check(map.Terrain!.TileSet.TileShape == TileSet.TileShapeEnum.Isometric && map.DecorationStamps.Count == 0 &&
            layout.Select(item => item.Variant).Distinct().Count() == 3 &&
            layout.Select(item => item.Direction).Distinct().Count() == TerrainDecoration.DirectionCount &&
            layout.Any(item => item.Scale > 1.15) && layout.All(item => item.Scale <= TerrainDecoration.MaximumTreeScale) &&
            layout.All(item => flat.Map.TerrainAt(item.Cell.X, item.Cell.Y) == "forest"),
            "The isometric preview did not place all three trees from forest tiles.");
        var verified = await plugin.BuildAsync(verify: true);
        check(verified?.Verification is { Tick: 8, EntityCount: 2 }, "Isometric forest playtest failed: " + plugin.Status);
        string path = ProjectSettings.GlobalizePath(map.CompiledPath);
        var compiled = MapCompiler.Read(new(path, File.ReadAllText(path)), catalog);
        check(compiled.Map.Decorations.SequenceEqual(layout) && compiled.GameplayFingerprint == flat.GameplayFingerprint &&
            compiled.Source.Objects.Single(item => item.Id == "tank").Scale == 1.25,
            "The isometric playtest received different tree placements or terrain.");
        GD.Print($"OPENRTS_ISOMETRIC_FOREST:{layout.Length} trees, data={compiled.DataFingerprint}");
    }

    private static async Task CheckIsometricMountains(OpenRtsEditorPlugin plugin, SceneTree tree, Action<bool, string> check)
    {
        const string scenePath = "res://content/labs/maps/IsometricMountains.tscn";
        var editor = EditorInterface.Singleton;
        editor.OpenSceneFromPath(scenePath);
        for (int i = 0; i < 120 && editor.GetEditedSceneRoot()?.SceneFilePath != scenePath; i++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (editor.GetEditedSceneRoot() is not OpenRtsMap2D map || map.SceneFilePath != scenePath)
            throw new InvalidOperationException("The isometric mountain sample did not open.");
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

        var catalog = OpenRtsEditorPlugin.LoadCatalog(map);
        var flat = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
        plugin.RefreshPreview2D(map);
        var layout = plugin.Preview2D!.DecorationLayout.ToArray();
        var mountains = layout.Where(item => TerrainDecoration.IsMountainPiece(item.Variant)).ToArray();
        var occupied = new Dictionary<GridCell, MapDecoration>();
        foreach (var item in mountains)
            foreach (var offset in TerrainDecoration.Footprint(item.Variant, item.Direction))
                occupied.Add(new(item.Cell.X + offset.X, item.Cell.Y + offset.Y), item);
        check(map.Terrain!.TileSet.TileShape == TileSet.TileShapeEnum.Isometric && map.DecorationStamps.Count == 0 &&
            mountains.Select(item => item.Variant).ToHashSet().SetEquals(TerrainDecoration.Variants.Where(TerrainDecoration.IsMountainPiece)) &&
            occupied.Keys.All(cell => flat.Map.TerrainAt(cell.X, cell.Y) == "mountains") &&
            occupied.Count == flat.Source.Terrain.Cells.Count(i => flat.Source.Terrain.Palette[i] == "mountains") &&
            occupied.Any(cell => occupied.TryGetValue(new(cell.Key.X + 1, cell.Key.Y), out var next) && next != cell.Value),
            "The mountain preview did not pack all mountain models and join them across neighboring mountain tiles.");
        var anchor = new Vector2I(3, 10);
        var covered = new Vector2I(2, 11);
        plugin.SetDecorationStamp(map, anchor, "mountain-peak", direction: 2);
        plugin.RefreshPreview2D(map);
        check(plugin.Preview2D!.DecorationLayout.Single(item => item.Cell == new GridCell(anchor.X, anchor.Y)) ==
            new MapDecoration(new(anchor.X, anchor.Y), "mountain-peak", 1, 2), "The editor did not place a rotated mountain stamp.");
        plugin.SetDecorationStamp(map, covered, null);
        plugin.RefreshPreview2D(map);
        check(map.DecorationStamps.Count == 0 && plugin.Preview2D!.DecorationLayout.SequenceEqual(layout),
            "Removing a mountain through a covered cell did not restore the map preview.");
        var verified = await plugin.BuildAsync(verify: true);
        check(verified?.Verification is { Tick: 8, EntityCount: 2 }, "Isometric mountain playtest failed: " + plugin.Status);
        string path = ProjectSettings.GlobalizePath(map.CompiledPath);
        var compiled = MapCompiler.Read(new(path, File.ReadAllText(path)), catalog);
        check(compiled.Map.Decorations.SequenceEqual(layout) && compiled.GameplayFingerprint == flat.GameplayFingerprint,
            "The isometric mountain playtest received different mountains or gameplay terrain.");
        var artwork = plugin.Preview2D.VisualLayout!;
        var visualIds = artwork.Cells.Select(index => artwork.Palette[index]).ToArray();
        check(visualIds.SequenceEqual(compiled.Source.Visual.Cells.Select(index => compiled.Source.Visual.Palette[index])) &&
            visualIds.Contains("concrete") &&
            visualIds.Contains("grass-dry") && visualIds.Contains("grass-clover"),
            "The terrain brush preview and game differ or the new artwork is missing.");
        GD.Print($"OPENRTS_ISOMETRIC_MOUNTAINS:{mountains.Length} pieces, {occupied.Count} cells, data={compiled.DataFingerprint}");
    }

    private static async Task CheckIsometricHighway(OpenRtsEditorPlugin plugin, SceneTree tree, Action<bool, string> check)
    {
        const string scenePath = "res://content/labs/maps/IsometricHighway.tscn";
        var editor = EditorInterface.Singleton;
        editor.OpenSceneFromPath(scenePath);
        for (int i = 0; i < 120 && editor.GetEditedSceneRoot()?.SceneFilePath != scenePath; i++)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (editor.GetEditedSceneRoot() is not OpenRtsMap2D map || map.SceneFilePath != scenePath)
            throw new InvalidOperationException("The isometric highway sample did not open.");
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

        var layer = map.GetNode<TileMapLayer>("Highway");
        var wide = map.GetNode<TileMapLayer>("HighwayWide");
        check(plugin.SelectHighwayLayer(map) == layer && plugin.SelectHighwayLayer(map, wide: true) == wide &&
            map.VisualLayers.Count == 2, "A highway brush did not select its visual layer.");
        var catalog = OpenRtsEditorPlugin.LoadCatalog(map);
        var plain = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
        int seed = map.DecorationSeed;
        map.DecorationSeed = -1;
        plugin.RefreshPreview2D(map);
        var authored = plugin.Preview2D!.VisualLayout!;
        check(authored.Palette[authored.Cells[10 * map.Size.X + 13]] == "highway-wide-15-05" &&
            authored.Palette[authored.Cells[11 * map.Size.X + 20]] == "highway-wide-11-01" &&
            authored.Palette[authored.Cells[10 * map.Size.X + 23]] == "highway-14",
            "The highway preview lost the lanes or T junction while automatic decoration was disabled.");
        map.DecorationSeed = seed;
        plugin.RefreshPreview2D(map);
        var verified = await plugin.BuildAsync(verify: true);
        check(verified?.Verification is { Tick: 8, EntityCount: 2 }, "Highway playtest failed: " + plugin.Status);
        string path = ProjectSettings.GlobalizePath(map.CompiledPath);
        var compiled = MapCompiler.Read(new(path, File.ReadAllText(path)), catalog);
        var preview = plugin.Preview2D.VisualLayout!;
        check(preview.Cells.Select(index => preview.Palette[index]).SequenceEqual(
            compiled.Source.Visual.Cells.Select(index => compiled.Source.Visual.Palette[index])) &&
            compiled.GameplayFingerprint == plain.GameplayFingerprint &&
            compiled.Map.VisualAt(0, 10) == "concrete" && compiled.Map.TerrainAt(13, 10) == "road" &&
            compiled.Map.VisualAt(4, 20) == "concrete-bevel-08" && compiled.Map.VisualAt(28, 17) == "concrete" &&
            compiled.Map.VisualIds.Any(id => id.StartsWith("water-grass-", StringComparison.Ordinal)) &&
            compiled.Map.VisualIds.Any(id => id.StartsWith("water-mud-", StringComparison.Ordinal)) &&
            compiled.Map.VisualIds.Any(id => id.StartsWith("grass-swamp-", StringComparison.Ordinal)),
            "The highway playtest did not receive the exact authored road, natural terrain and preview artwork.");
        GD.Print($"OPENRTS_ISOMETRIC_HIGHWAY:{layer.GetUsedCells().Count} narrow, {wide.GetUsedCells().Count} wide, data={compiled.DataFingerprint}");
    }

    private static async Task CheckMap2D(OpenRtsEditorPlugin plugin, SceneTree tree, Action<bool, string> check,
        string sceneName, bool isometric)
    {
        using var baselineScene = GD.Load<PackedScene>("res://content/labs/maps/InitialPropertiesMap.tscn");
        var baseline = baselineScene.Instantiate<OpenRtsMap>();
        CompiledMap expected;
        try
        {
            expected = MapCompiler.Compile(MapSceneExtractor.Extract(baseline), OpenRtsEditorPlugin.LoadCatalog(baseline));
        }
        finally { baseline.Free(); }

        var editor = EditorInterface.Singleton;
        string scenePath = $"res://content/labs/maps/{sceneName}.tscn";
        editor.OpenSceneFromPath(scenePath);
        OpenRtsMap2D? map = null;
        for (int i = 0; i < 120 && map is null; i++)
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (editor.GetEditedSceneRoot() is OpenRtsMap2D opened && opened.SceneFilePath == scenePath)
                map = opened;
            else if (i == 30)
                editor.OpenSceneFromPath(scenePath);
        }
        if (map is null)
            throw new InvalidOperationException($"{sceneName} did not open in the editor. Active scene: {editor.GetEditedSceneRoot()?.SceneFilePath}.");
        editor.EditNode(map);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

        await plugin.BuildAsync(sourceOnly: true);
        string path = ProjectSettings.GlobalizePath(map.CompiledPath);
        string sourcePath = path.Replace(".ortmap.json", ".mapsource.json", StringComparison.Ordinal);
        check(plugin.Status.StartsWith("Extracted", StringComparison.Ordinal) && File.Exists(sourcePath) && File.ReadAllText(sourcePath) == expected.Source.Write(),
            "The 2D scene did not extract the same canonical source as B5: " + plugin.Status);
        await plugin.BuildAsync();
        check(plugin.Status.StartsWith("Compiled", StringComparison.Ordinal) && File.Exists(path) && File.ReadAllText(path) == expected.Write(),
            "The 2D scene did not compile to the same bytes as B5: " + plugin.Status);

        var terrain = map.Terrain!;
        var expectedShape = isometric ? TileSet.TileShapeEnum.Isometric : TileSet.TileShapeEnum.Square;
        check(terrain.TileSet.TileShape == expectedShape, $"{sceneName} uses the wrong native TileSet shape.");
        var cell = new Vector2I(2, 3);
        var road = terrain.GetCellSourceId(cell);
        var roadAtlas = terrain.GetCellAtlasCoords(cell);
        terrain.SetCell(cell, terrain.GetCellSourceId(Vector2I.Zero), terrain.GetCellAtlasCoords(Vector2I.Zero));
        var wounded = map.GetNode<OpenRtsMapObject2D>("Wounded");
        var east = map.GetNode<OpenRtsMapStart2D>("East");
        var woundedPosition = wounded.Position;
        var eastPosition = east.Position;
        wounded.Position += isometric ? new Vector2(0.25f, 0.125f) : new Vector2(0.25f, 0);
        east.Position += isometric ? new Vector2(-0.03125f, 0.015625f) : new Vector2(0, 0.03125f);
        var edited = MapSceneExtractor2D.Extract(map);
        check(edited.Terrain.Palette[edited.Terrain.Cells[3 * edited.Width + 2]] == "grass",
            "Tile painting was lost during extraction.");
        check(edited.Objects.Single(obj => obj.Id == "wounded").Position == new WorldPosition(12296, 16384) &&
            edited.Slots.Single(slot => slot.Id == "east").Position == new WorldPosition(27136, 19457),
            "The precise positions of the moved object and start were not extracted.");
        check(terrain.LocalToMap(east.Position) == new Vector2I(26, 19),
            "The moved start is not in the expected native tile.");
        terrain.SetCell(cell, road, roadAtlas);
        wounded.Position = woundedPosition;
        east.Position = eastPosition;

        using var packed = new PackedScene();
        check(packed.Pack(map) == Error.Ok, "The 2D scene could not be packed.");
        var reopened = packed.Instantiate<OpenRtsMap2D>();
        try
        {
            var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(reopened.ContentManifest)).LoadUnits();
            check(MapCompiler.Compile(MapSceneExtractor2D.Extract(reopened), catalog).Write() == expected.Write(),
                "Reopening the 2D scene changed compiled data.");
        }
        finally { reopened.Free(); }

        await Check2DOperations(plugin, map, expectedShape, check);
        if (isometric)
        {
            await CheckLocalPlaytest(plugin, map, tree, check);
            CheckPrefab2D(plugin, map, check);
        }

        GD.Print($"OPENRTS_MAP_2D:{sceneName}, {expected.Source.Width}x{expected.Source.Height}, {expected.Source.Slots.Count} starts, " +
            $"{expected.Source.Objects.Count} objects, gameplay={expected.GameplayFingerprint}, data={expected.DataFingerprint}");
    }

    private static void CheckPrefab2D(OpenRtsEditorPlugin plugin, OpenRtsMap2D map, Action<bool, string> check)
    {
        using var prefab = GD.Load<PackedScene>("res://content/labs/maps/AuthoringSquad2D.tscn");
        var group = prefab.Instantiate<OpenRtsMapGroup2D>(PackedScene.GenEditState.Instance);
        group.Position = map.Terrain!.MapToLocal(new(5, 10));
        group.Order = MapAuthoringIdentity.NextOrder(map);
        map.AddChild(group);
        group.Owner = map;
        map.SetEditableInstance(group, true);
        map.SetEditableInstance(group.GetNode("Section"), true);
        group.GetNode<OpenRtsMapObject2D>("Section/Rifleman").InitialHealth = 60;
        var selection = EditorInterface.Singleton.GetSelection();
        selection.Clear();
        selection.AddNode(group);
        plugin.DuplicateSelected();
        var copy = (OpenRtsMapGroup2D)selection.GetSelectedNodes().Single();
        copy.Position = map.Terrain.MapToLocal(new(8, 12));
        var undo = plugin.GetUndoRedo().GetHistoryUndoRedo(plugin.GetUndoRedo().GetObjectHistoryId(map));
        undo.Undo();
        check(copy.GetParent() is null, "A 2D prefab duplicate could not be undone.");
        undo.Redo();
        try
        {
            var source = MapSceneExtractor2D.Extract(map);
            check(copy.SceneFilePath == group.SceneFilePath && copy.InstanceId != group.InstanceId &&
                copy.GetNode("Section").SceneFilePath == group.GetNode("Section").SceneFilePath &&
                map.IsEditableInstance(copy.GetNode("Section")) &&
                source.Objects.Single(o => o.Id == "squad/section/rifle") is { InitialHealth: 60 } first &&
                source.Objects.Single(o => o.Id == copy.InstanceId + "/section/rifle") is { InitialHealth: 60 } second &&
                second.Position.X - first.Position.X == 3 * 1024 && second.Position.Y - first.Position.Y == 2 * 1024,
                "The nested prefab did not retain its override, explicit namespace and projection when duplicated.");
            plugin.SelectById(copy.InstanceId + "/section/rifle");
            check(selection.GetSelectedNodes().Single() == copy.GetNode("Section/Rifleman"), "The dock did not select a nested 2D object by ID.");
            plugin.RefreshPreview2D(map);
            var manifest = GameManifest.Load(ProjectSettings.GlobalizePath(map.ContentManifest));
            var set = StartingSet.Load(manifest.Files.Read(manifest.Settings.Match.DefaultStartSet));
            var starts = source.Slots.SelectMany(slot => set.Units.Select(unit => unit.At(slot.Position!.Value, slot.Reverse))).ToArray();
            check(plugin.Preview2D is { SpriteCount: > 0, GeometryCount: > 0 } preview &&
                preview.StartPositions.SequenceEqual(starts) && preview.Owner is null, "Native preview missed Models, geometry or the true start offsets.");
            using var packed = new PackedScene();
            check(packed.Pack(map) == Error.Ok, "The edited 2D scene could not be packed.");
            const string savedPath = "res://artifacts/maps/p1-prefab-check.tscn";
            check(ResourceSaver.Save(packed, savedPath) == Error.Ok, "The nested 2D prefab scene could not be saved.");
            using var saved = ResourceLoader.Load<PackedScene>(savedPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            var reopened = saved.Instantiate<OpenRtsMap2D>();
            try
            {
                check(MapSceneExtractor2D.Extract(reopened).Write() == source.Write(), "Duplicated instance overrides did not survive save/reopen.");
            }
            finally { reopened.Free(); }

            selection.Clear();
            var section = copy.GetNode<OpenRtsMapGroup2D>("Section");
            selection.AddNode(section);
            var start = new OpenRtsMapStart2D { Position = new(16, 8), Reverse = true };
            plugin.AddMarker2D(map, start);
            var nestedStart = MapSceneExtractor2D.Extract(map).Slots.Single(slot => slot.Id == copy.InstanceId + "/section/" + start.StartId);
            check(start.GetParent() == section && start.Owner == map && nestedStart.Reverse,
                "A start added inside an editable prefab did not use its group context.");
            undo.Undo();
        }
        finally
        {
            selection.Clear();
            undo.Undo();
            group.Free();
        }
    }

    private static async Task Check2DOperations(OpenRtsEditorPlugin plugin, OpenRtsMap2D map,
        TileSet.TileShapeEnum shape, Action<bool, string> check)
    {
        var fresh = OpenRtsEditorPlugin.NewMap2D(shape == TileSet.TileShapeEnum.Isometric);
        try
        {
            var source = MapSceneExtractor2D.Extract(fresh);
            check(fresh.Terrain!.Owner == fresh && fresh.Terrain.TileSet.TileShape == shape &&
                source.Terrain.Palette.SequenceEqual(["grass"]) && source.Slots.Count == 0 && source.Objects.Count == 0,
                "New 2D map did not have a complete, correctly projected starter terrain.");
            using var packed = new PackedScene();
            check(packed.Pack(fresh) == Error.Ok, "The 2D map template could not be packed.");
            var copy = packed.Instantiate<OpenRtsMap2D>();
            try { check(MapSceneExtractor2D.Extract(copy).Write() == source.Write(), "The template TileSet or layer was lost on save."); }
            finally { copy.Free(); }
            CheckTerrainTransitions(fresh, check);
        }
        finally { fresh.Free(); }

        string before = MapSceneExtractor2D.Extract(map).Write();
        var selection = EditorInterface.Singleton.GetSelection();
        var manager = plugin.GetUndoRedo();
        var undo = manager.GetHistoryUndoRedo(manager.GetObjectHistoryId(map));
        plugin.AddObject();
        var obj = (OpenRtsMapObject2D)selection.GetSelectedNodes().Single();
        string id = obj.ObjectId;
        check(id.Length > 0 && obj.Order > 0 && obj.OwnerSlot == "neutral" && obj.Owner == map,
            "Adding a 2D object did not assign its ID, order or ownership.");
        plugin.AddStart();
        var added = (OpenRtsMapStart2D)selection.GetSelectedNodes().Single();
        selection.AddNode(obj);
        plugin.DuplicateSelected();
        var duplicated = MapSceneExtractor2D.Extract(map);
        check(duplicated.Objects.Count == 9 && duplicated.Slots.Count == 4 &&
            duplicated.Objects.Select(item => item.Id).Distinct().Count() == 9 && duplicated.Slots.Select(slot => slot.Id).Distinct().Count() == 4,
            "Duplicating 2D markers lost their identity or order.");
        undo.Undo(); undo.Undo(); undo.Undo();
        check(MapSceneExtractor2D.Extract(map).Write() == before, "Undo did not restore the original 2D map.");
        undo.Redo(); undo.Redo();
        check(obj.ObjectId == id && obj.Owner == map && added.Owner == map, "2D marker redo changed its identity or owner.");
        int originalOrder = obj.Order;
        obj.ObjectId = ""; obj.Order = 0;
        string startId = added.StartId;
        added.StartId = "neutral";
        plugin.RepairIdentities();
        check(obj.ObjectId.Length != 0 && obj.Order != 0 && added.StartId != "neutral",
            "Repair did not fix invalid 2D marker IDs and order.");
        undo.Undo();
        check(obj.ObjectId == "" && obj.Order == 0 && added.StartId == "neutral", "Undo did not restore the 2D repair inputs.");
        obj.ObjectId = id; obj.Order = originalOrder; added.StartId = startId;
        undo.Undo(); undo.Undo();

        plugin.SelectById("patrol/tank");
        check(selection.GetSelectedNodes().Single() == map.GetNode("Tank"), "2D selection by ID failed.");
        var terrain = map.Terrain!;
        var cell = Vector2I.Zero;
        int sourceId = terrain.GetCellSourceId(cell), alternative = terrain.GetCellAlternativeTile(cell);
        var atlas = terrain.GetCellAtlasCoords(cell);
        terrain.EraseCell(cell);
        try
        {
            await plugin.BuildAsync();
            plugin.SelectErrorSource();
            check(plugin.Status.Contains("cell (0, 0)", StringComparison.Ordinal) && selection.GetSelectedNodes().Single() == terrain,
                "The 2D tile error did not identify its layer and cell.");
        }
        finally { terrain.SetCell(cell, sourceId, atlas, alternative); }
    }

    private static void CheckTerrainTransitions(OpenRtsMap2D map, Action<bool, string> check)
    {
        map.IsSkirmish = false;
        var layer = map.Terrain!;
        var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(map.ContentManifest)).LoadUnits();
        layer.SetCell(new(2, 2), 0, new(4, 2)); // Keep the gameplay road beside the visual brush.
        var original = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
        var dirt = new Godot.Collections.Array<Vector2I>();
        for (int y = 3; y <= 6; y++)
            for (int x = 0; x <= y; x++) dirt.Add(new(x, y));
        layer.SetCellsTerrainConnect(dirt, 0, 1);
        var painted = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
        check(painted.Source.Visual.Palette.Any(id => id.StartsWith("grass-mud-", StringComparison.Ordinal)) &&
            painted.Source.Visual.Palette.Contains("mud") && painted.GameplayFingerprint == original.GameplayFingerprint &&
            painted.DataFingerprint != original.DataFingerprint, "Terrain Connect did not produce visual-only transitions.");

        for (int x = 0; x < 4; x++)
        {
            layer.SetCell(new(8 + x, 3), 0, new(x, 2));
            var data = layer.GetCellTileData(new(8 + x, 3));
            check(data.GetCustomData("TerrainId").AsString() == "grass" && data.GetCustomData("VisualId").AsString() == $"grass-mud-{32 + x}",
                "The explicit diagonal tile did not keep the expected gameplay and visual IDs.");
        }

        using var packed = new PackedScene();
        check(packed.Pack(map) == Error.Ok, "Terrain transition scene could not be packed.");
        var reopened = packed.Instantiate<OpenRtsMap2D>();
        try
        {
            var art = MapCompiler.Compile(MapSceneExtractor2D.Extract(reopened), catalog);
            check(art.GameplayFingerprint == original.GameplayFingerprint &&
                Enumerable.Range(0, 4).All(x => art.Map.VisualAt(8 + x, 3) == $"grass-mud-{32 + x}") &&
                art.Map.VisualIds.All(id => GD.Load<Texture2D>($"res://resources/terrain/{id}.tres") is not null),
                "Transition orientations or sandbox textures were lost during compilation.");
        }
        finally { reopened.Free(); }

        layer.SetCell(new(8, 3), 0, new(0, 2), (int)TileSetAtlasSource.TransformFlipH);
        bool rejected = false;
        try { _ = MapSceneExtractor2D.Extract(map); }
        catch (DeclarativeContent.ContentException error) when (error.Message.Contains("required direction", StringComparison.Ordinal)) { rejected = true; }
        check(rejected, "A flipped directional visual compiled with the unflipped VisualId.");
    }

    private static async Task WaitForPlaytest(SceneTree tree, PlaytestProcess process)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (process.State is { Ready: false, ExitCode: null } && deadline.Elapsed < TimeSpan.FromSeconds(30))
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static async Task CheckLocalPlaytest(OpenRtsEditorPlugin plugin, OpenRtsMap2D map, SceneTree tree, Action<bool, string> check)
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath(map.ContentManifest));
        string path = ProjectSettings.GlobalizePath(map.CompiledPath);
        string previous = File.ReadAllText(path);
        var game = OpenWarfareRTS.Game.GameBuilder.Standard("editor").Build(manifest);
        var original = MapCompiler.Read(new(path, previous), game.Catalog);
        var west = map.GetNode<OpenRtsMapStart2D>("West");
        var candidates = Enumerable.Range(1, 5).Select(i => new OpenRtsMapStart2D
            { Name = $"Candidate{i}", StartId = $"candidate-{i}", Position = west.Position }).ToArray();
        foreach (var start in candidates) map.AddChild(start);
        const string set = MapScenario.InfantryStartSet;
        try
        {
            var validated = (await plugin.BuildAsync(verify: true, selectedStarts: ["west"], selectedStartSet: set))?.Playtest;
            check(validated is not null && validated.Slots.SequenceEqual(["west"]) && validated.StartSetPath == set,
                "Selecting one of more than four starts did not validate: " + plugin.Status);
            string good = File.ReadAllText(path);
            var published = MapCompiler.Read(new(path, good), game.Catalog);
            check(published.Source.Slots.Count == 7, "A playtest removed unused candidates from the artifact.");
            var receipt = LocalMapPlaytest.Read(validated!.Write());
            receipt.CheckMap(published);
            var prepared = receipt.Load(path, file => new(file, good), game, manifest);
            check(prepared.Placement.UnitCount == published.Source.Objects.Count + 3,
                "The launch receipt did not reproduce the selected starting set or active slots.");
            bool staleRejected = false;
            try { receipt.CheckMap(original); }
            catch (InvalidDataException) { staleRejected = true; }
            check(staleRejected, "A replaced artifact passed the local launch check.");
            bool changedSetRejected = false;
            try { (receipt with { StartSetPath = manifest.Settings.Match.DefaultStartSet }).ReadStartingSet(manifest); }
            catch (InvalidDataException) { changedSetRejected = true; }
            check(changedSetRejected, "A replaced starting set passed the local launch check.");

            var refused = await plugin.BuildAsync(verify: true, selectedStarts: ["candidate-1", "west"], selectedStartSet: set);
            plugin.SelectErrorSource();
            check(refused is null && plugin.Status.Contains("west/infantry", StringComparison.Ordinal) && File.ReadAllText(path) == good &&
                EditorInterface.Singleton.GetSelection().GetSelectedNodes().Single() == west,
                "An occupied start was accepted, replaced the last valid artifact or did not select its marker: " + plugin.Status);
            refused = await plugin.BuildAsync(verify: true, selectedStarts: [], selectedStartSet: set);
            check(refused is null && plugin.Status.StartsWith("Failed", StringComparison.Ordinal) && File.ReadAllText(path) == good,
                "An empty choice replaced the last valid artifact.");
        }
        finally { foreach (var start in candidates) { map.RemoveChild(start); start.Free(); } }
        var repeat = await plugin.BuildAsync(verify: true, selectedStarts: ["west"], selectedStartSet: set);
        check(repeat is not null && File.ReadAllText(path) == previous, "Repeating a valid match failed after the refusal.");

        var launch = await plugin.BuildAsync(play: true, selectedStarts: ["west"], selectedStartSet: set);
        check(launch is not null && plugin.Playtest is not null, "2D playtest did not launch: " + plugin.Status);
        var first = plugin.Playtest!;
        await WaitForPlaytest(tree, first);
        check(first.State.Ready && first.State.ExitCode is null, "2D playtest did not become ready: " + first.Diagnostics);
        var restart = await plugin.RestartPlaytest();
        var restarted = plugin.Playtest!;
        check(restart?.Playtest?.Write() == launch!.Playtest?.Write() && restarted.Id != first.Id &&
            await first.Completion == 0 && !first.State.Forced, "Restart did not replace the first child with the same match.");
        await WaitForPlaytest(tree, restarted);
        check(restarted.State.Ready, "Restarted playtest did not become ready: " + restarted.Diagnostics);
        plugin.StopPlaytest();
        check(await restarted.Completion.WaitAsync(TimeSpan.FromSeconds(10)) == 0 && !restarted.State.Forced,
            "Stop did not close Godot cleanly: " + restarted.Diagnostics);
        var cancelled = plugin.RestartPlaytest();
        plugin.StopPlaytest();
        check(await cancelled is null && plugin.Playtest == restarted, "Stopping a pending restart launched a new child.");

        var tile = map.Terrain!.GetCellTileData(Vector2I.Zero)!;
        var visual = tile.GetCustomData("VisualId");
        tile.SetCustomData("VisualId", "p0-missing-terrain-resource");
        try
        {
            var failed = await plugin.BuildAsync(verify: true, selectedStarts: ["west"], selectedStartSet: set);
            check(failed is null && plugin.Status.Contains("Godot map verification failed", StringComparison.Ordinal) &&
                plugin.Status.Contains("p0-missing-terrain-resource", StringComparison.Ordinal) && File.ReadAllText(path) == previous,
                "Failed Godot verification replaced a previously published compiled map: " + plugin.Status);
            check(await plugin.RestartPlaytest() is not null, "Restart from stopped state did not launch.");
            var badChild = plugin.Playtest!;
            check(await badChild.Completion.WaitAsync(TimeSpan.FromSeconds(30)) != 0 && !badChild.State.Ready &&
                badChild.Diagnostics.Contains("p0-missing-terrain-resource", StringComparison.Ordinal),
                "A failed child did not expose its exit code and missing asset: " + badChild.Diagnostics);
        }
        finally { tile.SetCustomData("VisualId", visual); File.WriteAllText(path, previous); }
    }

    private static async Task CheckReliefMap(OpenRtsEditorPlugin plugin, SceneTree tree, Action<bool, string> check)
    {
        const string scenePath = "res://content/labs/maps/RockyPass.tscn";
        var editor = EditorInterface.Singleton;
        editor.OpenSceneFromPath(scenePath);
        OpenRtsMap2D? map = null;
        for (int i = 0; i < 120 && map is null; i++)
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (editor.GetEditedSceneRoot() is OpenRtsMap2D opened && opened.SceneFilePath == scenePath)
                map = opened;
        }
        if (map is null) throw new InvalidOperationException("Rocky Pass did not open in the editor.");
        editor.EditNode(map);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);

        var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(map.ContentManifest)).LoadUnits();
        var original = MapSceneExtractor2D.Extract(map);
        var expected = new OpenWarfareRTS.Samples.RampScenario(catalog);
        var compiled = MapCompiler.Compile(original, catalog);
        var grid = compiled.Map.Grid;
        check(grid.Width == expected.Grid.Width && grid.Height == expected.Grid.Height && grid.HasSlopedSurface &&
            Enumerable.Range(0, grid.CellCount).All(i => grid.SurfaceAt(i) == expected.Grid.SurfaceAt(i) &&
                grid.SurfaceRiseAt(i) == expected.Grid.SurfaceRiseAt(i) && grid.TerrainAt(i) == expected.Grid.TerrainAt(i)),
            "The authored terrain differs from the original Rocky Pass.");
        var players = new Dictionary<string, PlayerDefinition> { ["blue"] = new(1, "Синий") };
        using var reference = expected.CreateWorld(1);
        using var actual = compiled.Map.Prepare(players).CreateWorld();
        var referencePoses = new EntityPose[original.Objects.Count];
        var actualPoses = new EntityPose[original.Objects.Count];
        reference.CopyPoses(referencePoses);
        actual.CopyPoses(actualPoses);
        check(referencePoses.AsSpan().SequenceEqual(actualPoses), "The authored spawn positions, heights or owners differ.");

        var layer = map.Terrain!;
        var cell = new Vector2I(15, 14);
        var rampTile = layer.GetCellAtlasCoords(cell);
        int atlas = layer.GetCellSourceId(cell);
        layer.SetCell(cell, atlas, layer.GetCellAtlasCoords(Vector2I.Zero));
        var edited = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
        check(edited.Map.Grid.SurfaceAt(grid.Index(new(15, 14))).Elevation == 0 &&
            edited.GameplayFingerprint != compiled.GameplayFingerprint, "Repainting a ramp did not change the playable terrain.");
        layer.SetCell(cell, atlas, rampTile);

        await plugin.BuildAsync(sourceOnly: true);
        string path = ProjectSettings.GlobalizePath(map.CompiledPath);
        string sourcePath = path.Replace(".ortmap.json", ".mapsource.json", StringComparison.Ordinal);
        check(plugin.Status.StartsWith("Extracted", StringComparison.Ordinal) && File.Exists(sourcePath) &&
            MapCompiler.Compile(MapSource.Read(new(sourcePath, File.ReadAllText(sourcePath))), catalog).Write() == compiled.Write(),
            "Relief MapSource did not round-trip: " + plugin.Status);

        var verified = await plugin.BuildAsync(verify: true);
        check(plugin.Status.StartsWith("Compiled", StringComparison.Ordinal) && File.Exists(path) &&
            MapCompiler.Read(new(path, File.ReadAllText(path)), catalog).Write() == compiled.Write(),
            "The editor did not publish a compatible relief map: " + plugin.Status);
        check(verified?.Playtest is { StartSetPath: null } playtest && playtest.Slots.SequenceEqual(["blue"]) &&
            verified.Verification is { Tick: 8, EntityCount: 6 },
            "Rocky Pass did not validate as a fixture with its fixed placements.");
        GD.Print($"OPENRTS_RELIEF_MAP:{grid.Width}x{grid.Height}, {original.Objects.Count} objects, game={compiled.GameplayFingerprint}");
    }

}
#endif
