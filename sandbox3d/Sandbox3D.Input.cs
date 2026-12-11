using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private const float DragThresholdSquared = 36;
    private Vector2? _dragStart;
    private bool _dragging, _dragAdd, _cameraDrag;
    private UnitActionKind? _groundAction;
    private readonly record struct TargetedOrder(UnitActionKind Action, WorldPosition Position, EntityId Target = default);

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
        if (IsPlacing) _sitePreview.Visible = false;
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
                    if ((_verify || _verifyBase) && IsPlacing) UpdateCursorAt(motion.Position);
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
        if (OverBaseHud(pixel)) return false;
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
            if (IsPlacing)
            {
                CancelPlacement();
                UpdateStatus();
                return true;
            }
            if (CancelAbility() || _baseMatch is not null && _groundAction.HasValue)
            {
                _groundAction = null;
                UpdateStatus();
                return true;
            }
            var target = Pick(pixel, out var point);
            ConfirmOrder(target, point, button.ShiftPressed, contextual: true);
            return true;
        }
        if (button.ButtonIndex != MouseButton.Left) return false;
        if (IsPlacing)
        {
            if (button.Pressed) PlaceBuilding(pixel, button.ShiftPressed);
            return true;
        }
        if (_armedAbility is { } ability)
        {
            if (button.Pressed)
            {
                var target = Pick(pixel, out var point);
                ConfirmAbility(ability, target, point);
            }
            return true;
        }
        if (button.Pressed && _groundAction.HasValue)
        {
            var target = Pick(pixel, out var point);
            ConfirmOrder(target, point, button.ShiftPressed, contextual: false);
            return true;
        }

        if (button.Pressed)
        {
            var picked = Pick(pixel);
            if ((button.DoubleClick || button.CtrlPressed || button.MetaPressed) &&
                _actors.TryGetValue(picked, out var same) && same.Owner == _player)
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
                var picked = Pick(pixel, out var point);
                if (!_dragAdd && picked == default && PickProject(point) is { } project) SelectProject(project);
                else ChangeSelection(OwnsActor(picked) ? [picked] : [],
                    _dragAdd ? SelectionChange.Toggle : SelectionChange.Replace);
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

    private EntityId Pick(Vector2 pixel) => Pick(pixel, out _);

    private EntityId Pick(Vector2 pixel, out WorldPosition? point)
    {
        point = null;
        if (!ViewRect.HasPoint(pixel)) return default;
        point = _terrain.Pick(_camera, pixel, out float terrainDepth);
        EntityId picked = default, label = default;
        float pickedDepth = terrainDepth, labelDepth = terrainDepth;
        var origin = _camera.ProjectRayOrigin(pixel);
        var ray = _camera.ProjectRayNormal(pixel);
        foreach (var (id, actor) in _actors)
        {
            Vector3 hit;
            if (actor.IsBuilding)
            {
                if (actor.HitsBuildingLabel(_camera, pixel))
                {
                    float depth = origin.DistanceSquaredTo(actor.LabelCenter);
                    if (depth < labelDepth || depth == labelDepth && id.Value < label.Value)
                    {
                        label = id;
                        labelDepth = depth;
                    }
                }
                if (actor.HitBuilding(origin, ray) is not { } surface) continue;
                hit = surface;
            }
            else
            {
                hit = actor.PickCenter;
                if (_camera.IsPositionBehind(hit)) continue;
                var screen = _camera.UnprojectPosition(hit);
                float radius = actor.PickRadius(_camera, screen);
                if (screen.DistanceSquaredTo(pixel) > radius * radius) continue;
            }
            float hitDepth = origin.DistanceSquaredTo(hit);
            if (hitDepth < pickedDepth || hitDepth == pickedDepth && id.Value < picked.Value)
            {
                picked = id;
                pickedDepth = hitDepth;
            }
        }
        return picked == default ? label : picked;
    }

    private bool OwnsActor(EntityId id) => _actors.TryGetValue(id, out var actor) && actor.Owner == _player;

    private bool IsMobile(ActorView actor) => _baseMatch is null ? !actor.IsBuilding : _baseCatalog.Units[actor.Type].Movable;

    private IEnumerable<EntityId> ActorsIn(Rect2 box) =>
        _actors.Where(pair => pair.Value.Owner == _player && !_camera.IsPositionBehind(pair.Value.PickCenter) &&
            box.HasPoint(_camera.UnprojectPosition(pair.Value.PickCenter))).Select(pair => pair.Key);

    private void ChangeSelection(IEnumerable<EntityId> ids, SelectionChange change)
    {
        _selection.Change(ids, change);
        _selectedProject = default;
        _groundAction = null;
        CancelAbility();
        CancelPlacement();
        UpdateStatus();
    }

    private bool HandleKey(InputEventKey key)
    {
        var code = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        bool control = key.CtrlPressed || key.MetaPressed;
        if (RotatePlacement(code)) return true;
        if (_baseMatch is not null && key.AltPressed && StancePanel.ForKey(code) is { } stance)
            return SetSelectedStance(stance);
        if (code is >= Key.Key1 and <= Key.Key9)
        {
            int group = (int)(code - Key.Key0);
            if (control) _selection.StoreGroup(group);
            else
            {
                _selection.RecallGroup(group, key.ShiftPressed, OwnsActor);
                _selectedProject = default;
                _groundAction = null;
                CancelAbility();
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
            case Key.Delete or Key.Backspace when _selectedProject != default:
                CancelProject();
                break;
            case Key.Escape:
                if (CancelAbility() || _groundAction.HasValue || _dragStart.HasValue || IsPlacing)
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
            case Key.D when _baseMatch is not null && !control:
                ArmOrder(UnitActionKind.Defend);
                break;
            case Key.F when _ridgeCombat || _baseMatch is not null:
                ArmOrder(UnitActionKind.ForceFire);
                break;
            case Key.S:
            case Key.H:
                ArmOrder(code == Key.S ? UnitActionKind.Stop : UnitActionKind.HoldPosition);
                break;
            default:
                return _baseMatch is not null && !control && !key.AltPressed && HandleAbilityKey(code);
        }
        return true;
    }

    private bool SupportsOrder(ActorView actor, UnitActionKind order)
    {
        if (actor.Owner != _player || actor.Pose.Construction.Active) return false;
        if (_baseMatch is null) return true;
        var type = _baseCatalog.Units[actor.Type];
        bool IsCombatMount(WeaponMountDefinition mount) => mount.Weapon.Effect == WeaponEffect.Damage &&
            !type.Abilities.Any(ability => ability.Kind == AbilityKind.Weapon && ability.Mount == mount.Id && !ability.AutoCast);
        return order switch
        {
            UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.ForceFire => type.Weapons.Any(IsCombatMount),
            UnitActionKind.Defend => IsMobile(actor) || type.Weapons.Any(IsCombatMount),
            _ => IsMobile(actor)
        };
    }

    private IEnumerable<EntityPose> StanceRecipients()
    {
        foreach (var id in _selection.Snapshot())
            if (_actors.TryGetValue(id, out var actor) && SupportsOrder(actor, UnitActionKind.Defend))
                yield return actor.Pose;
    }

    private bool SetSelectedStance(UnitStance stance)
    {
        if (_session is null || !StancePanel.TryCommand(stance, StanceRecipients(), out var command)) return false;
        SubmitCommand(command);
        return true;
    }

    private bool CanIssueOrder(UnitActionKind order)
    {
        if (order == UnitActionKind.Move && HasRallyProducer()) return true;
        foreach (var id in _selection.Ids)
            if (SupportsOrder(_actors[id], order)) return true;
        return false;
    }

    private void ArmOrder(UnitActionKind order)
    {
        CancelPlacement();
        CancelAbility();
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

    private bool TryContextOrder(EntityId target, WorldPosition? point, bool queued)
    {
        if (ContextHarvest(target) is { } harvest && SubmitAbility(harvest, target)) return true;
        var builders = Assistants(target, point, out var site);
        if (builders.Length == 0) return false;
        _overlay.Orders.Reveal();
        SubmitCommand(CommandKind.BuildSite, recipients: new(builders), targetEntity: site, queued: queued);
        return true;
    }

    private void ConfirmOrder(EntityId target, WorldPosition? point, bool queued, bool contextual)
    {
        bool rally = (contextual || _groundAction == UnitActionKind.Move) && point is { } location && SubmitRally(location);
        if (!(contextual && TryContextOrder(target, point, queued)) &&
            (ResolveOrder(target, point, contextual) is not { } order ||
                !SubmitOrder(order.Action, order.Position, order.Target, queued)) && !rally) return;
        if (contextual || !queued) _groundAction = null;
        UpdateStatus();
    }

    private TargetedOrder? ResolveOrder(EntityId picked, WorldPosition? point, bool contextual)
    {
        var action = _groundAction ?? UnitActionKind.Move;
        if (_actors.TryGetValue(picked, out var target) && target.Owner != 0)
        {
            if ((contextual || action == UnitActionKind.AttackMove) &&
                target.Owner != _player && CanIssueOrder(UnitActionKind.Attack))
                return new(UnitActionKind.Attack, default, picked);
            if (action == UnitActionKind.Defend)
                return OrderRecipients(action, picked).Any() ? new(action, default, picked) : null;
        }
        return point is { } destination && CanIssueOrder(action) ? new(action, destination) : null;
    }

    private IEnumerable<EntityId> OrderRecipients(UnitActionKind action, EntityId target) =>
        _selection.Snapshot().Where(id => _actors.TryGetValue(id, out var actor) && SupportsOrder(actor, action) &&
            (action != UnitActionKind.Defend || target == default || id != target && IsMobile(actor)));

    private bool SubmitOrder(UnitActionKind action, WorldPosition destination, EntityId target, bool queued)
    {
        var ids = OrderRecipients(action, target).ToArray();
        if (ids.Length == 0) return false;
        if (action == UnitActionKind.Stop && _baseMatch is not null)
            foreach (var id in ids)
                if (_actors[id] is { Pose.Supply.Automatic: true } actor &&
                    _baseCatalog.Units[actor.Type].Abilities.FirstOrDefault(ability => ability.Kind == AbilityKind.Harvest) is { } harvest)
                    SubmitCommand(CommandKind.SetAutoCast, entity: id, action: harvest.Id, enabled: false);
        SubmitCommand(SimulationSession.ToCommand(new UnitAction(action, new EntitySet(ids), destination, target, queued)));
        _overlay.Orders.Reveal();
        return true;
    }

    private void MinimapOrder(Vector2 point, InputEventMouseButton input)
    {
        if (IsPlacing || _selection.Count == 0 && _armedAbility is null) return;
        var world = new WorldPosition((int)(point.X * CellSize), (int)(point.Y * CellSize));
        world = world with { Elevation = _baseMatch!.Grid.SurfaceElevationAt(world) };
        var target = _minimap.Pick(point, _actors.ContainsKey).Entity;
        if (_armedAbility is { } ability) ConfirmAbility(ability, target, world);
        else ConfirmOrder(target, world, input.ShiftPressed, contextual: _groundAction is null);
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

    private Vector2I EdgePanDirection(Vector2 pixel) => _dragStart.HasValue || _cameraDrag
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
