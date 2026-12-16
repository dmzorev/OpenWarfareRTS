using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Content;
using DeclarativeContent;

public partial class Sandbox
{
    private int _actionsCheck, _grenadeWindupDelay; private bool _checkingActions; private EntityId _firstSite, _secondSite;
    private async void VerifyActions(FrameExchange.FrameLease lease)
    {
        if (_checkingActions) return; _checkingActions = true;
        try
        {
            long tick = lease.Tick - _grenadeWindupDelay; if (_label is not null) _label.Text = ShowcaseLabel(lease.Tick); var tasks = lease.Tasks.ToArray(); var poses = lease.Poses.ToArray();
            if (_actionsCheck == 0)
            {
                Check(tick == 0 && _session!.IsPaused, "Action fixture must start paused");
                Check(_globalTiles.TryGetValue("satellite-recon", out var recon) && recon.Badge.Text == "×1",
                    "The starting radar did not add its action to the showcase panel");
                SelectTypes(12, 16, 3, 1); Check(_panelTypes.Length == 4 && _catalog!.Presentations[_activeType].Actions!.Count > 0, "Custom types did not sort first");
                int first = _activeType; HandleRtsKey(new InputEventKey(), Key.Tab); Check(_activeType != first, "Tab did not cycle types");
                HandleRtsKey(new InputEventKey { ShiftPressed = true }, Key.Tab); Check(_activeType == first, "Shift+Tab did not cycle backwards");
                _typeRow!.GetChildren().OfType<Button>().Last().EmitSignal(BaseButton.SignalName.Pressed); Check(_activeType == _panelTypes[^1], "Clicking a type did not switch its panel");
                SelectTypes(12);
                var engineerPoint = Pixel(poses.Single(p => p.Id.Value == 16).Current);
                HandleShowcaseClick(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = engineerPoint });
                HandleShowcaseClick(new InputEventMouseButton { Pressed = false, ButtonIndex = MouseButton.Left, Position = engineerPoint });
                Check(_activeType == poses.Single(p => p.Id.Value == 16).UnitType && _customButtons.ContainsKey("repair"),
                    "A same-frame selection left the previous action panel active");
                ClickAction("repair");
                Check(_armedCustom == "repair", "The selected engineer's repair button did not arm targeting");
                SelectTypes(12);
                var original = _catalog!;
                _catalog = _manifest.LoadUnits(_manifest.Rules.Select(rule => rule with
                {
                    Text = rule.Text.Replace("Cursor: grenade,", "Shortcut: attack-move, Cursor: grenade,", StringComparison.Ordinal)
                }));
                Check(_catalog.Presentations.Any(unit => unit.Actions?.Any(binding => binding.Id == "grenade" && binding.Shortcut == "attack-move") == true),
                    "The fixture did not assign A to the grenade ability");
                Check(_catalog.Summary == original.Summary, "Hotkey changed gameplay content");
                _panelRevision = -1; RefreshSelection();
                HandleRtsKey(new InputEventKey(), Key.A); Check(_armedCustom == "grenade" && _armedAction is null, "Custom A lost to standard attack-move");
                _catalog = original; _panelRevision = -1; RefreshSelection();
                ClickAction("grenade", right: true); HandleRtsKey(new InputEventKey(), Key.Q);
                _pointer = Pixel(new(11 * 1024, 32 * 1024)); UpdateRtsCursor(); Check(_rtsOverlay!.CustomCursor == "grenade", "Custom cursor was not registered");
                HandleShowcaseClick(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = _pointer });
                _actionsCheck = 1; Steps(5); return;
            }
            if (_actionsCheck == 1 && tick >= 5)
            {
                var weapon = AbilityPose(new(12), "grenade");
                if (weapon is { AutoCast: true, Busy: true, ReadyTick: 0 } && _grenadeWindupDelay < 40)
                {
                    Check(_customButtons["grenade"].Text.Contains("Занято", StringComparison.Ordinal),
                        "The action tile considered an ongoing grenade throw ready");
                    _grenadeWindupDelay++;
                    Steps(1);
                    return;
                }
                Check(weapon is { AutoCast: true } && weapon.Value.ReadyTick > lease.Tick &&
                    _cooldowns["grenade"].Value > 0 && _customButtons["grenade"].Text.Contains("с", StringComparison.Ordinal),
                    "Cooldown/autocast feedback missing");
                HandleRtsKey(new InputEventKey(), Key.Q); _pointer = Pixel(new(11 * 1024, 32 * 1024)); UpdateRtsCursor();
                await CaptureActions("actions-grenade.png"); _armedCustom = null;
                SelectTypes(2); ClickAction("rifleman", shift: true); ClickAction("rocketeer", right: true, shift: true);
                HandleShowcaseClick(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right, Position = Pixel(new(47 * 1024, 18 * 1024)) });
                _actionsCheck = 2; Steps(1); return;
            }
            if (_actionsCheck == 2 && tick >= 6)
            {
                Check(tasks.Count(t => t.Producer.Value == 2) == 10 && tasks.Count(t => t.Producer.Value == 2 && t.Repeat) == 5 && _taskButtons.Count == 2, "Shift/renewed orders did not form two stacks");
                Check(poses.Single(p => p.Id.Value == 2).HasRally, "RMB did not set building rally");
                await CaptureActions("actions-production-queue.png");
                ClickStack("rifleman", false, false); ClickStack("rifleman", false, true); ClickStack("rocketeer", true, false);
                ClickAction("rifleman"); SelectTypes(5); ClickAction("engineer"); SelectTypes(16); ClickAction("site-power");
                var shift = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, ShiftPressed = true };
                HandleConstructionClick(shift, new(23 * 1024, 30 * 1024), null);
                Check(_sitePlacement is not null, "Shift left construction placement mode");
                HandleConstructionClick(shift, new(23 * 1024, 28 * 1024), null);
                Check(_sitePlacement is not null, "Second Shift click left placement mode");
                _actionsCheck = 3; Steps(1); return;
            }
            if (_actionsCheck == 3 && tick >= 7)
            {
                Check(tasks.Count(t => t.Producer.Value == 2) == 1 && tasks.Count(t => t.Producer.Value == 5) == 1,
                    "Stack removal or engineer queue failed");
                _firstSite = poses.Single(p => p.Construction.Active).Id;
                _secondSite = lease.ConstructionProjects.ToArray().Single().Id;
                Check(_firstSite.Value < _secondSite.Value && poses.Single(p => p.Id.Value == 16).Order.QueuedCount == 1,
                    "The engineer did not keep the second Shift placement in the queue");
                _actionsCheck = 4; Steps(130); return;
            }
            if (_actionsCheck == 4 && tick >= 137)
            {
                var rally = poses.Single(p => p.Id.Value == 2).Rally;
                Check(poses.Any(p => p.Id.Value > 28 && p.Order.Destination == rally), "Unit production/rally failed");
                Check(!poses.Single(p => p.Id == _firstSite).Construction.Active &&
                    (poses.Any(p => p.Id == _secondSite && p.Construction.Active) ||
                        lease.ConstructionProjects.ToArray().Any(p => p.Id == _secondSite)), "The second site did not follow the first");
                await CaptureActions("actions-building-started.png");
                _actionsCheck = 6; Steps(160); return;
            }
            if (_actionsCheck == 6 && tick >= 297)
            {
                Check(!poses.Single(p => p.Id == _secondSite).Construction.Active, "The second site did not complete");
                await CaptureActions("actions-building-complete.png");
                var commands = _session!.GetCommandLog();
                Check(commands.Count(c => c.Kind == CommandKind.UseAbility) == 1 &&
                    commands.Count(c => c.Kind == CommandKind.PlanConstruction && c.Queued) == 2,
                    "UI actions did not share the command journal");
                SpawnTransportFixture();
                _actionsCheck = 7; Steps(1); return;
            }
            if (_actionsCheck == 7 && tick >= 298)
            {
                for (int i = 0; i < 2; i++)
                {
                    var site = TransportSite(i);
                    var passengers = poses.Where(p => p.Current == site with { X = site.X - 768 } ||
                        p.Current == site with { Y = site.Y + 768 } ||
                        p.Current == site with { X = site.X + 768 } ||
                        i == 0 && p.Current == site with { Y = site.Y - 768 }).Select(p => p.Id.Value).ToArray();
                    SelectTypes(passengers);
                    _pointer = Pixel(site); UpdateRtsCursor();
                    Check(_rtsOverlay!.Cursor == OpenWarfareRTS.Godot.Controls.RtsCursor.Enter, "Missing boarding cursor");
                    HandleShowcaseClick(new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right, Position = _pointer });
                }
                _actionsCheck = 8; Steps(1); return;
            }
            if (_actionsCheck == 8 && tick >= 299)
            {
                Check(_transport.Passengers.Count == 7 && _transport.Carriers.Count() == 2, "Contextual right click did not board the passengers");
                Check(!_actionButtons.ContainsKey(UnitActionKind.Enter), "Enter still occupies a command slot");
                SelectTypes(_transport.Carriers.Select(id => id.Value).ToArray());
                var tile = CargoTile("×4");
                Check(_cargoPanel!.Row.GetChildren().Select(column => column.GetChildCount()).SequenceEqual([3, 1]) &&
                    tile.CustomMinimumSize.X == tile.CustomMinimumSize.Y,
                    "Four passenger types did not use three squares in the first column and one in the second");
                Check(_quickOrders[UnitActionKind.UnloadAt].Button.GetParent() == _customRow && _quickOrders[UnitActionKind.UnloadAt].Button.Visible &&
                    HandleRtsKey(new InputEventKey(), Key.Q) && _armedAction == UnitActionKind.UnloadAt,
                    "Q did not arm unloading from the quick actions");
                HandleRtsKey(new InputEventKey(), Key.Escape);
                tile.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left });
                _actionsCheck = 9; Steps(1); return;
            }
            if (_actionsCheck == 9 && tick >= 300)
            {
                Check(_transport.Passengers.Count == 6 && _transport.Carriers.Count() == 2, "Left click did not unload just one passenger");
                CargoTile("×3").EmitSignal(Control.SignalName.GuiInput,
                    new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right });
                _actionsCheck = 10; Steps(1); return;
            }
            if (_actionsCheck == 10 && tick >= 301)
            {
                Check(_transport.Passengers.Count == 3 && _transport.Passengers.All(p => _catalog!.Units[p.UnitType].Id != "rifleman"),
                    "Right click did not unload only the chosen type across both carriers");
                _quickOrders[UnitActionKind.UnloadAt].Button.EmitSignal(Control.SignalName.GuiInput,
                    new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, DoubleClick = true });
                _actionsCheck = 11; Steps(1); return;
            }
            if (_actionsCheck == 11 && tick >= 302)
            {
                Check(_transport.Passengers.Count == 0 && !_cargoPanel!.Scroll.Visible && !_quickOrders[UnitActionKind.UnloadAt].Button.Visible,
                    "Empty carriers did not hide the cargo strip and unloading button");
                SelectTypes(3);
                UpdateCommandPanel(lease);
                Check(ProductionButton("tank").Disabled && !_upgradeButtons["heavy"].Disabled, "Factory upgrade or locked product is missing");
                _upgradeButtons["heavy"].EmitSignal(BaseButton.SignalName.Pressed);
                _actionsCheck = 12; Steps(4); return;
            }
            if (_actionsCheck == 12 && tick >= 306)
            {
                var factory = poses.Single(p => p.Id.Value == 3);
                Check(factory.Upgrade is { Project: "heavy", Work: 4 } && ProductionButton("tank").Disabled, "Factory did not show its active upgrade");
                _actionsCheck = 13; Steps(175); return;
            }
            if (_actionsCheck == 13 && tick >= 481)
            {
                Check(poses.Single(p => p.Id.Value == 3).Upgrade.Completed == "heavy" &&
                    !ProductionButton("tank").Disabled && !ProductionButton("mixed-tank").Disabled, "Factory recipes stayed locked");
                var apc = poses.Single(p => _catalog!.Units[p.UnitType].Id == "medium-apc");
                SelectTypes(apc.Id.Value);
                UpdateCommandPanel(lease);
                Check(_upgradeButtons.TryGetValue("firing-ports", out var firingPorts) && !firingPorts.Disabled &&
                    _upgradeButtons.ContainsKey("cannon"), "Supported APC variants are missing");
                firingPorts!.EmitSignal(BaseButton.SignalName.Pressed);
                // Earlier builders are across the map, outside the automatic support radius.
                _session!.Submit(CommandKind.Spawn, apc.Current with { X = apc.Current.X + 2048 },
                    unitType: _catalog!.Units.ToList().FindIndex(u => u.Id == "construction-engineer"), owner: 1);
                _actionsCheck = 14; Steps(270); return;
            }
            if (_actionsCheck == 14 && tick >= 751)
            {
                var apc = poses.Single(p => _catalog!.Units[p.UnitType].Id == "medium-apc");
                Check(apc.Upgrade.Completed == "firing-ports", $"An engineer did not complete the selected APC variant: {apc.Upgrade}");
                var ids = _catalog!.Units.ToList();
                foreach (var (name, x) in new[] { ("fighter", 14), ("tiltrotor", 18), ("engineering-tiltrotor", 22) })
                {
                    int type = ids.FindIndex(u => u.Id == name);
                    _session!.Submit(CommandKind.Spawn, new(x * 1024, 20 * 1024, ids[type].Flight!.CruiseAltitude),
                        unitType: type, owner: 1);
                }
                _actionsCheck = 15; Steps(1); return;
            }
            if (_actionsCheck == 15 && tick >= 752)
            {
                var aircraft = poses.Where(p => _catalog!.Units[p.UnitType].Id is "fighter" or "tiltrotor" or "engineering-tiltrotor").ToArray();
                Check(aircraft.Length == 3, "Mixed aircraft fixture did not spawn");
                SelectTypes([.. aircraft.Select(p => p.Id.Value), 16]);
                var quick = _quickOrders[UnitActionKind.ReturnToBase];
                Check(quick.Button.Visible && quick.Button.GetParent() == _customRow && quick.Badge.Text == "Q" &&
                    !_actionButtons.ContainsKey(UnitActionKind.ReturnToBase) &&
                    _quickOrders[UnitActionKind.Land].Badge.Text == "W",
                    "Common air orders did not move to distinct quick-action slots");
                ClickAction("build", right: true);
                Check(HandleRtsKey(new InputEventKey(), Key.W) && _armedAction == UnitActionKind.Land,
                    "The landing hotkey did not arm landing");
                Check(HandleRtsKey(new InputEventKey(), Key.Q) && _armedAction is null,
                    "Return to base did not replace the targeting mode");
                _actionsCheck = 16; Steps(1); return;
            }
            if (_actionsCheck == 16 && tick >= 753)
            {
                var commands = _session!.GetCommandLog();
                var command = commands.Last();
                var sharedBuild = commands.Single(c => c.Kind == CommandKind.SetAutoCast && c.Action == "build");
                var flyingEngineer = poses.Single(p => _catalog!.Units[p.UnitType].Id == "engineering-tiltrotor");
                Check(sharedBuild.Recipients is { Count: 2 } engineers && engineers.Ids.Contains(new EntityId(16)) &&
                    engineers.Ids.Contains(flyingEngineer.Id), "The shared construction action did not reach both engineer types");
                Check(command.Kind == CommandKind.ReturnToBase && command.Recipients is { Count: 3 } group &&
                    group.Ids.ToArray().All(id => _catalog!.Units[poses.Single(p => p.Id == id).UnitType].Flight is not null),
                    "One common air order did not reach all eligible types");
                GD.Print("OPENRTS_ACTIONS:PASS command panel, cargo columns, common air orders, production and upgrades");
                _verificationDone = true; GetTree().Quit();
            }
        }
        catch (Exception error) { _verificationDone = true; GD.PushError(error.ToString()); GetTree().Quit(1); }
        finally { _checkingActions = false; }
        static WorldPosition TransportSite(int i) => new((30 + i * 5) * 1024, 32 * 1024);
        void SpawnTransportFixture()
        {
            int apc = _catalog!.Units.ToList().FindIndex(u => u.Id == "apc-mg");
            int infantry = _catalog.Units.ToList().FindIndex(u => u.Id == "rifleman");
            int rocketeer = _catalog.Units.ToList().FindIndex(u => u.Id == "rocketeer");
            int sniper = _catalog.Units.ToList().FindIndex(u => u.Id == "sniper");
            int engineer = _catalog.Units.ToList().FindIndex(u => u.Id == "uav-operator");
            for (int i = 0; i < 2; i++)
            {
                var site = TransportSite(i);
                _session!.Submit(CommandKind.Spawn, site, unitType: apc, owner: 1);
                _session.Submit(CommandKind.Spawn, site with { X = site.X - 768 }, unitType: infantry, owner: 1);
                _session.Submit(CommandKind.Spawn, site with { Y = site.Y + 768 }, unitType: infantry, owner: 1);
                _session.Submit(CommandKind.Spawn, site with { X = site.X + 768 }, unitType: i == 0 ? rocketeer : sniper, owner: 1);
                if (i == 0) _session.Submit(CommandKind.Spawn, site with { Y = site.Y - 768 }, unitType: engineer, owner: 1);
            }
        }
        Button CargoTile(string badge) => _cargoPanel!.Row.GetChildren().SelectMany(column => column.GetChildren()).OfType<Button>()
            .Single(button => button.GetChildren().OfType<Label>().Any(label => label.Text == badge));
        void SelectTypes(params uint[] ids) { _selection.Change(ids.Select(id => new EntityId(id)), OpenWarfareRTS.Godot.Controls.SelectionChange.Replace); RefreshSelection(); }
        void ClickAction(string action, bool right = false, bool shift = false) => (_customButtons.GetValueOrDefault(action) ?? ProductionButton(action)).EmitSignal(Control.SignalName.GuiInput,
            new InputEventMouseButton { Pressed = true, ButtonIndex = right ? MouseButton.Right : MouseButton.Left, ShiftPressed = shift });
        void ClickStack(string action, bool right, bool shift) => _taskButtons.First(p => p.Key.Contains(":" + action + ":", StringComparison.Ordinal)).Value.Button.EmitSignal(Control.SignalName.GuiInput,
            new InputEventMouseButton { Pressed = true, ButtonIndex = right ? MouseButton.Right : MouseButton.Left, ShiftPressed = shift });
        void Steps(int count) { for (int i = 0; i < count; i++) _session!.StepOnce(); }
        Vector2 Pixel(WorldPosition p) => _camera!.UnprojectPosition(new(p.X / 1024f, 0, p.Y / 1024f));
        static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
    private async Task CaptureActions(string name)
    {
        if (_capturePath is null || DisplayServer.GetName() == "headless") return;
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_capturePath))!, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        using var image = GetViewport().GetTexture().GetImage(); if (image.SavePng(path) != Error.Ok) throw new IOException("Action panel capture failed.");
    }
}
