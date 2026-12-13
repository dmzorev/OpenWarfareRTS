using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private UnitCatalog _orderCatalog = null!;

    private void CreateOrderLineSettings(CanvasLayer layer)
    {
        const string path = "user://order-lines.cfg";
        var config = new ConfigFile();
        config.Load(path);
        var lines = _overlay.Orders;
        lines.Style = OrderLines.ReadStyle((int)config.GetValue("view", "style", (int)lines.Style));
        var panel = new PanelContainer { Name = "OrderLineSettings" };
        var controls = new HBoxContainer();
        controls.AddChild(new Label { Text = _baseMatch is null ? "Линии приказов" : "Линии",
            TooltipText = "Стиль линий приказов" });
        var choice = new OptionButton { FocusMode = Control.FocusModeEnum.None, MouseDefaultCursorShape = Control.CursorShape.Arrow };
        foreach (string label in OrderLines.Labels) choice.AddItem(label);
        choice.Selected = Array.IndexOf(OrderLines.Styles, lines.Style);
        choice.ItemSelected += index =>
        {
            lines.Style = OrderLines.Styles[(int)index];
            lines.Reveal();
            config.SetValue("view", "style", (int)lines.Style);
            if (config.Save(path) != Error.Ok) GD.PushWarning("Не удалось сохранить стиль линий приказов.");
        };
        controls.AddChild(choice);
        panel.AddChild(controls);
        if (_baseMatch is not null)
        {
            panel.CustomMinimumSize = new(TerminalHud.BuildWidth, 0);
            choice.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            _hud.Shortcuts.AddChild(panel);
            _hudPanels.Add(panel);
            return;
        }
        layer.AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomRight, Control.LayoutPresetMode.Minsize, 16);
        _hudPanels.Add(panel);
    }

    private void UpdateOrderLines(FrameExchange.FrameLease frame)
    {
        var lines = _overlay.Orders;
        lines.Begin(_selection.InputRevision, frame.Tick, Input.IsPhysicalKeyPressed(Key.Shift));
        if (lines.Observing)
            foreach (var id in _selection.Ids)
                if (_actors.TryGetValue(id, out var source) && source.Owner == _player)
                    lines.Observe(source.Pose.Guide);
        if (!lines.Showing) return;
        if (_overlay.Rally is { } rally && _overlay.RallyExit is { } exit && SelectedActor is { } producer)
            lines.Add(exit, rally, OrderLines.RallyTint(_orderCatalog, producer.Type));
        var leader = _selection.Primary;
        DrawOrderRoute(leader, lines, frame);
        foreach (var id in _selection.Ids)
            if (id != leader) DrawOrderRoute(id, lines, frame);
    }

    private void DrawOrderRoute(EntityId id, OrderLines lines, FrameExchange.FrameLease frame)
    {
        if (!_actors.TryGetValue(id, out var source) || source.Owner != _player) return;
        var route = new OrderLines.Route(source.Owner, ProjectOrderPoint(source.Node.Position));
        if (source.Pose.Guide is { } active) DrawOrderStep(lines, source.Type, frame, active, ref route);
        foreach (var pending in frame.PendingOrderGuides(id))
            DrawOrderStep(lines, source.Type, frame, pending, ref route);
        lines.FinishRoute(route);
    }

    private void DrawOrderStep(OrderLines lines, int type, FrameExchange.FrameLease frame, OrderGuide? step, ref OrderLines.Route route)
    {
        Vector3? destination = step is not { } guide ? null :
            guide.ContactId != 0 ? OrderContactPoint(frame, guide.ContactId) :
            guide.Target == default ? Display(guide.Position) :
            _actors.TryGetValue(guide.Target, out var target) ? target.Node.Position : null;
        lines.AddStep(ref route, step, ProjectOrderPoint(destination), step is { } order ? OrderLines.Tint(_orderCatalog, type, order) : null);
    }

    private Vector2? ProjectOrderPoint(Vector3? position) =>
        position is { } point && !_camera.IsPositionBehind(point) ? _camera.UnprojectPosition(point) : null;

    private static Vector3? OrderContactPoint(FrameExchange.FrameLease frame, long id)
    {
        foreach (var contact in frame.Contacts)
            if (contact.Knowledge.Id == id) return Display(contact.Knowledge.Position);
        return null;
    }
}
