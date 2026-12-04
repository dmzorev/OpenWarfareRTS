#if TOOLS
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Authoring;

public partial class OpenRtsEditorPlugin
{
    private CheckBox _paintDecoration = null!;
    private OptionButton _decorationVariant = null!;
    private SpinBox _decorationScale = null!;
    private SpinBox _decorationDirection = null!;

    private void SetupDecorationTools()
    {
        Button("Generate terrain decorations", () => GenerateDecorations((OpenRtsMap2D)EditedMap()), _tools2D);
        Button("Paint highway", () => SelectHighwayLayer((OpenRtsMap2D)EditedMap()), _tools2D);
        Button("Paint marked highway", () => SelectRoadArtworkLayer((OpenRtsMap2D)EditedMap(), "HighwayMarked"), _tools2D);
        Button("Paint wide highway", () => SelectHighwayLayer((OpenRtsMap2D)EditedMap(), wide: true), _tools2D);
        Button("Paint concrete bevels", () => SelectRoadArtworkLayer((OpenRtsMap2D)EditedMap(), "ConcreteBevel"), _tools2D);
        _paintDecoration = new() { Text = "Stamp decorations (left click)" };
        _paintDecoration.Toggled += enabled =>
        {
            var editor = EditorInterface.Singleton;
            if (!enabled || editor.GetEditedSceneRoot() is not OpenRtsMap2D map) return;
            var selection = editor.GetSelection();
            selection.Clear();
            selection.AddNode(map);
            editor.EditNode(map);
        };
        _tools2D.AddChild(_paintDecoration);
        _decorationVariant = new();
        foreach (string variant in TerrainDecoration.Variants) _decorationVariant.AddItem(variant);
        _decorationVariant.AddItem("Exclude from auto-decoration");
        _decorationVariant.AddItem("Clear stamp or exclusion");
        _decorationVariant.Select(0);
        _tools2D.AddChild(_decorationVariant);
        _decorationScale = new() { MinValue = MapCompiler.MinimumVisualScale, MaxValue = MapCompiler.MaximumVisualScale,
            Step = 0.01, Value = 1, Prefix = "Stamp scale" };
        _tools2D.AddChild(_decorationScale);
        _decorationDirection = new() { MinValue = 0, MaxValue = 315, Step = 45, Value = 0, Prefix = "Stamp angle", Suffix = "°" };
        _tools2D.AddChild(_decorationDirection);
        _decorationVariant.ItemSelected += index =>
        {
            bool mountain = index < TerrainDecoration.Variants.Count && TerrainDecoration.IsMountainPiece(TerrainDecoration.Variants[(int)index]);
            _decorationScale.Editable = !mountain;
            if (mountain) _decorationScale.Value = 1;
            _decorationDirection.MaxValue = mountain ? 270 : 315;
            _decorationDirection.Step = mountain ? 90 : 45;
            if (mountain) _decorationDirection.Value = Math.Floor(_decorationDirection.Value / 90) * 90;
        };
    }

    internal TileMapLayer SelectHighwayLayer(OpenRtsMap2D root, bool wide = false) =>
        SelectRoadArtworkLayer(root, wide ? "HighwayWide" : "Highway");

