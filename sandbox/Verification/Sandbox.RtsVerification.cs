using OpenWarfareRTS.Content;
using System;
using System.IO;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private bool _verifyDroneSwitch;
    private long _nextDroneSwitchTick;
    private EntityId _switchOperator, _oldDrone;

    private void VerifyDroneSwitch(FrameExchange.FrameLease frame)
    {
        if (frame.Tick < _nextDroneSwitchTick) return;
        if (frame.Tick == 1)
        {
            var drone = _selectionPoses.Values.Single(pose => pose.DroneController != default && _catalog!.Units[pose.UnitType].Id == "grenade-drone");
            _oldDrone = drone.Id;
            _switchOperator = _selected = drone.DroneController;
            RefreshCommandSelection();
            var upgrade = _upgradeButtons["drone-kamikaze"];
            if (upgrade.Disabled) throw new InvalidOperationException("The switch button must be enabled.");
            upgrade.EmitSignal(BaseButton.SignalName.Pressed);
        }
        else if (frame.Tick > 1)
        {
            var pilot = _selectionPoses[_switchOperator];
            if (_selectionPoses.ContainsKey(_oldDrone) || _visibleProjects.Any(project => project.Id == _switchOperator))
                throw new InvalidOperationException("Changing drones kept the old drone or showed a construction ghost.");
            if (pilot.Upgrade.Completed == "drone-kamikaze")
            {
                if (!_selectionPoses.Values.Any(pose => pose.DroneController == pilot.Id && _catalog!.Units[pose.UnitType].Id == "kamikaze-drone"))
                    throw new InvalidOperationException("Completing the switch did not deploy the kamikaze drone.");
                GD.Print("OPENRTS_DRONE_SWITCH:PASS upgrade button, progress frames and kamikaze deployment");
                _verificationDone = true;
                GetTree().Quit();
                return;
            }
            if (pilot.Upgrade.Project != "drone-kamikaze" || frame.Tick > 150)
                throw new InvalidOperationException("The upgrade button did not start or finish the switch.");
        }
        _nextDroneSwitchTick = frame.Tick + 1;
        _session!.StepOnce();
    }

    private void VerifyDroneControls(FrameExchange.FrameLease frame)
    {
        var drone = _selectionPoses.Values.First(pose => pose.DroneController != default &&
            Controls(pose.Presentation.Owner) && _catalog!.Units[pose.UnitType].Id == "ring-drone");
        var controller = _selectionPoses[drone.DroneController];
        int radius = _catalog!.Units[controller.UnitType].DroneEscort!.Radius;
        _selected = drone.Id;
        if (!CanIssue(UnitActionKind.Attack) || !CanIssue(UnitActionKind.AttackMove) ||
            !CanIssue(UnitActionKind.Defend) || !CanIssue(UnitActionKind.Follow) || !CanIssue(UnitActionKind.Patrol) ||
            !Orders.StanceRecipients().Any(pose => pose.Id == drone.Id) || !Orders.CanTarget(new(UnitActionKind.Move, controller.Current)) ||
            Orders.CanTarget(new(UnitActionKind.Move, controller.Current with { X = controller.Current.X + radius + 1 })))
            throw new InvalidOperationException("Ring drone command availability must respect the controller's radius.");

        var style = _ranges.Styles.Single(entry => entry.Id == "drone-escort");
        style.Mode = SensorRangeMode.Selected;
        style.Color = Colors.Magenta;
        UpdateRangeOverlays(frame);
        if (_rtsOverlay!.FieldRingCount != 1 || _rtsOverlay.FieldRings[0].Color != Colors.Magenta)
            throw new InvalidOperationException("Selecting a ring drone must show the controller's range using the player's style.");
        style.Mode = SensorRangeMode.Hidden;
        UpdateRangeOverlays(frame);
        if (_rtsOverlay.FieldRingCount != 0)
            throw new InvalidOperationException("The player must be able to hide the drone escort range.");

        var scout = _selectionPoses.Values.Single(pose => pose.DroneController != default &&
            Controls(pose.Presentation.Owner) && _catalog.Units[pose.UnitType].Id == "scout-drone");
        var vehicle = _selectionPoses[scout.DroneController];
        _selected = scout.Id;
        if (!_catalog.Presentations[scout.UnitType].Selectable || !Orders.CanTarget(new(UnitActionKind.Move, vehicle.Current)) ||
            !CanIssue(UnitActionKind.Follow) || !CanIssue(UnitActionKind.Patrol) || CanIssue(UnitActionKind.Attack) || CanIssue(UnitActionKind.AttackMove))
            throw new InvalidOperationException("The scout must be selectable and accept movement orders without offering an attack.");
        var grenade = _selectionPoses.Values.Single(pose => pose.DroneController != default &&
            Controls(pose.Presentation.Owner) && _catalog.Units[pose.UnitType].Id == "grenade-drone");
        _selected = grenade.Id;
        if (!_catalog.Presentations[grenade.UnitType].Selectable || !CanIssue(UnitActionKind.Attack) ||
            !Orders.CanTarget(new(UnitActionKind.Move, _selectionPoses[grenade.DroneController].Current)))
            throw new InvalidOperationException("The grenade drone must be selectable and accept attack and movement orders.");
        _selected = grenade.DroneController;
        RefreshCommandSelection();
        if (!_upgradeButtons.ContainsKey("drone-machinegun") || !_upgradeButtons.ContainsKey("drone-kamikaze") ||
            !_upgradeButtons.ContainsKey("drone-grenade") || _selectionPoses[_selected].Upgrade.Completed != "drone-grenade")
            throw new InvalidOperationException("The operator must offer all drone variants and begin with the grenade upgrade.");
        if (_sensorScenario)
        {
            UpdateRadarContacts(frame);
            if (!frame.Contacts.ToArray().Any(contact => Orders.Contacts.Cursor(contact.Knowledge) == RtsCursor.Attack))
                throw new InvalidOperationException("The operator must be able to designate a ground radar contact.");
        }
        GD.Print("OPENRTS_DRONE_CONTROLS:PASS selectable drones, upgrade panel, controller circle, color and visibility");
    }

    private int _rtsCheck;
    private void VerifyRtsControls(long tick)
    {
        try
        {
            if (_rtsCheck == 0)
            {
                Check(tick == 0 && _session!.IsPaused, "RTS test must begin paused");
                Click(1); Check(_selected.Value == 1 && _selection.Count == 1, "Single click");
                Click(2, shift: true); Check(_selection.Count == 2, "Shift add");
                Click(1, shift: true); Check(_selection.Count == 1 && _selected.Value == 2, "Shift toggle");
                var blue = _displayPoses.Take(_displayCount).Where(p => p.Presentation.Owner == 1).Select(Screen).ToArray();
                var start = new Vector2(blue.Min(p => p.X) - 30, blue.Min(p => p.Y) - 25);
                var end = new Vector2(blue.Max(p => p.X) + 30, blue.Max(p => p.Y) + 25);
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = start });
                _Input(new InputEventMouseMotion { Position = end, Relative = end - start, ButtonMask = MouseButtonMask.Left });
                Check(_rtsOverlay!.Marquee is not null, "Drag marquee");
                _Input(new InputEventMouseButton { Pressed = false, ButtonIndex = MouseButton.Left, Position = end });
                var boxIds = _selection.Snapshot().Select(id => id.Value).Order().ToArray();
                Check(boxIds.SequenceEqual(new uint[] { 1, 2, 3, 4, 5, 11, 13 }),
                    $"Box must select only the highest-priority owned units. Selected {string.Join(", ", boxIds)}");
                Click(6, shift: true); Check(_selection.Count == 7, "Shift cannot mix an enemy into an owned selection");
                var originals = _displayPoses.Take(_displayCount).ToArray();
                _displayPoses = [.. originals, originals[0] with { Id = new(100001), Current = originals[0].Current with { X = originals[0].Current.X + 2048 } }];
                _displayCount = _displayPoses.Length; RefreshSelection(); Click(1, doubleClick: true);
                Check(_selection.Count == 3 && _selection.Contains(new(100001)), "Double click selects visible same-type units");
                Click(2, ctrl: true); Check(_selection.Count == 1 && _selected.Value == 2, "Ctrl-click type filter");
                var apc = originals.Single(p => p.Id.Value == 3);
                var rocketApc = originals.Single(p => p.Id.Value == 4);
                _displayPoses = [.. originals.Where(p => p.Id.Value is not (1 or 2 or 3 or 4)),
                    apc with { Current = originals[0].Current, Previous = originals[0].Previous },
                    rocketApc with { Current = originals[1].Current, Previous = originals[1].Previous }];
                _displayCount = _displayPoses.Length; RefreshSelection();
                Click(3, doubleClick: true);
                Check(_selection.Count == 2 && _selection.Contains(new(3)) && _selection.Contains(new(4)),
                    $"Double click must select APC variants 3 and 4. Selected {string.Join(", ", _selection.Snapshot().Select(id => id.Value))}");
                _displayPoses = originals; _displayCount = originals.Length; RefreshSelection();
                Click(1); Click(2, shift: true); KeyInput(Key.Key1, ctrl: true);
                _selection.Change([], SelectionChange.Replace); KeyInput(Key.Key1);
                Check(_selection.Count == 2 && _selection.Contains(new(1)), "Control group store/recall");
                Click(6); Check(!CanIssue(UnitActionKind.Move) && !ActivateAction(UnitActionKind.AttackMove), "Enemy inspection cannot issue commands");
                Click(1, shift: true); Check(_selection.Count == 1 && _selected.Value == 1 && CanIssue(UnitActionKind.Move), "Shift mixed inspected enemies with owned units");
                Click(6); KeyInput(Key.Key1, ctrl: true); KeyInput(Key.Key1, shift: true);
                Check(_selection.Count == 2 && CanIssue(UnitActionKind.Move), "Enemy inspection overwrote/mixed an owned control group");
                Check(_session!.GetCommandLog().Length == 0, "Selection issued an authoritative order");
                Click(1); Click(2, shift: true); KeyInput(Key.M); Check(_armedAction == UnitActionKind.Move, "M arms move");
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right, Position = end });
                Check(_armedAction is null, "RMB cancels target mode");
                KeyInput(Key.A); Check(_armedAction == UnitActionKind.AttackMove, "A arms attack-move"); KeyInput(Key.Escape);
                Check(_armedAction is null && _selection.Count == 2, "Escape cancels mode without deselecting");
                KeyInput(Key.A);
                _pointer = Pixel(new(26 * 1024, 18 * 1024)); UpdateRtsCursor();
                Check(_rtsOverlay!.Cursor == RtsCursor.AttackMove, "Attack move on open ground must have its own cursor");
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = Pixel(new(26 * 1024, 18 * 1024)) });
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right, ShiftPressed = true, Position = Pixel(new(30 * 1024, 18 * 1024)) });
                _rtsCheck = 1; KeyInput(Key.N); return;
            }
            if (_rtsCheck == 1 && tick >= 1)
            {
                var log = _session!.GetCommandLog();
                Check(log.Length == 2 && log[0].Kind == CommandKind.AttackMove && log[0].Recipients!.Count == 2 &&
                    log[1].Kind == CommandKind.MoveSelected && log[1].Queued, "Input did not produce shared semantic actions");
                Check(_selectionPoses[new(1)].Order.QueuedCount == 1 && _selectionPoses[new(2)].Order.QueuedCount == 1, "Shift queue missing in the simulation");
                _pointer = Pixel(_selectionPoses[new(6)].Current); UpdateRtsCursor(); Check(_rtsOverlay!.Cursor == RtsCursor.Attack, "Enemy attack cursor");
                _pointer = Pixel(new(42 * 1024, 16 * 1024)); UpdateRtsCursor(); Check(_rtsOverlay.Cursor == RtsCursor.AdjustedMove, "Shore correction cursor");
                KeyInput(Key.A);
                Check(_rtsOverlay.Cursor == RtsCursor.AdjustedAttackMove, "Shore correction must preserve the attack-move cursor");
                KeyInput(Key.Escape);
                _pointer = new(-10000, -10000); UpdateRtsCursor(); Check(_rtsOverlay.Cursor == RtsCursor.BlockedMove, "Out-of-map move cursor");
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right, Position = _actionButtons[UnitActionKind.Stop].GetGlobalRect().GetCenter() });
                _actionButtons[UnitActionKind.Stop].EmitSignal(BaseButton.SignalName.Pressed);
                _rtsCheck = 2; KeyInput(Key.N); return;
            }
            if (_rtsCheck == 2 && tick >= 2)
            {
                Check(_selectionPoses[new(1)].Order.QueuedCount == 0 && _selectionPoses[new(1)].Previous == _selectionPoses[new(1)].Current, "UI Stop did not replace the queue");
                Check(_session!.GetCommandLog().Length == 3 && _session.GetCommandLog()[^1].Kind == CommandKind.Stop, "UI button bypassed action dispatch or mouse clicked through HUD");
                Check(_selectionRing!.Multimesh.VisibleInstanceCount == 2, "Multi-selection rings are not batched");
                KeyInput(Key.G);
                Check(_armedAction == UnitActionKind.Patrol, "G did not arm Patrol");
                _pointer = Pixel(new(26 * 1024, 18 * 1024)); UpdateRtsCursor();
                Check(_rtsOverlay!.Cursor == RtsCursor.Patrol, "Patrol must have its own cursor");
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = Pixel(new(26 * 1024, 18 * 1024)) });
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, ShiftPressed = true,
                    Position = Pixel(new(30 * 1024, 18 * 1024)) });
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right, ShiftPressed = true,
                    Position = Pixel(new(28 * 1024, 18 * 1024)) });
                _rtsCheck = 3; KeyInput(Key.N); return;
            }
            if (_rtsCheck == 3 && tick >= 3)
            {
                var log = _session!.GetCommandLog();
                Check(log.Length == 6 && log[3].Kind == CommandKind.Patrol && !log[3].Queued &&
                    log[4].Kind == CommandKind.Patrol && log[4].Queued && log[5].Kind == CommandKind.MoveSelected && log[5].Queued,
                    "Patrol targeting did not dispatch the initial point, appended point and queued successor");
                Check(_selectionPoses[new(1)].Order is { Kind: UnitActionKind.Patrol, QueuedCount: 1 } &&
                    _selectionPoses[new(2)].Order is { Kind: UnitActionKind.Patrol, QueuedCount: 1 },
                    "The simulation did not keep one patrol and one queued successor per group member");
                KeyInput(Key.F);
                Check(_armedAction == UnitActionKind.ForceFire, "F did not arm Force Fire");
                _pointer = Pixel(_selectionPoses[new(1)].Current);
                UpdateRtsCursor();
                Check(_rtsOverlay!.Cursor == RtsCursor.ForceFire, "Force Fire did not display its cursor over an ally");
                Click(1);
                _actionButtons[UnitActionKind.ForceFire].EmitSignal(BaseButton.SignalName.Pressed);
                _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, ShiftPressed = true,
                    Position = Pixel(new(30 * 1024, 18 * 1024)) });
                _rtsCheck = 4; KeyInput(Key.N); return;
            }
            if (_rtsCheck == 4 && tick >= 4)
            {
                var log = _session!.GetCommandLog();
                Check(log.Length == 8 && log[6].Kind == CommandKind.ForceFire && log[6].TargetEntity == new EntityId(1) &&
                    log[6].Recipients!.Count == 1 && log[7].Kind == CommandKind.ForceFire && log[7].TargetEntity == default && log[7].Queued,
                    "Force Fire did not send separate actor and ground orders");
                Check(_selectionPoses[new(2)].Order is { Kind: UnitActionKind.ForceFire, Target.Value: 1, QueuedCount: 1 },
                    "Force Fire actor order did not replace Patrol or keep its queued successor");
                _verificationDone = true; FinishRtsCapture();
            }
        }
        catch (Exception error) { GD.PushError(error.ToString()); _verificationDone = true; GetTree().Quit(1); }
        void Check(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
        void Click(uint id, bool shift = false, bool ctrl = false, bool doubleClick = false)
        {
            var point = Screen(_selectionPoses[new(id)]);
            _UnhandledInput(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = point, ShiftPressed = shift, CtrlPressed = ctrl, DoubleClick = doubleClick });
            _UnhandledInput(new InputEventMouseButton { Pressed = false, ButtonIndex = MouseButton.Left, Position = point, ShiftPressed = shift, CtrlPressed = ctrl });
        }
        Vector2 Pixel(WorldPosition p) => _camera!.UnprojectPosition(new(p.X / 1024f, 0, p.Y / 1024f));
        void KeyInput(Key key, bool ctrl = false, bool shift = false) => _UnhandledInput(new InputEventKey { Pressed = true, PhysicalKeycode = key, CtrlPressed = ctrl, ShiftPressed = shift });
    }
    private async void FinishRtsCapture()
    {
        try
        {
            if (_capturePath is not null && DisplayServer.GetName() != "headless")
            {
                _selection.Change(_displayPoses.Take(_displayCount).Where(p => p.Presentation.Owner == 1).Select(p => p.Id), SelectionChange.Replace);
                UpdateSelection(1); if (_label is not null) _label.Text = ShowcaseLabel(2);
                _pointer = _camera!.UnprojectPosition(new(42, 0, 16)); UpdateRtsCursor();
                var selectedPixels = _selection.Snapshot().Select(id => Screen(_selectionPoses[id])).ToArray();
                var a = new Vector2(selectedPixels.Min(p => p.X) - 25, selectedPixels.Min(p => p.Y) - 25);
                var b = new Vector2(selectedPixels.Max(p => p.X) + 25, selectedPixels.Max(p => p.Y) + 25);
                _rtsOverlay!.Marquee = new Rect2(a, b - a).Abs();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var path = Path.GetFullPath(_capturePath); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var image = GetViewport().GetTexture().GetImage();
                if (image.SavePng(path) != Error.Ok) throw new IOException("Could not capture RTS controls");
                _rtsOverlay.Marquee = null; _rtsOverlay.Pointer = GetViewport().GetVisibleRect().Size / 2;
                foreach (var cursor in new[] { RtsCursor.Select, RtsCursor.Move, RtsCursor.AdjustedMove, RtsCursor.Attack,
                    RtsCursor.AttackMove, RtsCursor.Patrol, RtsCursor.ForceFire, RtsCursor.BlockedMove })
                    for (int frame = 0; frame < 4; frame++)
                    {
                        _rtsOverlay.Cursor = cursor;
                        await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
                        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                        using var sample = GetViewport().GetTexture().GetImage();
                        if (sample.SavePng(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + $"-cursor-{cursor}-{frame}.png")) != Error.Ok)
                            throw new IOException("Could not capture cursor animation");
                    }
            }
            GD.Print("OPENRTS_RTS_CONTROLS:PASS click, shift, double-click, box, groups, ownership, target modes, queued action, cursor and UI button");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
