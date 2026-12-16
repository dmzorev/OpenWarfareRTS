using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private QuickSelector? _quick;
    private uint QuickSelectorOwner => PlayerFog || _networkMode != 0 ? _fogViewer : 1;
    private QuickSelectorType _quickProductionType => _quick?.ProductionType ?? QuickSelectorType.None;
    private EntityId[] _quickProducers => _quick?.Producers ?? [];

    private void AddQuickSelector(Container parent)
    {
        _quick = new QuickSelector(_matchText, parent, _rtsPanels, _tiles, this, SelectQuickActors,
            ids => CenterCamera(new((float)ids.Average(id => _selectionPoses[id].Current.X) / WorldPosition.UnitsPerCell,
                (float)ids.Average(id => _selectionPoses[id].Current.Y) / WorldPosition.UnitsPerCell)), QuickProductionChanged);
    }

    private void ResetQuickSelector()
    {
        _quick?.Reset();
        if (_terminalBuildTitle is not null) _terminalBuildTitle.Text = Loc.Text("hud.construction-and-upgrades");
    }

    private void UpdateQuickSelector(FrameExchange.FrameLease frame)
    {
        if (_catalog is not null) _quick?.Update(frame, QuickSelectorOwner, _session is { Replay: null });
    }

    private void SelectQuickActors(EntityId[] ids, bool additive, EntityId primary)
    {
        _selectedProject = default;
        _selection.Change(ids, additive ? SelectionChange.Add : SelectionChange.Replace);
        if (primary != default) _selection.SetPrimary(primary);
        RefreshSelection();
        UpdateSelection(1);
        UpdateRtsCursor();
    }

    private void QuickProductionChanged(bool rebuild)
    {
        _sitePlacement = null;
        if (_productionPlacement is not null) { _productionPlacement = null; _placing = false; }
        if (_terminalBuildTitle is not null) _terminalBuildTitle.Text = _quick?.Title ?? Loc.Text("hud.construction-and-upgrades");
        if (rebuild) RebuildProductionPanel();
    }
}
