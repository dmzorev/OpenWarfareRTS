using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private const float DragThresholdSquared = 36;
    private Vector2? _dragStart;
    private bool _dragging, _dragAdd, _cameraDrag;
    private UnitActionKind? _groundAction;

    public override void _Input(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Middle } middle)
        {
            _cameraDrag = middle.Pressed && !OverBaseHud(middle.Position);
            _cursorRefresh = 0;
            if (_cameraDrag) CancelDrag();
        }
        if (_cameraDrag && input is InputEventMouseMotion motion && OverBaseHud(motion.Position))
        {
            DragCamera(motion);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (input is not InputEventMouse mouse || !OverBaseHud(mouse.Position)) return;
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }) CancelDrag();
        if (_placingBarracks) _sitePreview.Visible = false;
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if (_session is null || _failed || (_verify || _verifyBase) && input.Device != VerificationInputDevice) return;
        try
        {
            switch (input)
            {
                case InputEventMouseMotion motion:
                    if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
                    {
                        if (_cameraDrag || _verify || _verifyBase) DragCamera(motion);
                    }
                    else
                        UpdateDrag(motion.Position);
                    if ((_verify || _verifyBase) && _placingBarracks) UpdateCursorAt(motion.Position);
                    break;
                case InputEventMouseButton button when HandleMouse(button):
                case InputEventKey { Pressed: true, Echo: false } key when HandleKey(key):
                    GetViewport().SetInputAsHandled();
                    break;
            }
        }
        catch (Exception error) { Fail(error); }
    }

    private void DragCamera(InputEventMouseMotion motion)
    {
        CancelDrag();
        if (motion.ShiftPressed) RotateCamera(motion.Relative);
        else PanCameraBetween(motion.Position - motion.Relative, motion.Position, PickElevation(motion.Position - motion.Relative));
    }

    private bool HandleMouse(InputEventMouseButton button)
    {
        var pixel = button.Position;
        if (button.Pressed && button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            float factor = button.ButtonIndex == MouseButton.WheelUp ? 0.8f : 1.25f;
            float elevation = PickElevation(pixel);
            var before = PlanarCamera.GroundPoint(_camera, pixel, elevation);
            _cameraDistance = Math.Clamp(_cameraDistance * factor, 9, _baseCameraDistance * 2);
            PositionCamera();
            if (before is { } anchor && PlanarCamera.GroundPoint(_camera, pixel, elevation) is { } after)
                PanCamera(anchor - after);
            return true;
        }
        if (button.ButtonIndex == MouseButton.Right && button.Pressed)
        {
            CancelDrag();
            if (_placingBarracks)
            {
                CancelPlacement();
                UpdateStatus();
                return true;
            }
            if (_baseMatch is not null && _groundAction.HasValue)
            {
                _groundAction = null;
                UpdateStatus();
                return true;
            }
            if (TryContextOrder(pixel, button.ShiftPressed)) return true;
            if (IssueGroundOrder(_groundAction ?? UnitActionKind.Move, pixel, button.ShiftPressed, contextual: true))
            {
                _groundAction = null;
                UpdateStatus();
            }
            return true;
        }
        if (button.ButtonIndex != MouseButton.Left) return false;
        if (_placingBarracks)
        {
            if (button.Pressed) PlaceBarracks(pixel);
            return true;
        }
        if (button.Pressed && _groundAction is { } action)
        {
            if (IssueGroundOrder(action, pixel, button.ShiftPressed) && !button.ShiftPressed) _groundAction = null;
            UpdateStatus();
            return true;
        }

        if (button.Pressed)
        {
            var picked = Pick(pixel);
            if ((button.DoubleClick || button.CtrlPressed || button.MetaPressed) && _actors.TryGetValue(picked, out var same))
            {
                ChangeSelection(ActorsIn(ViewRect).Where(id => _actors[id].Type == same.Type),
                    button.ShiftPressed ? SelectionChange.Add : SelectionChange.Replace);
                CancelDrag();
            }
            else
            {
                _dragStart = pixel;
                _dragAdd = button.ShiftPressed;
            }
        }
        else if (_dragStart.HasValue)
        {
            UpdateDrag(pixel);
            if (_dragging)
                ChangeSelection(ActorsIn(_overlay.Marquee!.Value).Where(id => IsMobile(_actors[id])),
                    _dragAdd ? SelectionChange.Add : SelectionChange.Replace);
            else
            {
                var picked = Pick(pixel);
                ChangeSelection([picked], _dragAdd ? SelectionChange.Toggle : SelectionChange.Replace);
            }
            CancelDrag();
        }
        return true;
    }

    private void UpdateDrag(Vector2 pixel)
    {
        if (_dragStart is not { } start) return;
        _dragging |= start.DistanceSquaredTo(pixel) >= DragThresholdSquared;
        if (_dragging) _overlay.Marquee = new Rect2(start, pixel - start).Abs().Intersection(ViewRect);
    }

    private void CancelDrag()
    {
        _dragStart = null;
        _dragging = false;
        if (_overlay is not null) _overlay.Marquee = null;
    }

    private EntityId Pick(Vector2 pixel, bool hostile = false)
    {
        if (!ViewRect.HasPoint(pixel)) return default;
        EntityId picked = default, building = default, label = default;
        float best = float.PositiveInfinity, buildingDepth = float.PositiveInfinity, labelDepth = float.PositiveInfinity;
        var origin = _camera.ProjectRayOrigin(pixel);
        var ray = _camera.ProjectRayNormal(pixel);
        foreach (var (id, actor) in _actors)
        {
            if (hostile ? actor.Owner == 0 || actor.Owner == _player : actor.Owner != _player) continue;
            if (actor.IsBuilding)
            {
                if (actor.HitBuilding(origin, ray) is { } hit && origin.DistanceSquaredTo(hit) < buildingDepth)
                {
                    building = id;
                    buildingDepth = origin.DistanceSquaredTo(hit);
                }
                else if (actor.HitsBuildingLabel(_camera, pixel) && origin.DistanceSquaredTo(actor.LabelCenter) < labelDepth)
                {
                    label = id;
                    labelDepth = origin.DistanceSquaredTo(actor.LabelCenter);
                }
                continue;
            }
            if (_camera.IsPositionBehind(actor.PickCenter)) continue;
            var screen = _camera.UnprojectPosition(actor.PickCenter);
            float distance = screen.DistanceSquaredTo(pixel);
            float radius = actor.PickRadius(_camera, screen);
            if (distance > radius * radius || distance > best || (distance == best && picked.Value < id.Value)) continue;
            picked = id;
            best = distance;
        }
        if (building != default && (picked == default || buildingDepth <= origin.DistanceSquaredTo(_actors[picked].PickCenter)))
            return building;
        return picked == default ? label : picked;
    }

    private bool IsMobile(ActorView actor) => _baseMatch is null ? !actor.IsBuilding : _baseCatalog.Units[actor.Type].Movable;

    private IEnumerable<EntityId> ActorsIn(Rect2 box) =>
        _actors.Where(pair => pair.Value.Owner == _player && !_camera.IsPositionBehind(pair.Value.PickCenter) &&
            box.HasPoint(_camera.UnprojectPosition(pair.Value.PickCenter))).Select(pair => pair.Key);

    private void ChangeSelection(IEnumerable<EntityId> ids, SelectionChange change)
    {
        _selection.Change(ids, change);
        _groundAction = null;
        CancelPlacement();
        UpdateStatus();
    }

    private bool HandleKey(InputEventKey key)
    {
        var code = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        bool control = key.CtrlPressed || key.MetaPressed;
        if (code is >= Key.Key1 and <= Key.Key9)
        {
            int group = (int)(code - Key.Key0);
            if (control) _selection.StoreGroup(group);
            else
            {
                _selection.RecallGroup(group, key.ShiftPressed, _actors.ContainsKey);
                _groundAction = null;
                CancelPlacement();
                UpdateStatus();
            }
            return true;
        }
        switch (code)
        {
            case Key.A when control:
                ChangeSelection(_actors.Where(pair => pair.Value.Owner == _player && IsMobile(pair.Value)).Select(pair => pair.Key),
                    SelectionChange.Replace);
                break;
            case Key.F8 when _baseMatch is not null:
                SwitchSide();
                break;
            case Key.Escape:
                if (_groundAction.HasValue || _dragStart.HasValue || _placingBarracks)
                {
                    _groundAction = null;
                    CancelDrag();
                    CancelPlacement();
                    UpdateStatus();
                }
                else ChangeSelection([], SelectionChange.Replace);
                break;
            case Key.Space:
                CenterOnSelection();
                break;
            case Key.M:
                ArmOrder(UnitActionKind.Move);
                break;
            case Key.A when _baseMatch is not null:
                ArmOrder(UnitActionKind.AttackMove);
                break;
            case Key.G when _baseMatch is not null:
                ArmOrder(UnitActionKind.Patrol);
                break;
            case Key.F when _ridgeCombat || _baseMatch is not null:
                ArmOrder(UnitActionKind.ForceFire);
                break;
            case Key.S:
            case Key.H:
                ArmOrder(code == Key.S ? UnitActionKind.Stop : UnitActionKind.HoldPosition);
                break;
            default:
                return false;
        }
        return true;
    }

    private ActorView? RallyProducer => _baseMatch is not null && SelectedActor is { } actor &&
        actor.Type == _barracksType && !actor.Pose.Construction.Active ? actor : null;

    private bool SupportsOrder(ActorView actor, UnitActionKind order)
    {
        if (_baseMatch is null) return true;
        return order switch
        {
            UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.ForceFire => actor.Pose.WeaponCount > 0,
            _ => IsMobile(actor)
        };
    }

    private bool CanIssueOrder(UnitActionKind order)
    {
        if (order == UnitActionKind.Move && RallyProducer is not null) return true;
        foreach (var id in _selection.Ids)
            if (SupportsOrder(_actors[id], order)) return true;
        return false;
    }

    private void ArmOrder(UnitActionKind order)
    {
        CancelPlacement();
        CancelDrag();
        _groundAction = null;
        if (CanIssueOrder(order))
        {
            if (order is UnitActionKind.Stop or UnitActionKind.HoldPosition)
            {
                SubmitOrder(order, default, default, false);
            }
            else _groundAction = order;
        }
        UpdateStatus();
    }

    private bool TryContextOrder(Vector2 pixel, bool queued)
    {
        if (_baseMatch is null || SelectedActor is not { } selected) return false;
        var friendly = Pick(pixel);
        switch (WorkCursor(friendly))
        {
            case RtsCursor.Harvest:
                StartHarvest(selected.Pose.Id, friendly);
                return true;
            case RtsCursor.Build:
                _overlay.Orders.Reveal();
                _session!.Submit(CommandKind.BuildSite, entity: selected.Pose.Id, targetEntity: friendly, queued: queued);
                return true;
            default:
                return false;
        }
    }

    private RtsCursor? WorkCursor(EntityId friendly)
    {
        if (_baseMatch is null || SelectedActor is not { } selected || !_actors.TryGetValue(friendly, out var target))
            return null;
        var type = _baseCatalog.Units[selected.Type];
        if (type.Supply?.Role == SupplyRole.Truck && _baseCatalog.Units[target.Type].Supply?.Role == SupplyRole.Mine &&
            target.Pose.Supply.Amount > 0)
            return RtsCursor.Harvest;
        return type.ConstructionRange > 0 && target.Pose.Construction.Active ? RtsCursor.Build : null;
    }

    private bool IssueGroundOrder(UnitActionKind action, Vector2 pixel, bool queued, bool contextual = false)
    {
        var (target, point) = ResolveGroundOrder(action, pixel, contextual);
        return target != default ? SubmitOrder(UnitActionKind.Attack, default, target, queued) :
            point is { } destination && SubmitOrder(action, destination, default, queued);
    }

    private (EntityId Target, WorldPosition? Point) ResolveGroundOrder(UnitActionKind action, Vector2 pixel, bool contextual)
    {
        if (_selection.Count == 0 || !ViewRect.HasPoint(pixel)) return default;
        if ((contextual || action == UnitActionKind.AttackMove) && RallyProducer is null &&
            CanIssueOrder(UnitActionKind.Attack) && Pick(pixel, hostile: true) is { Value: > 0 } target)
            return (target, null);
        return (default, CanIssueOrder(action) ? _terrain.Pick(_camera, pixel) : null);
    }

    private bool SubmitOrder(UnitActionKind action, WorldPosition destination, EntityId target, bool queued)
    {
        if (action == UnitActionKind.Move && RallyProducer is { } producer)
        {
            _session!.Submit(CommandKind.SetRally, destination, entity: producer.Pose.Id);
            _baseNotice = "Точка сбора отряда задана";
        }
        else
        {
            var ids = _selection.Snapshot().Where(id => SupportsOrder(_actors[id], action)).ToArray();
            if (ids.Length == 0) return false;
            if (action == UnitActionKind.Stop && _baseMatch is not null)
                foreach (var id in ids)
                    if (_actors[id].Pose.Supply.Automatic)
                        _session!.Submit(CommandKind.SetAutoCast, entity: id, action: "harvest", enabled: false);
            _session!.Issue(new UnitAction(action, new EntitySet(ids), destination, target, queued));
        }
        _overlay.Orders.Reveal();
        return true;
    }

    private void MinimapOrder(Vector2 point, InputEventMouseButton input)
    {
        if (_placingBarracks || _selection.Count == 0) return;
        var action = _groundAction ?? UnitActionKind.Move;
        var world = new WorldPosition((int)(point.X * CellSize), (int)(point.Y * CellSize));
        world = world with { Elevation = _baseMatch!.Grid.SurfaceElevationAt(world) };
        var enemy = _minimap.Pick(point, id => _actors.TryGetValue(id, out var actor) &&
            actor.Owner != 0 && actor.Owner != _player).Entity;
        bool attacked = enemy != default && RallyProducer is null &&
            (_groundAction is null || action == UnitActionKind.AttackMove) &&
            SubmitOrder(UnitActionKind.Attack, default, enemy, input.ShiftPressed);
        if ((attacked || SubmitOrder(action, world, default, input.ShiftPressed)) && !input.ShiftPressed)
        {
            _groundAction = null;
            UpdateStatus();
        }
    }

    private float PickElevation(Vector2 pixel) => _terrain.Pick(_camera, pixel) is { } point
        ? point.Elevation / (float)CellSize : _cameraFocus.Y;

    private void RotateCamera(Vector2 motion)
    {
        const float degreesPerPixel = 0.4f;
        var rotation = _camera.RotationDegrees;
        rotation.X = Math.Clamp(rotation.X + motion.Y * degreesPerPixel, -80, -35);
        rotation.Y = Mathf.Wrap(rotation.Y - motion.X * degreesPerPixel, -180, 180);
        _camera.RotationDegrees = rotation;
        PositionCamera();
    }

    private void PositionCamera() => _camera.Position = _cameraFocus + _camera.Basis.Z * _cameraDistance;

    private void PanCameraBetween(Vector2 from, Vector2 to, float elevation)
    {
        if (PlanarCamera.GroundPoint(_camera, from, elevation) is { } start &&
            PlanarCamera.GroundPoint(_camera, to, elevation) is { } end)
            PanCamera(start - end);
    }

    private void CenterOnSelection()
    {
        var ids = _selection.Ids;
        if (ids.IsEmpty) return;
        Vector3 sum = Vector3.Zero;
        foreach (var id in ids) sum += _actors[id].Node.Position;
        _cameraFocus = sum / ids.Length;
        PositionCamera();
    }

    private void PanCamera(Vector3 offset)
    {
        _cameraFocus += PlanarCamera.ClampPan(_cameraFocus, offset, _mapSize);
        PositionCamera();
    }

    private static Vector2I KeyboardPanDirection() => new(
        (Input.IsPhysicalKeyPressed(Key.Right) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.Left) ? 1 : 0),
        (Input.IsPhysicalKeyPressed(Key.Down) ? 1 : 0) - (Input.IsPhysicalKeyPressed(Key.Up) ? 1 : 0));

    private Vector2I EdgePanDirection(Vector2 pixel) => _dragStart.HasValue || _cameraDrag || OverBaseHud(pixel)
        ? Vector2I.Zero : PlanarCamera.EdgeDirection(pixel, ViewRect);

    private Vector3 PanDirection(Vector2I direction) =>
        new Basis(Vector3.Up, _camera.Rotation.Y) * new Vector3(direction.X, 0, direction.Y).Normalized();

    private void PanCamera(double delta)
    {
        if (!GetWindow().HasFocus()) return;
        var direction = KeyboardPanDirection();
        if (direction == Vector2I.Zero) direction = EdgePanDirection(GetViewport().GetMousePosition());
        if (direction != Vector2I.Zero) PanCamera(PanDirection(direction) * _cameraDistance * (float)delta * 0.5f);
    }

    private void CancelCameraInput()
    {
        _cameraDrag = false;
        CancelDrag();
    }
}
