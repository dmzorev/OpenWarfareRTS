using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private float _cursorRefresh;
    private Transform3D _cursorCamera;

    private void UpdateCommandCursor(double delta)
    {
        if (DisplayServer.GetName() == "headless") return;
        var pixel = GetViewport().GetMousePosition();
        var edge = CursorEdgeDirection(pixel);
        bool show = GetWindow().HasFocus() && ViewRect.HasPoint(pixel) &&
            (edge != Vector2I.Zero || _cameraDrag || !OverBaseHud(pixel));
        if (_overlay.ShowCursor != show)
        {
            _overlay.ShowCursor = show;
            Input.MouseMode = show ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
            _cursorRefresh = 0;
        }
        if (!show)
        {
            if (IsPlacing) _sitePreview.Visible = false;
            return;
        }

        _cursorRefresh -= (float)delta;
        if (_cursorRefresh <= 0 || _overlay.Pointer != pixel || _cursorCamera != _camera.GlobalTransform)
        {
            _cursorCamera = _camera.GlobalTransform;
            _cursorRefresh = 0.05f;
            UpdateCursorAt(pixel);
        }
    }

    private Vector2I CursorEdgeDirection(Vector2 pixel) =>
        KeyboardPanDirection() == Vector2I.Zero ? EdgePanDirection(pixel) : Vector2I.Zero;

    private void UpdateCursorAt(Vector2 pixel)
    {
        _overlay.Pointer = pixel;
        _overlay.Cursor = RtsCursor.Default;
        var edge = CursorEdgeDirection(pixel);
        if (!ViewRect.HasPoint(pixel) || !_cameraDrag && (_dragging || edge == Vector2I.Zero && OverBaseHud(pixel)))
        {
            if (IsPlacing) _sitePreview.Visible = false;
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
            _overlay.Cursor = !CanTargetWithAbility(ability, target, point) ? RtsCursor.Unavailable :
                ability.Ability.Kind switch
                {
                    AbilityKind.Harvest => RtsCursor.Harvest,
                    AbilityKind.Build => RtsCursor.Build,
                    _ when ability.Effect == WeaponEffect.Repair => RtsCursor.Repair,
                    _ => RtsCursor.Ability
                };
            return;
        }
        bool forceMove = Input.IsPhysicalKeyPressed(Key.Ctrl);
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
