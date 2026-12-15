using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private float _cursorRefresh;
    private Transform3D _cursorCamera;

    private void UpdateCommandCursor(double delta)
    {
        if (DisplayServer.GetName() == "headless") return;
        var pixel = GetViewport().GetMousePosition();
        bool active = GetWindow().HasFocus() && ViewRect.HasPoint(pixel);
        _cursorRefresh -= (float)delta;
        if (active && (_cursorRefresh <= 0 || _overlay.Pointer != pixel || _cursorCamera != _camera.GlobalTransform))
        {
            _cursorCamera = _camera.GlobalTransform;
            _cursorRefresh = 0.05f;
            UpdateCursorAt(pixel);
        }

        // Ordinary HUD controls use the system pointer. A minimap contact can offer an order.
        bool show = active && (_overlay.Cursor != RtsCursor.Default || _cameraDrag ||
            CursorEdgeDirection(pixel) != Vector2I.Zero || !OverBaseHud(pixel));
        if (_overlay.ShowCursor != show)
        {
            _overlay.ShowCursor = show;
            Input.MouseMode = show ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
            _cursorRefresh = 0;
        }
        if (!show && IsPlacing) _sitePreview.Visible = false;
    }

    private Vector2I CursorEdgeDirection(Vector2 pixel) =>
        KeyboardPanDirection() == Vector2I.Zero ? EdgePanDirection(pixel) : Vector2I.Zero;

    private RtsCursor? MinimapContactCursor(Vector2 pixel)
    {
        if (_baseMatch is null || IsPlacing || _dragging ||
            Input.IsPhysicalKeyPressed(Key.Ctrl) || _minimap.ContactHoverPoint(pixel) is not { } point) return null;
        var (actor, marker) = _minimap.Pick(point, _actors.ContainsKey);
        if (_armedAbility is { } ability)
        {
            if (actor != default || marker is null || ability.Ability.GroundTarget) return null;
            return !CanTargetWithAbility(ability, actor, radar: marker) ? RtsCursor.Unavailable :
                ability.Ability.Kind == AbilityKind.Capture ? RtsCursor.Capture : RtsCursor.Ability;
        }
        if (_groundAction is null && TransportAim(actor) is { } transport) return Orders.Cursor(transport);
        if (_groundAction == UnitActionKind.Enter && actor != default)
            return Orders.Cursor(new(UnitActionKind.Enter, default, actor));
        if (_groundAction == UnitActionKind.UnloadAt) return RtsCursor.UnloadAt;
        return Orders.Contacts.Resolve(_groundAction, marker, actor != default) is { } contact
            ? ContactCursor(contact) : null;
    }

    private RtsCursor ContactCursor(ContactKnowledge contact) =>
        _groundAction is null && HasRallyProducer() ? RtsCursor.Rally : Orders.Contacts.Cursor(contact, _groundAction);

    private void UpdateCursorAt(Vector2 pixel)
    {
        _abilityPoint = null;
        _overlay.Pointer = pixel;
        _overlay.Cursor = RtsCursor.Default;
        var edge = CursorEdgeDirection(pixel);
        if (!ViewRect.HasPoint(pixel) || !_cameraDrag && (_dragging || edge == Vector2I.Zero && OverBaseHud(pixel)))
        {
            if (IsPlacing) _sitePreview.Visible = false;
            else _overlay.Cursor = MinimapContactCursor(pixel) ?? RtsCursor.Default;
            return;
        }
        if (_cameraDrag || edge != Vector2I.Zero)
        {
            if (_cameraDrag) _overlay.Cursor = RtsCursor.CameraPan;
            else (_overlay.Cursor, _overlay.ScrollDirection) = PlanarCamera.EdgeCursor(edge, _cameraFocus, _mapSize,
                PanDirection(Vector2I.Right), PanDirection(Vector2I.Down));
            if (IsPlacing) _sitePreview.Visible = false;
            return;
        }
        if (IsPlacing)
        {
            _overlay.Cursor = UpdateSitePreview(pixel) ? RtsCursor.Place : RtsCursor.Unavailable;
            return;
        }

        bool contextual = _groundAction is null;
        var action = _groundAction ?? UnitActionKind.Move;
        var target = Pick(pixel, out var point);
        if (_armedAbility is { } ability)
        {
            _abilityPoint = point;
            _overlay.Cursor = !CanTargetWithAbility(ability, target, point, PickContact(pixel)) ? RtsCursor.Unavailable :
                ability.Ability.Kind switch
                {
                    AbilityKind.Capture => RtsCursor.Capture,
                    AbilityKind.Harvest => RtsCursor.Harvest,
                    AbilityKind.Build => RtsCursor.Build,
                    _ when ability.Effect == WeaponEffect.Repair => RtsCursor.Repair,
                    _ => RtsCursor.Ability
                };
            return;
        }
        bool forceMove = Input.IsPhysicalKeyPressed(Key.Ctrl);
        if (Orders.Contacts.Resolve(_groundAction, PickContact(pixel), target != default, forceMove) is { } contact)
        {
            _overlay.Cursor = ContactCursor(contact);
            return;
        }
        if (contextual && !forceMove && !Input.IsPhysicalKeyPressed(Key.Alt) && TransportAim(target) is { } transport)
        {
            _overlay.Cursor = Orders.Cursor(transport);
            return;
        }
        if (contextual && !forceMove && ContextCapture(target) is not null)
        {
            _overlay.Cursor = RtsCursor.Capture;
            return;
        }
        if (contextual && !forceMove && ContextHarvest(target) is not null)
        {
            _overlay.Cursor = RtsCursor.Harvest;
            return;
        }
        if (contextual && !forceMove && Assistants(target, point, out _).Length != 0)
        {
            _overlay.Cursor = RtsCursor.Build;
            return;
        }
        var order = ResolveOrder(target, point, forceMove);
        if (action == UnitActionKind.Move && HasRallyProducer() && point.HasValue)
            _overlay.Cursor = RtsCursor.Rally;
        else if (contextual && OwnsActor(target) && order is not { Kind: UnitActionKind.Repair })
            _overlay.Cursor = RtsCursor.Select;
        else if (_selection.Count == 0 && contextual)
            _overlay.Cursor = target == default ? RtsCursor.Default : RtsCursor.Inspect;
        else if (order is { } aim)
            _overlay.Cursor = Orders.Cursor(aim);
        else if (action == UnitActionKind.Move && CanIssueOrder(action))
            _overlay.Cursor = RtsCursor.BlockedMove;
        else _overlay.Cursor = RtsCursor.Unavailable;
    }
}