    private TileMapLayer SelectRoadArtworkLayer(OpenRtsMap2D root, string style)
    {
        var basis = root.Terrain?.TileSet ?? throw new InvalidOperationException("Assign the gameplay Terrain layer first.");
        string projection = basis.TileShape == TileSet.TileShapeEnum.Isometric ? "Isometric" : "TopDown";
        string path = $"res://resources/terrain/{style}{projection}.tres";
        var layer = root.VisualLayers.FirstOrDefault(candidate => candidate?.TileSet?.ResourcePath == path);
        if (layer is null)
        {
            var tiles = GD.Load<TileSet>(path) ?? throw new IOException("Missing road artwork TileSet: " + path);
            if (tiles.TileSize != basis.TileSize || tiles.TileShape != basis.TileShape || tiles.TileLayout != basis.TileLayout)
                throw new InvalidOperationException("The highway palette uses 64×64 square or 64×32 Diamond Down tiles.");
            layer = new TileMapLayer { Name = style, TileSet = tiles };
            var before = root.VisualLayers;
            var after = before.Duplicate();
            after.Add(layer);
            var undo = GetUndoRedo();
            undo.CreateAction("Add road visual layer", customContext: root);
            undo.AddDoMethod(root, Node.MethodName.AddChild, layer, true);
            undo.AddDoProperty(layer, Node.PropertyName.Owner, root);
            undo.AddDoProperty(root, nameof(OpenRtsMap2D.VisualLayers), after);
            undo.AddDoReference(layer);
            undo.AddUndoProperty(root, nameof(OpenRtsMap2D.VisualLayers), before);
            undo.AddUndoMethod(root, Node.MethodName.RemoveChild, layer);
            undo.CommitAction();
        }
        _paintDecoration.ButtonPressed = false;
        var editor = EditorInterface.Singleton;
        editor.GetSelection().Clear();
        editor.GetSelection().AddNode(layer);
        editor.EditNode(layer);
        return layer;
    }

    internal void GenerateDecorations(OpenRtsMap2D root)
    {
        int seed = root.DecorationSeed < 0 ? 1 : root.DecorationSeed;
        var catalog = _map2D == root && _catalog2D is not null ? _catalog2D : LoadCatalog(root);
        TerrainDecoration.Apply(MapSceneExtractor2D.Extract(root), catalog, seed, ReadDecorationStamps(root).ToDictionary(),
            scales: ReadDecorationScales(root).ToDictionary(), directions: ReadDecorationDirections(root).ToDictionary());
        if (root.DecorationSeed != seed)
        {
            var undo = GetUndoRedo();
            undo.CreateAction("Enable terrain decorations", customContext: root);
            undo.AddDoProperty(root, nameof(OpenRtsMap2D.DecorationSeed), seed);
            undo.AddUndoProperty(root, nameof(OpenRtsMap2D.DecorationSeed), root.DecorationSeed);
            undo.CommitAction();
        }
        _refresh = true;
    }

