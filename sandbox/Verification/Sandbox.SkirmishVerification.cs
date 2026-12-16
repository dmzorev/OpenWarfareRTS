using System;
using System.Linq;
using System.IO;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private static void CheckSkirmish(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static readonly EntityId MinimapTruck = new(3);
    private static readonly Vector2 MinimapMove = new(25, 8), MinimapQueuedMove = new(34, 10), MinimapThirdMove = new(44, 13);
    private int _skirmishCheck;
    private long _skirmishBlueCredits, _skirmishRedCredits;
    private long _skirmishRallyTick;
    private void VerifyCameraPreferences()
    {
        var camera = _camera!;
        var start = camera.Transform;
        var center = Playfield().GetCenter();
        var focus = PlanarCamera.GroundPoint(camera, center)!.Value;
        var size = camera.Size;
        using var config = new ConfigFile();
        config.SetValue("camera", "wheel_sensitivity", 2);
        config.SetValue("camera", "zoom_to_cursor", false);
        config.SetValue("camera", "invert_wheel", true);
        config.SetValue("camera", "rotation_sensitivity", .5);
        config.SetValue("camera", "invert_rotation", true);
        config.SetValue("camera", "edge_width", 24);
        _cameraPreferences.Load(config);
        CheckSkirmish(EdgePanDirection(new(Playfield().Position.X + 20, center.Y)) == Vector2I.Left,
            "Custom edge band was ignored.");
        _pointer = center;
        using var wheel = new InputEventMouseButton
        {
            Pressed = true, Position = center + new Vector2(90, 40), ButtonIndex = MouseButton.WheelDown, Factor = .5f
        };
        _UnhandledInput(wheel);
        CheckSkirmish(Math.Abs(camera.Size - .8f * size) < .001f &&
            PlanarCamera.GroundPoint(camera, center)!.Value.DistanceTo(focus) < .001f,
            "Inverted fractional wheel input failed to zoom around the playfield center.");
        using var drag = new InputEventMouseMotion
        {
            Position = center, Relative = new(450, -100), ButtonMask = MouseButtonMask.Middle, ShiftPressed = true
        };
        _UnhandledInput(drag);
        CheckSkirmish(Math.Abs(camera.Basis.X.Dot(start.Basis.X)) < .001f &&
            camera.RotationDegrees.X is >= -80.01f and <= -54 &&
            PlanarCamera.GroundPoint(camera, center)!.Value.DistanceTo(focus) < .001f &&
            PanDirection(Vector2I.Right).Dot(camera.Basis.X) > .999f,
            "Orbit lost the center, tilt or screen-relative scrolling.");
        using var reset = new InputEventKey { Pressed = true, Keycode = Key.Home };
        _UnhandledInput(reset);
        CheckSkirmish(camera.Basis.IsEqualApprox(start.Basis) && Math.Abs(camera.Size - .8f * size) < .001f &&
            PlanarCamera.GroundPoint(camera, center)!.Value.DistanceTo(focus) < .001f,
            "Reset did not restore the initial view angle independently of zoom.");
        config.Clear();
        _cameraPreferences.Load(config);
        camera.Transform = start;
        camera.Size = size;
        GD.Print("OPENRTS_CAMERA:passed");
    }

    private void VerifyEventLog(FrameExchange.FrameLease frame)
    {
        var log = _eventLog!;
        var start = _camera!.Position;
        var building = frame.Poses.ToArray().First(p => p.Presentation.Owner == 1 && _catalog!.Units[p.UnitType].Footprint != null);
        var truck = frame.Poses.ToArray().Single(p => p.Id == MinimapTruck);
        var attack = new WorldEvent(1, WorldEventKind.Damaged, building.Id, building.Current, building.UnitType, Owner: 1);
        void Record(WorldEvent e) => log.Accept(e, 1, _catalog!, frame.TickRate);
        Button Row(int index) => (Button)FindChild($"MatchEvent{index}", owned: false);
        void ExpectCenter(WorldPosition point)
        {
            var center = GroundPoint(Playfield().GetCenter())!.Value;
            CheckSkirmish(new Vector2(center.X, center.Z).DistanceTo(new Vector2(point.X, point.Y) / WorldPosition.UnitsPerCell) < 0.01f,
                "Event did not focus the camera on its ground position.");
        }
        var audio = (AudioStreamPlayer)FindChild("MatchAnnouncement", owned: false);
        var radar = (Control)FindChild("AttackAlerts", owned: false);
        Record(attack with { Owner = 2 });
        log.Update(1, frame.TickRate);
        CheckSkirmish(!radar.Visible && audio.Stream == null, "Enemy damage leaked into match alerts.");
        CheckSkirmish(!log.JumpBack(), "Enemy damage leaked into the local log.");
        Record(attack);
        Record(attack with { Tick = 2 });
        Record(new(3, WorldEventKind.Damaged, truck.Id, truck.Current, truck.UnitType, Owner: 1));
        log.Update(3, frame.TickRate);
        CheckSkirmish(Row(0).Text.Contains("войска") && Row(1).Text.Contains("база") && !Row(2).Visible,
            "The log must distinguish base and unit alerts and combine repeated hits.");
        using var key = new InputEventKey { Keycode = Key.Space, Pressed = true };
        HandleRtsKey(key, Key.Space); ExpectCenter(truck.Current);
        HandleRtsKey(key, Key.Space); ExpectCenter(building.Current);
        HandleRtsKey(key, Key.Space); ExpectCenter(truck.Current);
        Row(1).EmitSignal(BaseButton.SignalName.Pressed); ExpectCenter(building.Current);
        CheckSkirmish(radar.Visible && audio.Playing && audio.Stream?.ResourceName == "BaseAttack", "Base attack alerts missing.");
        GD.Print($"OPENRTS_ANNOUNCEMENT: {audio.Stream?.ResourceName} {audio.Stream?.GetLength():F2}s");
        log.Ping("Ally", truck.Current);
        ulong now = Time.GetTicksMsec();
        log.Advance(now + 4100);
        CheckSkirmish(audio.Playing && audio.Stream?.ResourceName == "BaseAttack", "Ping interrupted a playing announcement after cooldown.");
        audio.Stop();
        log.Advance(now + 4200);
        CheckSkirmish(audio.Playing && audio.Stream?.ResourceName == "Ping", "Pending ping did not follow the announcement.");
        log.Advance(now + 5100);
        CheckSkirmish(!radar.Visible, "Attack highlight outlived its five-second window.");
        log.Clear();
        var loss = new WorldEvent(1, WorldEventKind.Destroyed, truck.Id, truck.Current, truck.UnitType, Owner: 1);
        for (int i = 0; i < 100; i++)
            Record(loss with { Entity = new((uint)(i + 1)), Position = new(truck.Current.X + i % 10 * 512, truck.Current.Y + i / 10 * 512) });
        log.Update(1, frame.TickRate);
        CheckSkirmish(Row(0).Text.EndsWith("×100") && !Row(1).Visible && audio.Playing && audio.Stream?.ResourceName == "UnitLost",
            "A hundred nearby casualties should produce one counted row and one announcement.");
        audio.Stop();
        log.Advance(Time.GetTicksMsec() + 4100);
        CheckSkirmish(!audio.Playing, "Duplicate announcements were queued.");
        log.Clear();
        using var config = new ConfigFile();
        config.SetValue("alerts", "event_seconds", 2);
        config.SetValue("alerts", "sound_seconds", 1);
        _alerts.Load(config);
        Record(loss);
        log.Update(1, frame.TickRate);
        audio.Stop();
        Record(loss with { Tick = 2 * frame.TickRate });
        Record(loss with { Tick = 2 * frame.TickRate, Position = new(truck.Current.X + 12 * 1024, truck.Current.Y) });
        Record(loss with { Tick = 2 * frame.TickRate + 1 });
        log.Update(2 * frame.TickRate + 1, frame.TickRate);
        CheckSkirmish(Row(2).Text.EndsWith("×2") && !Row(3).Visible && !audio.Playing, "Spatial, time or sound interval failed.");
        log.Advance(Time.GetTicksMsec() + 1100);
        CheckSkirmish(audio.Playing, "New local sound interval was not applied.");
        log.Clear();
        config.SetValue("alerts", "sound_seconds", 0);
        _alerts.Load(config);
        Record(attack);
        log.Update(1, frame.TickRate);
        CheckSkirmish(!audio.Playing && radar.Visible && Row(0).Visible, "Mute affected visual notifications.");
        config.Clear();
        _alerts.Load(config);
        log.Clear();
        for (int i = 0; i < 35; i++) log.Ping($"Ally{i}", new(20480 + i * 1024, 10240));
        HandleRtsKey(key, Key.Space); ExpectCenter(new(20480 + 34 * 1024, 10240));
        for (int i = 0; i < 31; i++) HandleRtsKey(key, Key.Space);
        CheckSkirmish(Row(3).Text.EndsWith("Ally3"), "History did not navigate to the oldest retained ping.");
        log.Clear();
        CheckSkirmish(!log.JumpBack() && !Row(0).IsVisibleInTree(), "Event log survived a reset.");
        _camera.Position = start;
        GD.Print("OPENRTS_EVENT_LOG:passed");
    }

    private void VerifySkirmish(FrameExchange.FrameLease frame)
    {
        if (_skirmishCheck >= 11) { VerifyQuickSelector(frame); return; }
        if (_skirmishCheck == 7)
        {
            if (frame.Tick <= _skirmishRallyTick || _verificationDone) return;
            var commands = _session!.GetCommandLog().Where(c => c.Tick == frame.Tick).ToArray();
            CheckSkirmish(commands.Length == 2 && commands[0].Kind == CommandKind.SetRally && commands[0].TargetEntity == MinimapTruck &&
                commands[0].Recipients!.Ids.SequenceEqual([new EntityId(1)]) && commands[1].Kind == CommandKind.Move &&
                commands[1].Recipients!.Ids.SequenceEqual([MinimapTruck]) &&
                frame.Poses.ToArray().Single(p => p.Id.Value == 1).RallyTarget == MinimapTruck,
                "Mixed selection did not assign the object to the producer and a move to the truck");
            int radar = _catalog!.Units.ToList().FindIndex(u => u.Id == "headquarters");
            var footprint = _catalog.Units[radar].Footprint!;
            WorldPosition RadarAt(int x) => new(x * 1024 + footprint.HalfWidth, 3 * 1024 + footprint.HalfHeight);
            _session.Submit(CommandKind.Spawn, RadarAt(6), unitType: radar, owner: 1);
            _session.Submit(CommandKind.Spawn, RadarAt(22), unitType: radar, owner: 1);
            _session.Submit(CommandKind.Spawn, RadarAt(54), unitType: radar, owner: 2);
            _selection.Change([], SelectionChange.Replace);
            RefreshSelection();
            _skirmishRallyTick = frame.Tick;
            _skirmishCheck = 8;
            _session.StepOnce();
            return;
        }
        if (_skirmishCheck is >= 8 and <= 10)
        {
            if (frame.Tick <= _skirmishRallyTick || _verificationDone) return;
            CheckSkirmish(_globalPanel!.Visible && _globalTiles.TryGetValue("satellite-recon", out _),
                "Satellite recon did not appear without a selection");
            var tile = _globalTiles["satellite-recon"];
            if (_skirmishCheck < 10)
            {
                int expected = 10 - _skirmishCheck;
                CheckSkirmish(!tile.Button.Disabled && tile.Badge.Text == $"×{expected}" &&
                    frame.AbilityCooldowns.Length == 2 - expected,
                    "Global HUD did not count ready local radars individually");
                tile.Button.EmitSignal(BaseButton.SignalName.Pressed);
                CheckSkirmish(_armedGlobal == "satellite-recon" && HasTargetingMode(), "Global tile did not arm targeting");
                var point = new WorldPosition(64512, (_skirmishCheck == 8 ? 12 : 23) * 1024);
                CheckSkirmish(HandleTargetClick(new() { ButtonIndex = MouseButton.Left, Pressed = true }, point, null, null) &&
                    _armedGlobal is null, "Map click did not cast satellite recon");
                _skirmishRallyTick = frame.Tick;
                _skirmishCheck++;
                _session!.StepOnce();
                return;
            }
            CheckSkirmish(tile.Button.Disabled && frame.AbilityCooldowns.Length == 2 &&
                tile.Badge.Text == ((frame.AbilityCooldowns[0].ReadyTick - frame.Tick) / (double)frame.TickRate)
                    .ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("ru")) + "с",
                "Global HUD did not display the shortest remaining cooldown");
            SpawnSelectorBuilding("barracks", 10, 8);
            SpawnSelectorBuilding("barracks", 26, 8);
            SpawnSelectorBuilding("factory", 34, 7);
            SpawnSelectorBuilding("airfield", 44, 8);
            SpawnSelectorBuilding("helipad", 60, 8);
            _skirmishRallyTick = frame.Tick;
            _skirmishCheck = 11;
            _session!.StepOnce();
            return;
        }
        if (_skirmishCheck == 0)
        {
            CheckSkirmish(frame.Poses.Length == 14 && frame.Players.Length == 3, "Skirmish players/objects not initialized");
            var players = frame.Players.ToArray();
            _skirmishBlueCredits = players.Single(p => p.Id == 1).Credits;
            _skirmishRedCredits = players.Single(p => p.Id == 2).Credits;
            VerifyCameraPreferences();
            VerifyEventLog(frame);
            VerifyRallyProjection();
            string emptyTruck = _manifest.Settings.Presentation.Camera == OpenWarfareRTS.Content.GameCamera.Isometric
                ? "Sprite_military-truck-cargo-empty" : "Sprite_supply-truck-empty";
            var empty = _sprites!.Node.GetNode<MultiMeshInstance3D>(emptyTruck).Multimesh;
            CheckSkirmish(empty.VisibleInstanceCount == 2, "Starting trucks did not use the empty sprite");
            CheckSkirmish(_rtsOverlay!.HealthBars.Count == 1, "Selected base has no world health bar");
            int panelLayer = _hud!.Radar.GetCanvasLayerNode().Layer;
            CheckSkirmish(_rtsOverlay.WorldAnnotations.GetCanvasLayerNode().Layer < panelLayer &&
                _rtsOverlay.GetCanvasLayerNode().Layer > panelLayer &&
                _hud!.Radar.GetThemeStylebox("panel") is StyleBoxFlat { BgColor.A: 1 },
                "The HUD must cover world annotations and keep the cursor visible");
            var window = new Rect2(-1200, 100, 960, 600);
            CheckSkirmish(PlanarCamera.EdgeDirection(new(-241, 400), window) == Vector2I.Right &&
                PlanarCamera.EdgeDirection(new(-241, 699), window) == new Vector2I(1, 1) &&
                PlanarCamera.EdgeDirection(new(-1199, 101), window) == new Vector2I(-1, -1) &&
                PlanarCamera.EdgeDirection(new(-1300, 50), window) == new Vector2I(-1, -1) &&
                PlanarCamera.EdgeDirection(new(-100, 400), window) == Vector2I.Right &&
                PlanarCamera.EdgeDirection(new(-500, 720), window) == Vector2I.Down &&
                PlanarCamera.EdgeDirection(new(-500, 550), window) == Vector2I.Zero,
                "The edge direction must extend outside an offset game window.");
            var hudEdge = Playfield().End - new Vector2(1, 4);
            var edgePanel = new Control { Position = hudEdge - Vector2.One * 8, Size = Vector2.One * 16 };
            _terminal!.AddChild(edgePanel);
            _rtsPanels.Add(edgePanel);
            CheckSkirmish(OverRtsPanel(hudEdge) && EdgePanDirection(hudEdge) == new Vector2I(1, 1),
                "The HUD must leave edge scrolling available.");
            _rtsPanels.Remove(edgePanel);
            edgePanel.QueueFree();
            VerifyMinimap(frame);
            ToggleMatchMenu();
            CheckSkirmish(_matchMenu!.Visible && _session!.IsPaused, "Match menu did not pause input and playback");
            ToggleMatchMenu();
            CheckSkirmish(!_matchMenu.Visible && _session!.IsPaused, "Closing menu lost the previous pause state");
            _selection.Change([], SelectionChange.Replace);
            RefreshSelection();
            UpdateTerminal(frame, 1);
            CheckSkirmish(!_hud!.Unit.Visible && !_hud!.BuildPanel.Visible && !_taskScroll!.Visible &&
                !OverRtsPanel(GetViewport().GetVisibleRect().End - new Vector2(20, 20)), "Empty HUD blocks still occupy the playfield");
            _selection.Change([new(1)], SelectionChange.Replace);
            RefreshSelection();
            CheckSkirmish(ProductionButton("truck").GetParent() == _terminalBuildCards && _actionButtons[UnitActionKind.Defend] is { Text: "", Icon: not null } &&
                _hud!.Stances.Buttons.Count == 5 && _hud.Stances.Buttons.Values.All(button => button is { Text: "", Icon: not null }),
                "Production and icon-only orders are missing from their own HUD blocks");
            for (int i = 0; i < 3; i++) ActivateCustom("truck", false, false);
            _selection.Change([new(5)], SelectionChange.Replace); RefreshSelection();
            CheckSkirmish(Controlled().Single().Value == 5 && CanIssue(UnitActionKind.Move), "Red player cannot be controlled");
            CheckSkirmish(HandleRtsKey(new InputEventKey(), Key.M) && _armedAction == UnitActionKind.Move &&
                !_actionButtons.ContainsKey(UnitActionKind.Move), "The M shortcut did not arm hidden movement");
            _actionButtons[UnitActionKind.Defend].EmitSignal(BaseButton.SignalName.Pressed);
            _hud!.Stances.Buttons[UnitStance.HoldFire].EmitSignal(BaseButton.SignalName.Pressed);
            CheckSkirmish(HandleRtsKey(new InputEventKey { AltPressed = true }, Key.F), "Alt+F did not request Return Fire");
            CheckSkirmish(_armedAction == UnitActionKind.Defend && _customButtons["capture"].GetParent() == _terminalActions,
                "The unit HUD did not arm Defend or separate abilities from production");
            ActivateCustom("capture", false, false);
            var target = frame.Poses.ToArray().Single(p => p.Id.Value == 9);
            CenterCamera(new Vector2(target.Current.X, target.Current.Y) / WorldPosition.UnitsPerCell);
            var before = GroundPoint(Playfield().GetCenter())!.Value;
            var panel = _customButtons["capture"];
            ToggleTerminalLayout();
            CheckSkirmish(!_rightHud && _armedCustom == "capture" && Controlled().Single().Value == 5 &&
                ReferenceEquals(panel, _customButtons["capture"]), "Layout switch reset selection, targeting or actions");
            CheckSkirmish(GroundPoint(Playfield().GetCenter())!.Value.DistanceTo(before) < 0.001f, "Layout switch moved the world focus");
            CheckSkirmish(_hud!.Production.Vertical && !_tasksRow!.Vertical &&
                _hud!.Resources.GetParent() == _hud!.BottomResources &&
                CommandPoint(_hud!.Radar.GetGlobalRect().GetCenter()) is null, "Bottom HUD has the wrong layout or accepts world targeting");
            ToggleTerminalLayout();
            CheckSkirmish(_rightHud && !DiagnosticsVisible, "Sidebar or hidden diagnostics did not restore");
            _pointer = Screen(target); UpdateRtsCursor();
            CheckSkirmish(_rtsOverlay!.CustomCursor == "capture", "Capture cursor unavailable");
            HandleCustomTarget(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true }, target.Current, target);
            _skirmishCheck = 1; _session!.StepOnce(); return;
        }
        if (_skirmishCheck == 1)
        {
            if (frame.Tick < 1) return;
            var minimapCommands = _session!.GetCommandLog().Where(c => c.Entity == MinimapTruck)
                .Select(c => (c.Kind, c.Position, c.Queued)).ToArray();
            var minimapOrder = frame.Poses.ToArray().Single(p => p.Id == MinimapTruck).Order;
            CheckSkirmish(minimapCommands.SequenceEqual([
                (CommandKind.Aim, FixedPoint(MinimapThirdMove), false),
                (CommandKind.Move, FixedPoint(MinimapMove), false),
                (CommandKind.Move, FixedPoint(MinimapMove), false),
                (CommandKind.Move, FixedPoint(MinimapQueuedMove), true),
                (CommandKind.Move, FixedPoint(MinimapThirdMove), true)
            ]) &&
                minimapOrder is { Kind: UnitActionKind.Move, QueuedCount: 2 },
                $"Minimap journal: {string.Join(", ", minimapCommands)}. Order: {minimapOrder.Kind}, queue: {minimapOrder.QueuedCount}");
            CheckSkirmish(frame.Poses.ToArray().Single(p => p.Id.Value == 5).Stance == UnitStance.ReturnFire,
                "The stance button or shortcut did not reach the simulation");
            var queue = frame.Tasks.ToArray().Where(t => t.Producer.Value == 1).ToArray();
            var players = frame.Players.ToArray();
            CheckSkirmish(queue.Length == 3 && queue.All(t => t.Payer == 1) &&
                players.Single(p => p.Id == 1).Credits == _skirmishBlueCredits - queue.Sum(t => t.Cost - t.UnpaidCost) &&
                players.Single(p => p.Id == 2).Credits == _skirmishRedCredits, "Production charged the wrong player");
            _selection.Change([new(1)], SelectionChange.Replace);
            RefreshSelection();
            var tenOrders = Enumerable.Range(0, 10).Select(index => queue[0] with { Id = 10000 + index }).ToArray();
            UpdateTerminalQueue(tenOrders);
            CheckSkirmish(_queue!.Buttons.Count == 2 && _queue!.Buttons[10001].Badge.Text == "×9",
                "Ten equal jobs must display one current job and nine waiting jobs");
            var recipeCount = _catalog!.Units[_activeType].Products.Count;
            tenOrders[5] = tenOrders[5] with { Product = (tenOrders[5].Product + 1) % recipeCount };
            UpdateTerminalQueue([]);
            UpdateTerminalQueue(tenOrders);
            CheckSkirmish(_queue!.Buttons.Count == 4 && _queue!.Buttons[10001].Badge.Text == "×4" &&
                _queue!.Buttons[10006].Badge.Text == "×4", "A different recipe must separate waiting stacks");
            UpdateCommandPanel(frame);
            var current = _queue!.Buttons[queue[0].Id];
            var pending = _queue!.Buttons[queue[1].Id];
            CheckSkirmish(_taskScroll!.Visible && _tasksRow!.Vertical && _tasksRow.GetChildren().SequenceEqual([current.Button, pending.Button]) &&
                current.Progress.Visible && !pending.Progress.Visible && pending.Badge.Text == "×2",
                "The active order and waiting stack must have different tiles");
            ToggleTerminalLayout();
            CheckSkirmish(!_tasksRow!.Vertical && ReferenceEquals(_queue!.Buttons[queue[1].Id].Button, pending.Button),
                "Changing the HUD must turn the same queue into a horizontal row");
            ToggleTerminalLayout();
            pending.Button.EmitSignal(Control.SignalName.GuiInput,
                new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right });
            CheckSkirmish(frame.Poses.ToArray().Single(p => p.Id.Value == 5).Order.Kind == UnitActionKind.Capture, "Capture button did not issue a simulation action");
            _selection.Change([new(2), new(5)], SelectionChange.Replace); RefreshSelection();
            CheckSkirmish(Controlled().Length == 2 && CanIssue(UnitActionKind.Move), "Mixed player control failed");
            CheckSkirmish(!HandleBuildingKey("lab-place"), "Skirmish allowed free editor construction");

            void Place(int builder, Key key, params WorldPosition[] sites)
            {
                _selection.Change([new((uint)builder)], SelectionChange.Replace);
                RefreshSelection();
                UpdateConstructionView(frame);
                CheckSkirmish(HandleRtsKey(new InputEventKey(), key) && _sitePlacement is not null, "Construction hotkey did not arm placement");
                var placement = _sitePlacement;
                ToggleTerminalLayout();
                CheckSkirmish(_sitePlacement == placement, "Layout switch reset construction placement");
                ToggleTerminalLayout();
                for (int i = 0; i < sites.Length; i++)
                {
                    var site = sites[i];
                    CenterCamera(new Vector2(site.X, site.Y) / WorldPosition.UnitsPerCell);
                    var start = Pixel(site);
                    _pointer = start;
                    if (builder == 2 && i == 0)
                        CheckSkirmish(HandleRtsKey(new InputEventKey(), Key.Bracketright) && BuildingPreview()?.QuarterTurns == 1,
                            "The bracket key did not rotate the preview");
                    HandleShowcaseClick(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = start });
                    CheckSkirmish(_placementDrag is not null, "Mouse down did not pin the placement anchor");
                    var end = start;
                    if (builder == 2 && i == 1)
                    {
                        var east = Pixel(site with { X = site.X + 3072 });
                        _Input(new InputEventMouseMotion { Position = east, ButtonMask = MouseButtonMask.Left });
                        CheckSkirmish(BuildingPreview() is { QuarterTurns: 3 }, "Dragging east did not turn the exit east");
                        end = Pixel(site with { Y = site.Y + 3072 });
                        _Input(new InputEventMouseMotion { Position = end, ButtonMask = MouseButtonMask.Left });
                        CheckSkirmish(BuildingPreview() is { QuarterTurns: 0 } drag && drag.Position == PlacementPoint(site, placement!.Value.Type),
                            "Dragging south did not point the exit south at the pinned anchor");
                    }
                    _Input(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = end, ShiftPressed = true });
                    CheckSkirmish(_sitePlacement is not null && _placementDrag is null, "Shift did not keep construction placement armed");
                }

                Vector2 Pixel(WorldPosition point) => _camera!.UnprojectPosition(
                    new(point.X / 1024f, 0, point.Y / 1024f));
            }
            Place(2, Key.E, new(24 * 1024 + 512, 25 * 1024), new(27 * 1024 + 512, 30 * 1024));
            Place(5, Key.E, new WorldPosition(61 * 1024 + 512, 37 * 1024));
            _skirmishCheck = 2; _session!.StepOnce(); return;
        }
        if (_skirmishCheck == 2)
        {
            if (frame.Tick < 2) return;
            var activeTask = frame.Tasks.ToArray().Single(t => t.Producer.Value == 1);
            var tasksClicked = _session!.GetCommandLog().Where(c => c.Kind == CommandKind.CancelTasks).Select(c => c.TaskId);
            CheckSkirmish(tasksClicked.SequenceEqual([activeTask.Id + 2, activeTask.Id + 1]), "Cancel stack did not preserve the active task");
            CheckSkirmish(frame.ConstructionProjects.Length == 3 && _visibleProjects.Length == 1 && _visibleProjects[0].Owner == 2,
                $"Red project visibility is wrong: total={frame.ConstructionProjects.Length}, visible={_visibleProjects.Length}, notice={_notice}");
            var engineer = frame.Poses.ToArray().Single(p => p.Id.Value == 2);
            CheckSkirmish(engineer.Order.Kind == UnitActionKind.Build && engineer.Order.QueuedCount == 1, "Shift did not queue construction orders");
            _selection.Change([new(1)], SelectionChange.Replace); RefreshSelection();
            UpdateConstructionView(frame);
            CheckSkirmish(_visibleProjects.Length == 2 && _visibleProjects.All(p => p.Owner == 1), "Blue can see an enemy project");
            CheckSkirmish(_visibleProjects.Select(p => p.QuarterTurns).SequenceEqual([1, 0]),
                "The keyboard and drag rotations did not reach the authoritative blueprints");
            UpdateFootprintPreview();
            CheckSkirmish(!_footprintView!.Node.GetNode<MeshInstance3D>("ConstructionRange").Visible, "Supply Center still has a construction radius");
            var project = _visibleProjects[0];
            CheckSkirmish(PickProject(project.Position)?.Id == project.Id, "Construction ghost is not selectable");
            _sprites!.Apply(frame.Poses, 1, frame.Tick, frame.TickRate, frame.Weapons);
            int sprites = _sprites.SpriteCount;
            _sprites.Apply(frame.Poses, 1, frame.Tick, frame.TickRate, frame.Weapons, _visibleProjects);
            CheckSkirmish(_sprites.SpriteCount > sprites, "Construction ghosts did not enter sprite batches");
            SelectProject(project);
            CheckSkirmish(_cancelProject!.Visible && HandleRtsKey(new InputEventKey(), Key.Delete), "Selected project has no cancel action");
            _skirmishCheck = 3; _session!.StepOnce(); return;
        }
        var mine = frame.Poses.ToArray().Single(p => p.Id.Value == 7);
        if (_skirmishCheck == 3)
        {
            if (frame.Tick < 3) return;
            CheckSkirmish(frame.ConstructionProjects.Length == 2 && _visibleProjects.Length == 1, "Cancel action did not remove the selected project");
            _selection.Change([new(2)], SelectionChange.Replace);
            RefreshSelection();
            CenterCamera(new Vector2(mine.Current.X, mine.Current.Y) / WorldPosition.UnitsPerCell);
            _selection.Change([mine.Id], SelectionChange.Replace);
            RefreshSelection();
            UpdateCommandPanel(frame);
            CheckSkirmish(_upgradeButtons.TryGetValue("owned", out var upgradeButton) && !upgradeButton.Disabled,
                "Selecting a neutral mine did not offer its upgrade");
            ActivateUpgrade(_catalog!.Units[mine.UnitType].DefaultUpgrade!);
            _selection.Change([new(2)], SelectionChange.Replace);
            RefreshSelection();
            _pointer = Screen(mine);
            UpdateRtsCursor();
            CheckSkirmish(UpgradePreview() is { Id.Value: 7, Upgrade: "owned" } && _rtsOverlay!.CustomCursor == "upgrade", "Mine preview or cursor is missing");
            CheckSkirmish(TryContextUpgrade(mine), "Default upgrade command was not issued");
            _skirmishCheck = 4;
            _session!.StepOnce();
            return;
        }
        if (_skirmishCheck == 4)
        {
            if (frame.Tick < 4) return;
            CheckSkirmish(mine.Upgrade is { Payer: 1, Work: 0 } && _visibleProjects.Any(p => p.Id == mine.Id),
                "Clicking the mine did not create an owner-visible blueprint on the existing entity");
            _skirmishCheck = 5;
            for (int i = 4; i < 135; i++) _session!.StepOnce();
            return;
        }
        if (_skirmishCheck == 5)
        {
            if (frame.Tick < 135) return;
            if (!mine.Upgrade.Active && frame.Tick < 300) { _session!.StepOnce(); return; }
            CheckSkirmish(mine.Upgrade.Active && mine.Presentation.Owner == 1 && _rtsOverlay!.UpgradeBars.Count > 0,
                "Mine work did not switch ownership or publish visible progress");
            _skirmishCheck = 6;
            for (long i = frame.Tick; i < 650; i++) _session!.StepOnce();
            return;
        }
        if (frame.Tick < 650) return;
        CheckSkirmish(mine.Presentation.Owner == 1 && mine.Upgrade.Completed == "owned" &&
            frame.Poses.ToArray().Any(p => p.Id.Value > 14 && _catalog!.Units[p.UnitType].Supply?.Role == SupplyRole.Truck),
            "Mine upgrade or truck production did not complete in the live match");
        var oil = frame.Poses.ToArray().Single(p => p.Id.Value == 9);
        CenterCamera(new Vector2(oil.Current.X, oil.Current.Y) / WorldPosition.UnitsPerCell);
        UpdateHealthBars(1, Playfield());
        CheckSkirmish(oil.Capture is { Owner: 2, Progress: > 0, Duration: > 0 } &&
            !_selection.Contains(oil.Id) && !_selection.Contains(new(5)) &&
            _rtsOverlay!.CaptureBars.Any(bar => bar.Color == TeamMarkerColor(2) &&
                Mathf.IsEqualApprox(bar.Fraction, oil.Capture.Progress / (float)oil.Capture.Duration)),
            "The capture bar is missing without selecting the target or engineer");
        _selection.Change([new(1), MinimapTruck], SelectionChange.Replace);
        RefreshSelection();
        var rallyTarget = _selectionPoses[MinimapTruck];
        CenterCamera(new Vector2(rallyTarget.Current.X, rallyTarget.Current.Y) / WorldPosition.UnitsPerCell);
        HandleShowcaseClick(new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = Screen(rallyTarget) });
        _skirmishRallyTick = frame.Tick;
        _skirmishCheck = 7;
        _session!.StepOnce();
    }

    private static WorldPosition FixedPoint(Vector2 point) =>
        new((int)point.X * WorldPosition.UnitsPerCell, (int)point.Y * WorldPosition.UnitsPerCell);

    private void VerifyMinimap(FrameExchange.FrameLease frame)
    {
        var minimap = _minimap!;
        var (map, view) = minimap.Layout();
        bool isometric = _manifest.Settings.Presentation.Camera == OpenWarfareRTS.Content.GameCamera.Isometric;
        CheckSkirmish(isometric ? map.X.X > 0 && map.Y.X < 0 && map.X.Y > 0 && map.Y.Y > 0 :
            Mathf.IsZeroApprox(map.X.Y) && Mathf.IsZeroApprox(map.Y.X), "Minimap map axes do not match the camera");
        CheckSkirmish(Mathf.IsEqualApprox(view.Size.Aspect(), Playfield().Size.Aspect()), "Minimap view did not preserve the screen aspect ratio");

        _selection.Change([MinimapTruck], SelectionChange.Replace);
        RefreshSelection();
        var destination = new Vector2(60, 18);
        Click(map * destination);
        var focus = GroundPoint(Playfield().GetCenter())!.Value;
        CheckSkirmish(new Vector2(focus.X, focus.Z).DistanceTo(destination) < 0.001f, "Minimap single click did not move to the projected coordinates");

        float zoom = _camera!.Size;
        _camera.Size *= 1.25f;
        UpdateTerminal(frame, 1);
        var (zoomedMap, zoomedView) = minimap.Layout();
        CheckSkirmish(zoomedView.GetCenter().DistanceTo(zoomedMap * destination) < 0.001f &&
            Mathf.IsEqualApprox(zoomedView.Size.X, view.Size.X * 1.25f) &&
            zoomedMap.Origin.DistanceTo(map.Origin) < 0.001f, "Minimap outline did not follow pan and zoom independently of the map");
        _camera.Size = zoom;
        UpdateTerminal(frame, 1);

        if (isometric) Click(Vector2.One, MouseButton.Right);
        Click(map * MinimapThirdMove, modifier: KeyModifierMask.MaskAlt);
        CheckSkirmish(((Button)FindChild("MatchEvent0", owned: false)).Text.Contains("Ваша метка"),
            "Alt+left click on the minimap did not register a local event.");
        Click(map * MinimapThirdMove, MouseButton.Right, KeyModifierMask.MaskAlt);
        Click(map * MinimapMove, modifier: KeyModifierMask.MaskMeta);
        Click(map * MinimapMove, modifier: KeyModifierMask.MaskCtrl);
        Click(map * MinimapQueuedMove, modifier: KeyModifierMask.MaskShift);
        Click(map * MinimapThirdMove, MouseButton.Right, KeyModifierMask.MaskShift);
        CheckSkirmish(GroundPoint(Playfield().GetCenter())!.Value.DistanceTo(focus) < 0.001f, "Minimap orders moved the camera");
        _selection.Change([new(1)], SelectionChange.Replace);
        RefreshSelection();

        void Click(Vector2 local, MouseButton button = MouseButton.Left, KeyModifierMask modifier = 0)
        {
            foreach (bool pressed in new[] { true, false })
                GetViewport().PushInput(new InputEventMouseButton
                {
                    Position = minimap.GetGlobalRect().Position + local, ButtonIndex = button, Pressed = pressed,
                    ShiftPressed = modifier == KeyModifierMask.MaskShift, AltPressed = modifier == KeyModifierMask.MaskAlt,
                    CtrlPressed = modifier == KeyModifierMask.MaskCtrl, MetaPressed = modifier == KeyModifierMask.MaskMeta
                }, inLocalCoords: true);
        }
    }

    private void VerifyRallyProjection()
    {
        var producer = _selectionPoses[new(1)];
        var target = producer.Current with { X = producer.Current.X + 4096, Y = producer.Current.Y + 4096 };
        _selectionPoses[new(1)] = producer with { HasRally = true, Rally = target };
        float previousAlpha = _displayAlpha;
        _displayAlpha = 0.1f; UpdateRtsCursor();
        var first = _rtsOverlay!.Rally;
        _displayAlpha = 0.9f; UpdateRtsCursor();
        CheckSkirmish(first.HasValue && first == _rtsOverlay.Rally && _rtsOverlay.RallyExit.HasValue &&
            _rtsOverlay.RallyExit != first, "The rally flag interpolated from its building or has no exit line");
        _selectionPoses[new(1)] = producer;
        _displayAlpha = previousAlpha;
    }

    private async void CaptureTerminal()
    {
        try
        {
            _selection.Change([new(1)], SelectionChange.Replace);
            RefreshSelection();
            ActivateCustom("truck", false, true);
            _session!.StepOnce();
            var yard = Selected()!.Value.Current;
            CenterCamera(new Vector2(yard.X, yard.Y) / WorldPosition.UnitsPerCell);
            var directory = Path.GetFullPath(_capturePath!);
            Directory.CreateDirectory(directory);
            _verificationDone = false;
            _skirmishCheck = 7;
            for (int i = 0; i < 60 && _queue!.Buttons.Count == 0; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            CheckSkirmish(_queue!.Buttons.Count > 0, "The production queue could not be captured");
            foreach (var name in new[] { "terminal-right.png", "terminal-bottom.png" })
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                RenderingServer.ForceDraw(false);
                using var image = GetViewport().GetTexture().GetImage();
                if (image.SavePng(Path.Combine(directory, name)) != Error.Ok)
                    throw new IOException("Failed to capture terminal HUD.");
                if (_rightHud) ToggleTerminalLayout();
            }
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
