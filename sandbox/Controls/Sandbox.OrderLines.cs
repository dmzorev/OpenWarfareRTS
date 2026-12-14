using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private sealed record ReconLine(EntityId[] Sources, string Action, WorldPosition Position, long Selection, long SubmittedAfter, long Until);
    private ReconLine? _reconLine;

    private void RememberReconLine(EntityId[] sources, string action, WorldPosition position) =>
        _reconLine = new(sources, action, position, _selection.InputRevision, _availability.Tick, (long)Time.GetTicksMsec() + OrderLines.LifetimeMs);

    private Vector2 OrderScreen(WorldPosition point) =>
        _camera!.UnprojectPosition(new Vector3(point.X, point.Elevation, point.Y) / WorldPosition.UnitsPerCell);

    private void UpdateOrderLines(FrameExchange.FrameLease frame)
    {
        var overlay = _rtsOverlay!;
        var lines = overlay.Orders;
        lines.Begin(_selection.InputRevision, frame.Tick, Input.IsPhysicalKeyPressed(Key.Shift));
        if (lines.Observing)
            foreach (var id in _selection.Ids)
                if (_selectionPoses.TryGetValue(id, out var source) && Controls(source.Presentation.Owner))
                    lines.Observe(source.Guide);
        if (_reconLine is { } recon && (recon.Selection != _selection.InputRevision || recon.Until <= (long)Time.GetTicksMsec()))
            _reconLine = null;
        if (!lines.Showing) return;

        if (overlay.Rally is { } rally && overlay.RallyExit is { } exit &&
            ActiveRecipients().FirstOrDefault(id => _selectionPoses[id].HasRally) is { Value: > 0 } producer)
            lines.Add(exit, rally, OrderLines.RallyTint(_catalog!, _selectionPoses[producer].UnitType));

        var leader = _selection.Primary;
        DrawOrderRoute(leader, lines, frame);
        foreach (var id in _selection.Ids)
            if (id != leader) DrawOrderRoute(id, lines, frame);

        if (_reconLine is { } cast)
            foreach (var cooldown in frame.AbilityCooldowns)
            {
                if (!cast.Sources.Contains(cooldown.Actor) || !_selectionPoses.TryGetValue(cooldown.Actor, out var source)) continue;
                var ability = _catalog!.Units[source.UnitType].Abilities[cooldown.Ability];
                if (ability.Id != cast.Action || cooldown.ReadyTick <= frame.Tick ||
                    cooldown.ReadyTick - ability.CooldownTicks <= cast.SubmittedAfter) continue;
                var guide = new OrderGuide(UnitActionKind.Ability, frame.Tick, cast.Position, Ability: cooldown.Ability);
                lines.Add(Screen(source), OrderScreen(cast.Position), OrderLines.Tint(_catalog, source.UnitType, guide));
            }
    }

    private void DrawOrderRoute(EntityId id, OrderLines lines, FrameExchange.FrameLease frame)
    {
        if (!_selectionPoses.TryGetValue(id, out var source) || !Controls(source.Presentation.Owner)) return;
        var route = new OrderLines.Route(source.Presentation.Owner, Screen(source));
        if (source.Guide is { } active) DrawOrderStep(lines, source.UnitType, frame, active, ref route);
        foreach (var pending in frame.PendingOrderGuides(id))
            DrawOrderStep(lines, source.UnitType, frame, pending, ref route);
        lines.FinishRoute(route);
    }

    private void DrawOrderStep(OrderLines lines, int type, FrameExchange.FrameLease frame, OrderGuide? step, ref OrderLines.Route route)
    {
        Vector2? destination = step is { } guide ? Goal(guide, frame) : null;
        lines.AddStep(ref route, step, destination, step is { } order ? OrderLines.Tint(_catalog!, type, order) : null);
    }

    private Vector2? Goal(OrderGuide guide, FrameExchange.FrameLease frame)
    {
        if (guide.ContactId != 0)
        {
            foreach (var contact in frame.Contacts)
                if (contact.Knowledge.OrderId == guide.ContactId) return OrderScreen(contact.Knowledge.Position);
            return null;
        }
        if (guide.Target == default) return OrderScreen(guide.Position);
        if (_selectionPoses.TryGetValue(guide.Target, out var target)) return Screen(target);
        foreach (var project in _visibleProjects)
            if (project.Id == guide.Target) return OrderScreen(project.Position);
        return null;
    }
}