    public override bool _ForwardCanvasGuiInput(InputEvent input)
    {
        if (!_paintDecoration.ButtonPressed || EditorInterface.Singleton.GetEditedSceneRoot() is not OpenRtsMap2D { Terrain: { } layer } root)
            return false;
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            _paintDecoration.ButtonPressed = false;
            return true;
        }
        if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, AltPressed: false } mouse)
            return false;
        var cell = layer.LocalToMap(layer.GetGlobalTransformWithCanvas().AffineInverse() * mouse.Position);
        if ((uint)cell.X >= root.Size.X || (uint)cell.Y >= root.Size.Y) return false;
        int selected = _decorationVariant.Selected;
        string? variant = selected < TerrainDecoration.Variants.Count ? TerrainDecoration.Variants[selected] :
            selected == TerrainDecoration.Variants.Count ? TerrainDecoration.Excluded : null;
        try { SetDecorationStamp(root, cell, variant, _decorationScale.Value, (int)(_decorationDirection.Value / 45)); }
        catch (Exception error) { Fail(error); }
        return true;
    }

    internal void SetDecorationStamp(OpenRtsMap2D root, Vector2I cell, string? variant, double scale = 1, int direction = 0)
    {
        var before = root.DecorationStamps;
        var oldScales = root.DecorationScales;
        var oldDirections = root.DecorationDirections;
        if (variant is null && !before.ContainsKey(cell))
            foreach (var (anchor, stamp) in before)
            {
                if (!TerrainDecoration.IsMountainPiece(stamp)) continue;
                int turn = oldDirections.TryGetValue(anchor, out int heading) ? heading : 0;
                if ((uint)turn >= TerrainDecoration.DirectionCount) continue;
                if (TerrainDecoration.Footprint(stamp, turn).Contains(new GridCell(cell.X - anchor.X, cell.Y - anchor.Y)))
                {
                    cell = anchor;
                    break;
                }
            }
        if (variant is null or TerrainDecoration.Excluded) { scale = 1; direction = 0; }
        double existingScale = oldScales.TryGetValue(cell, out var previousScale) ? previousScale : 1;
        int existingDirection = oldDirections.TryGetValue(cell, out var previousDirection) ? previousDirection : 0;
        if ((before.TryGetValue(cell, out var existing) ? existing == variant : variant is null) &&
            existingScale == scale && existingDirection == direction) return;
        var after = before.Duplicate();
        var newScales = oldScales.Duplicate();
        var newDirections = oldDirections.Duplicate();
        if (variant is null) after.Remove(cell);
        else after[cell] = variant;
        if (scale == 1) newScales.Remove(cell);
        else newScales[cell] = scale;
        if (direction == 0) newDirections.Remove(cell);
        else newDirections[cell] = direction;
        var catalog = _map2D == root && _catalog2D is not null ? _catalog2D : LoadCatalog(root);
        TerrainDecoration.Apply(MapSceneExtractor2D.Extract(root), catalog, null,
            after.ToDictionary(item => new GridCell(item.Key.X, item.Key.Y), item => item.Value),
            scales: newScales.ToDictionary(item => new GridCell(item.Key.X, item.Key.Y), item => item.Value),
            directions: newDirections.ToDictionary(item => new GridCell(item.Key.X, item.Key.Y), item => item.Value));
        var undo = GetUndoRedo();
        undo.CreateAction("Edit terrain decoration stamp", customContext: root);
        undo.AddDoProperty(root, nameof(OpenRtsMap2D.DecorationStamps), after);
        undo.AddUndoProperty(root, nameof(OpenRtsMap2D.DecorationStamps), before);
        undo.AddDoProperty(root, nameof(OpenRtsMap2D.DecorationScales), newScales);
        undo.AddUndoProperty(root, nameof(OpenRtsMap2D.DecorationScales), oldScales);
        undo.AddDoProperty(root, nameof(OpenRtsMap2D.DecorationDirections), newDirections);
        undo.AddUndoProperty(root, nameof(OpenRtsMap2D.DecorationDirections), oldDirections);
        undo.CommitAction();
    }

    private static int? ActiveDecorationSeed(int seed) => seed < 0 ? null : seed;

    private static HashSet<GridCell> LockedArtwork(OpenRtsMap2D root) =>
        root.VisualLayers.OfType<TileMapLayer>().SelectMany(layer => layer.GetUsedCells())
            .Select(cell => new GridCell(cell.X, cell.Y)).ToHashSet();
    private static KeyValuePair<GridCell, string>[] ReadDecorationStamps(OpenRtsMap2D root) =>
        root.DecorationStamps.OrderBy(item => item.Key.Y).ThenBy(item => item.Key.X)
            .Select(item => new KeyValuePair<GridCell, string>(new(item.Key.X, item.Key.Y), item.Value)).ToArray();
    private static KeyValuePair<GridCell, double>[] ReadDecorationScales(OpenRtsMap2D root) =>
        root.DecorationScales.OrderBy(item => item.Key.Y).ThenBy(item => item.Key.X)
            .Select(item => new KeyValuePair<GridCell, double>(new(item.Key.X, item.Key.Y), item.Value)).ToArray();
    private static KeyValuePair<GridCell, int>[] ReadDecorationDirections(OpenRtsMap2D root) =>
        root.DecorationDirections.OrderBy(item => item.Key.Y).ThenBy(item => item.Key.X)
            .Select(item => new KeyValuePair<GridCell, int>(new(item.Key.X, item.Key.Y), item.Value)).ToArray();
}
#endif
