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
    private ShaderMaterial? _boundaryMaterial;
    private Vector3[] _perimeter = [];
    private (Projection Transform, Rect2 Viewport, Vector2 Pixel, Vector2 Focus) _lastBoundary;
    private Vector4 _boundaryHint;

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
        bool overHud = active && OverBaseHud(pixel);
        bool show = active && (_overlay.Cursor != RtsCursor.Default || _cameraDrag ||
            CursorEdgeDirection(pixel) != Vector2I.Zero || !overHud);
        if (_overlay.ShowCursor != show)
        {
            _overlay.ShowCursor = show;
            Input.MouseMode = show ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
            _cursorRefresh = 0;
        }
        if (!show && IsPlacing) _sitePreview.Visible = false;
        UpdateBoundaryHint(pixel, active && !overHud && !_dragging && !_cameraDrag, (float)delta);
    }

    // Measure proximity on screen, even where the cursor ray misses the playable terrain.
    // The material locates the actual edge on the slopes without another ray cast.
    private void UpdateBoundaryHint(Vector2 pixel, bool active, float delta)
    {
        if (_boundaryMaterial == null || !active && _boundaryHint.W == 0) return;
        var viewport = ViewRect;
        bool ordering = _selection.Count > 0 || _groundAction.HasValue || _armedAbility != null;
        float radius = IsPlacing ? .32f : ordering ? .26f : .17f;
        float strength = IsPlacing ? 1f : ordering ? .85f : .48f;
        if (active && IsPlacing && _sitePreview.Visible && _previewStamp is { } preview)
        {
            // During rotation the preview stays anchored while the pointer moves away.
            var center = Display(preview.Position);
            if (_placementDrag.HasValue) pixel = _camera.UnprojectPosition(center);
            var footprint = _baseCatalog.Units[preview.Type].WithRotation(preview.Turns).Footprint!;
            float x = footprint.HalfWidth / (float)CellSize, z = footprint.HalfHeight / (float)CellSize;
            float reach = 0;
            for (int i = 0; i < 4; i++)
            {
                var corner = center + new Vector3((i & 1) == 0 ? -x : x, 0, (i & 2) == 0 ? -z : z);
                reach = Math.Max(reach, pixel.DistanceTo(_camera.UnprojectPosition(corner)));
            }
            radius = Math.Max(radius, .2f + Math.Min(.5f, reach / viewport.Size.Y));
        }
        else if (active)
        {
            var nearest = BoundaryFocus(pixel, viewport);
            float outside = pixel.DistanceTo(nearest) / viewport.Size.Y;
            radius += .65f * outside;
            pixel = nearest;
        }

        var uv = (pixel - viewport.Position) / viewport.Size;
        var target = active ? new Vector4(uv.X, uv.Y, radius, strength) : _boundaryHint with { W = 0 };
        // Keep the focus responsive. Ease the reach and brightness on changes of mode.
        var next = _boundaryHint.Lerp(target, 1 - MathF.Exp(-delta * 16));
        next.X = target.X;
        next.Y = target.Y;
        if (next.IsEqualApprox(target) || !active && next.W < .001f) next = target;
        if (_boundaryHint == next) return;
        _boundaryHint = next;
        _boundaryMaterial.SetShaderParameter("boundary_hint", next);
    }

    // Test the projected outline and find the nearest point in the same pass.
    // A ground-plane clamp would miss the lip of elevated cliffs at oblique angles.
    private Vector2 BoundaryFocus(Vector2 pixel, Rect2 viewport)
    {
        var transform = _camera.GetCameraProjection() * new Projection(_camera.GetCameraTransform().AffineInverse());
        if (_lastBoundary.Pixel == pixel && _lastBoundary.Viewport == viewport && _lastBoundary.Transform == transform)
            return _lastBoundary.Focus;
        var center = viewport.GetCenter();
        var half = viewport.Size * .5f;
        bool inside = false;
        float best = float.PositiveInfinity;
        var nearest = pixel;
        var previous = Clip(_perimeter[^1]);
        foreach (var vertex in _perimeter)
        {
            var current = Clip(vertex);
            var a = previous;
            var b = current;
            previous = current;
            // Clip before dividing by W so an edge behind the camera cannot
            // project back across the view when zoomed in.
            float da = a.Z + a.W, db = b.Z + b.W;
            if (da < 0 && db < 0) continue;
            if (da < 0) a = a.Lerp(b, da / (da - db));
            else if (db < 0) b = b.Lerp(a, db / (db - da));
            var start = center + half * new Vector2(a.X, -a.Y) / a.W;
            var end = center + half * new Vector2(b.X, -b.Y) / b.W;
            var direction = end - start;
            var offset = pixel - start;
            if ((start.Y > pixel.Y) != (end.Y > pixel.Y) && offset.X < direction.X * offset.Y / direction.Y)
                inside = !inside;
            float length = direction.LengthSquared();
            if (length == 0) continue;
            var point = start + direction * Math.Clamp(offset.Dot(direction) / length, 0, 1);
            float distance = pixel.DistanceSquaredTo(point);
            if (distance >= best) continue;
            best = distance;
            nearest = point;
        }
        _lastBoundary = (transform, viewport, pixel, inside ? pixel : nearest);
        return _lastBoundary.Focus;

        Vector4 Clip(Vector3 point) => transform * new Vector4(point.X, point.Y, point.Z, 1);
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
