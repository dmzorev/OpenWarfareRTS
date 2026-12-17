using OpenWarfareRTS.Core.Navigation;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D : IOrderView
{
    private OrderActions? _orders;
    private OrderActions Orders => _orders ??= new(this);
    private bool _alongsideRally, _queueArmed;
    private readonly TransportRoster _transport = new();
    TransportRoster IOrderView.Transport => _transport;
    UnitCatalog IOrderView.Catalog => _orderCatalog;
    SelectionState IOrderView.Selection => _selection;
    bool IOrderView.TryPose(EntityId id, out EntityPose pose)
    {
        if (_actors.TryGetValue(id, out var actor)) { pose = actor.Pose; return true; }
        pose = default;
        return false;
    }
    bool IOrderView.Controlled(EntityPose actor) => actor.Presentation.Owner == _player &&
        (!_alongsideRally || !ProductionCard.IsRallyProducer(_orderCatalog.Units[actor.UnitType]));
    bool IOrderView.Allied(uint left, uint right) => left != 0 && left == right;
    NavigationGrid? IOrderView.Ground => OrderGrid;
    NavigationGrid? IOrderView.Surface(EntityPose actor) =>
        actor.UnderBridge ? _baseMatch?.Map?.WaterBridgeFloor : _bridgeGrid ?? _baseMatch?.Grid;
    WeaponPose? IOrderView.Mounted(EntityPose actor, AbilityDefinition ability) =>
        _availability.Mounted(_orderCatalog.Units[actor.UnitType], actor, ability);
    void IOrderView.Submit(WorldCommand command) => SubmitCommand(command);

    private const float DragThresholdSquared = 36;
    private Vector2? _dragStart;
    private bool _dragging, _dragAdd, _cameraDrag;
    private UnitActionKind? _groundAction;

    public override void _Input(InputEvent input)
    {
        if (_session is null) return;
        if (!MenuOpen && _saves?.HandleKey(input) == true) return;
        if (MenuOpen)
        {
            if (input is InputEventKey { Pressed: true, Echo: false } key &&
                (key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode) == Key.Escape)
            {
                if (_menu.SettingsPage.Visible) _menu.ShowSettings(false);
                else ToggleMatchMenu();
                GetViewport().SetInputAsHandled();
            }
            return;
        }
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
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
        {
            _placementDrag = null;
            CancelDrag();
        }
        if (IsPlacing) _sitePreview.Visible = false;
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if (_session is null || MenuOpen || _failed || (_verify || _verifyBase) && input.Device != VerificationInputDevice) return;
        try
        {
            switch (input)
            {
                case InputEventMouseMotion motion:
                    if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
                    {
                        if (_cameraDrag || _verify || _verifyBase) DragCamera(motion);
                    }
                    else if (_placementDrag.HasValue) UpdatePlacementDrag(motion.Position);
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
            _cameraDistance = Math.Clamp(_cameraDistance * factor, _minimumCameraDistance, _baseCameraDistance * 2);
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
            ConfirmOrder(target, point, PickContact(pixel), button.ShiftPressed, contextual: true, forceMove: button.CtrlPressed);
            return true;
        }
        if (button.ButtonIndex != MouseButton.Left) return false;
        if (IsPlacing)
        {
            HandlePlacement(button);
            return true;
        }
        if (_armedAbility is { } ability)
        {
            if (button.Pressed)
            {
                var target = Pick(pixel, out var point);
                ConfirmAbility(ability, target, point, PickContact(pixel), button.ShiftPressed);
            }
            return true;
        }
        if (button.Pressed && _groundAction.HasValue)
        {
            var target = Pick(pixel, out var point);
            ConfirmOrder(target, point, PickContact(pixel), button.ShiftPressed, contextual: false);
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
                if (!button.CtrlPressed && !button.AltPressed && !button.MetaPressed && TryTransportOrder(picked, _dragAdd))
                {
                    CancelDrag();
                    UpdateStatus();
                    return true;
                }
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
        point = PickSurface(pixel, out float terrainDepth, WaterOrder);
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
        _quick?.ClearProduction();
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
        if (_baseMatch is not null && (key.AltPressed || key.MetaPressed) && Orders.StanceForKey(Hotkeys.Resolve(key, code)) is { } stance)
            return SetSelectedStance(stance);
        if (code is >= Key.Key0 and <= Key.Key9)
        {
            int group = code == Key.Key0 ? QuickSelector.SlotsPerPage : (int)(code - Key.Key0);
            if (control) _selection.StoreGroup(group);
            else if (_baseMatch is not null) _quick.UseControlGroup(group, key.ShiftPressed, doubleClick: false, create: false);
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
            case Key.Q when _baseMatch is not null && !control && !key.AltPressed && CanIssueOrder(UnitActionKind.Unload):
                ArmOrder(UnitActionKind.UnloadAt, key.ShiftPressed);
                break;
            case Key.Enter when _baseMatch is not null:
                ArmOrder(UnitActionKind.Enter, key.ShiftPressed);
                break;
            case Key.F11:
                SetFullscreen(!_fullscreen.Enabled);
                break;
            case Key.F10 when _baseMatch is not null:
                ToggleLayout();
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
                else ToggleMatchMenu();
                break;
            case Key.Space:
                CenterOnSelection();
                break;
            default:
                if (!control && !key.AltPressed && OrderActions.Shortcut(Hotkeys.Resolve(key, code)) is { } order &&
                    (_baseMatch is not null || order is UnitActionKind.Move or UnitActionKind.Stop or UnitActionKind.HoldPosition ||
                        (_ridgeCombat || _gunnerLab) && order == UnitActionKind.ForceFire))
                {
                    ArmOrder(order, key.ShiftPressed);
                    return true;
                }
                return _baseMatch is not null && !control && !key.AltPressed && HandleAbilityKey(code);
        }
        return true;
    }

    private bool SetSelectedStance(UnitStance stance) => _session is not null && Orders.SetStance(stance);
    private bool CanIssueOrder(UnitActionKind order) => Orders.CanIssue(order);

    private void ArmOrder(UnitActionKind order, bool queued = false)
    {
        CancelPlacement();
        CancelAbility();
        CancelDrag();
        _groundAction = null;
        _queueArmed = queued;
        order = Orders.ForSelection(order);
        if (CanIssueOrder(order))
        {
            if (!Orders.RequiresTarget(order))
            {
                if (Orders.Submit(new(order, default), queued)) _overlay.Orders.Reveal();
            }
            else _groundAction = order;
        }
        UpdateStatus();
    }

    private OrderAim? TransportAim(EntityId target) =>
        _actors.TryGetValue(target, out var host) ? Orders.TransportContext(host.Pose) : null;

    private bool TryTransportOrder(EntityId target, bool queued)
    {
        if (TransportAim(target) is not { } aim || !Orders.Submit(aim, queued)) return false;
        _overlay.Orders.Reveal();
        _baseNotice = "";
        return true;
    }

    private bool TryContextOrder(EntityId target, WorldPosition? point, bool queued)
    {
        if (TryTransportOrder(target, queued)) return true;
        if (ContextCapture(target) is { } capture && SubmitAbility(capture, target, queued: queued)) return true;
        if (ContextHarvest(target) is { } harvest && SubmitAbility(harvest, target)) return true;
        var builders = Assistants(target, point, out var site);
        if (builders.Length == 0) return false;
        _overlay.Orders.Reveal();
        SubmitCommand(CommandKind.BuildSite, recipients: new(builders), targetEntity: site, queued: queued);
        return true;
    }

    private void ConfirmOrder(EntityId target, WorldPosition? point, ContactKnowledge? radar, bool queued, bool contextual, bool forceMove = false)
    {
        bool rally = (contextual || _groundAction == UnitActionKind.Move) && point is { } location && SubmitRally(location, forceMove ? default : target);
        _alongsideRally = rally;
        try
        {
            bool append = queued || !contextual && _queueArmed;
            if (Orders.Contacts.Resolve(_groundAction, radar, target != default, forceMove) is { } contact)
            {
                if (!CanIssueOrder(UnitActionKind.Stop)) return;
                if (!Orders.Contacts.Submit(contact, _player, append, out _baseNotice, contextual ? null : _groundAction)) return;
                _overlay.Orders.Reveal();
            }
            else if (!(contextual && !forceMove && TryContextOrder(target, point, queued)))
            {
                var aim = ResolveOrder(target, point, forceMove);
                if (aim is { } order && Orders.Submit(order, append))
                    _overlay.Orders.Reveal();
                else if (!rally) return;
            }
        }
        finally { _alongsideRally = false; }
        if (contextual || !queued) _groundAction = null;
        UpdateStatus();
    }

    private OrderAim? ResolveOrder(EntityId target, WorldPosition? point, bool forceMove) =>
        Orders.Resolve(_groundAction, point, _actors.TryGetValue(target, out var actor) ? actor.Pose : null, _player, forceMove);

    private void MinimapOrder(Vector2 point, InputEventMouseButton input)
    {
        if (IsPlacing || _selection.Count == 0 && _armedAbility is null) return;
        var world = new WorldPosition((int)(point.X * CellSize), (int)(point.Y * CellSize));
        world = world with { Elevation = OrderGrid!.SurfaceElevationAt(world) };
        var (target, radar) = _minimap.Pick(point, _actors.ContainsKey);
        if (_armedAbility is { } ability) ConfirmAbility(ability, target, world, radar, input.ShiftPressed);
        else ConfirmOrder(target, world, radar, input.ShiftPressed, contextual: _groundAction is null, forceMove: input.CtrlPressed);
    }

    private float PickElevation(Vector2 pixel) => PickSurface(pixel, out _) is { } point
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

    private Vector2I EdgePanDirection(Vector2 pixel) => !_edgeScroll || _dragStart.HasValue || _placementDrag.HasValue || _cameraDrag
        ? Vector2I.Zero : PlanarCamera.EdgeDirection(pixel, ViewRect);

    private Vector3 PanDirection(Vector2I direction) =>
        new Basis(Vector3.Up, _camera.Rotation.Y) * new Vector3(direction.X, 0, direction.Y).Normalized();

    private void PanCamera(double delta)
    {
        if (!GetWindow().HasFocus()) return;
        var direction = KeyboardPanDirection();
        float speed = direction == Vector2I.Zero ? _edgeSpeed : 0.5f;
        if (direction == Vector2I.Zero) direction = EdgePanDirection(GetViewport().GetMousePosition());
        if (direction != Vector2I.Zero) PanCamera(PanDirection(direction) * _cameraDistance * (float)delta * speed);
    }

    private void CancelCameraInput()
    {
        _boundaryHint = Vector4.Zero;
        _boundaryMaterial?.SetShaderParameter("boundary_hint", _boundaryHint);
        _cameraDrag = false;
        _placementDrag = null;
        CancelDrag();
    }
}
