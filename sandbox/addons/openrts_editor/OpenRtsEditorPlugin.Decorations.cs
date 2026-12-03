#if TOOLS
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Authoring;

public partial class OpenRtsEditorPlugin
{
    private CheckBox _paintDecoration = null!;
    private OptionButton _decorationVariant = null!;

    private void SetupDecorationTools()
    {
        Button("Generate terrain decorations", () => GenerateDecorations((OpenRtsMap2D)EditedMap()), _tools2D);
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
    }

    internal void GenerateDecorations(OpenRtsMap2D root)
    {
        int seed = root.DecorationSeed < 0 ? 1 : root.DecorationSeed;
        var catalog = _map2D == root && _catalog2D is not null ? _catalog2D : LoadCatalog(root);
        TerrainDecoration.Apply(MapSceneExtractor2D.Extract(root), catalog, seed, ReadDecorationStamps(root).ToDictionary());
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
        try { SetDecorationStamp(root, cell, variant); }
        catch (Exception error) { Fail(error); }
        return true;
    }

    internal void SetDecorationStamp(OpenRtsMap2D root, Vector2I cell, string? variant)
    {
        var before = root.DecorationStamps;
        if (before.TryGetValue(cell, out var existing) ? existing == variant : variant is null) return;
        var after = before.Duplicate();
        if (variant is null) after.Remove(cell);
        else after[cell] = variant;
        var catalog = _map2D == root && _catalog2D is not null ? _catalog2D : LoadCatalog(root);
        TerrainDecoration.Apply(MapSceneExtractor2D.Extract(root), catalog, null,
            after.ToDictionary(item => new GridCell(item.Key.X, item.Key.Y), item => item.Value));
        var undo = GetUndoRedo();
        undo.CreateAction("Edit terrain decoration stamp", customContext: root);
        undo.AddDoProperty(root, nameof(OpenRtsMap2D.DecorationStamps), after);
        undo.AddUndoProperty(root, nameof(OpenRtsMap2D.DecorationStamps), before);
        undo.CommitAction();
    }

    private static int? ActiveDecorationSeed(int seed) => seed < 0 ? null : seed;
    private static KeyValuePair<GridCell, string>[] ReadDecorationStamps(OpenRtsMap2D root) =>
        root.DecorationStamps.OrderBy(item => item.Key.Y).ThenBy(item => item.Key.X)
            .Select(item => new KeyValuePair<GridCell, string>(new(item.Key.X, item.Key.Y), item.Value)).ToArray();
}
#endif
