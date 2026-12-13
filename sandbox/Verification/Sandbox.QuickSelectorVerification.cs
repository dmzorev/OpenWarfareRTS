using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private EntityId _selectorFirstBarracks, _selectorSecondBarracks;

    private void SpawnSelectorBuilding(string unit, int x, int y)
    {
        int type = _catalog!.Units.ToList().FindIndex(u => u.Id == unit);
        var footprint = _catalog.Units[type].Footprint!;
        _session!.Submit(CommandKind.Spawn, new(x * 1024 + footprint.HalfWidth, y * 1024 + footprint.HalfHeight),
            unitType: type, owner: 1);
    }

    private void VerifyQuickSelector(FrameExchange.FrameLease frame)
    {
        if (frame.Tick <= _skirmishRallyTick || _verificationDone) return;

        void Number(int slot, bool shift = false, bool twice = false)
        {
            var button = _quick!.Numbers[slot];
            CheckSkirmish(!button.Disabled, $"Quick Selector {_quick!.Tab} slot {slot} is disabled");
            button.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left, Pressed = true, ShiftPressed = shift, DoubleClick = twice
            });
        }
        void Category(QuickSelectorType type) => _quick!.Tabs[type].EmitSignal(BaseButton.SignalName.Pressed);

        var barracks = _quick!.Slots[QuickSelectorType.Barracks];
        if (_skirmishCheck == 11)
        {
            CheckSkirmish(barracks.Count == 2 && _quick!.Slots[QuickSelectorType.Supply].Count == 1 &&
                _quick!.Slots[QuickSelectorType.Factory].Count == 1 && _quick!.Slots[QuickSelectorType.Airfields].Count == 2,
                "Quick Selector did not register the four local production categories");
            _selectorFirstBarracks = barracks[0];
            _selectorSecondBarracks = barracks[1];
            EntityId engineer = new(2);
            _selection.Change([engineer], SelectionChange.Replace);
            RefreshSelection();
            Category(QuickSelectorType.None);
            Number(4);
            CheckSkirmish(_selection.GroupMembers(4).SequenceEqual([engineer]), "Clicking an unused group did not store the selection");
            _selection.Change([MinimapTruck], SelectionChange.Replace);
            RefreshSelection();
            HandleRtsKey(new InputEventKey { CtrlPressed = true }, Key.Key5);
            Number(4);
            Number(5, shift: true);
            CheckSkirmish(_selection.Ids.SequenceEqual([engineer, MinimapTruck]), "Quick groups did not recall or add keyboard groups");
            Number(4, twice: true);
            CheckSkirmish(_selection.Ids.SequenceEqual([engineer]), "Double-clicking a group did not replace the selection");
            CenterCamera(new(65, 45));
            var before = _camera!.Position;
            Number(4);
            CheckSkirmish(before != _camera.Position, "Repeating the selected group did not center the camera");

            _selection.Change([MinimapTruck], SelectionChange.Replace);
            RefreshSelection();
            Category(QuickSelectorType.Builders);
            int builder = _quick!.Slots[QuickSelectorType.Builders].IndexOf(engineer) + 1;
            Number(builder);
            CheckSkirmish(Selected()?.Id == MinimapTruck && ProductionRecipients().SequenceEqual([engineer]),
                "Builder category and slot must show production without selecting the builder");
            ProductionButton("site-power").EmitSignal(Control.SignalName.GuiInput,
                new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true });
            CheckSkirmish(_sitePlacement is not null && PlacementSource()?.Id == engineer,
                "The production button did not arm placement for the viewed builder");
            var point = new WorldPosition(18 * 1024 + 512, 14 * 1024);
            CheckSkirmish(HandleConstructionClick(new() { ButtonIndex = MouseButton.Left, Pressed = true }, point, null) &&
                _sitePlacement is null && Selected()?.Id == MinimapTruck, "Placing from the builder catalogue did not preserve selection");

            Category(QuickSelectorType.Barracks);
            _selection.Change([MinimapTruck], SelectionChange.Replace);
            RefreshSelection();
            CheckSkirmish(_quick!.ProductionType == QuickSelectorType.Barracks, "Selecting a truck without production lost the viewed catalogue");
            _selection.Change([new(1)], SelectionChange.Replace);
            RefreshSelection();
            CheckSkirmish(_followProductionSelection && _quick!.ProductionType == QuickSelectorType.None &&
                _productCards.Any(card => card.Recipe.Id == "truck"), "Default preference did not follow a newly selected producer");
            _followProductionSelection = false;
            Category(QuickSelectorType.Barracks);
            _selection.Change([engineer], SelectionChange.Replace);
            RefreshSelection();
            CheckSkirmish(Selected()?.Id == engineer && ProductionRecipients().SequenceEqual([_selectorFirstBarracks]),
                "Keeping the Quick Selector catalogue did not survive a new builder selection");
            _followProductionSelection = true;
            Category(QuickSelectorType.Airfields);
            CheckSkirmish(ProductionRecipients().SequenceEqual([_quick!.Slots[QuickSelectorType.Airfields][0]]) &&
                _selection.Ids.SequenceEqual([engineer]), "Airfields did not open the first producer without changing selection");
            Number(0);
            CheckSkirmish(_productCards.Any(card => card.Recipe.Unit == "fighter") &&
                _productCards.Any(card => card.Recipe.Unit == "tiltrotor"), "All airfields did not combine plane and rotorcraft recipes");

            Category(QuickSelectorType.Builders);
            CheckSkirmish(_quick!.ProductionType == QuickSelectorType.Builders && _selection.Ids.SequenceEqual([engineer]),
                "Opening the builders category did not retain selection");
            Category(QuickSelectorType.None);
            CheckSkirmish(_quick!.ProductionType == QuickSelectorType.None && _selection.Ids.SequenceEqual([engineer]),
                "Group category did not return to the current selection's production");
            Category(QuickSelectorType.Barracks);
            CheckSkirmish(_selection.Ids.SequenceEqual([engineer]) && _quick!.Numbers.Count == 11 && _quick!.Numbers[3].Disabled &&
                ProductionRecipients().SequenceEqual([_selectorFirstBarracks]) && _customButtons.ContainsKey("capture"),
                "Opening the barracks changed unit selection or registered unexpected slots");
            ProductionButton("rifleman").EmitSignal(Control.SignalName.GuiInput,
                new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true });
            Number(0);
            ProductionButton("rifleman").EmitSignal(Control.SignalName.GuiInput,
                new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, ShiftPressed = true });
            Number(2, shift: true);
            CheckSkirmish(_selection.Contains(engineer) && Selected()?.Id == _selectorSecondBarracks &&
                _quick!.ProductionType == QuickSelectorType.None, "Shift did not add and prioritize the barracks");
            Number(1, twice: true);
            CheckSkirmish(_selection.Ids.SequenceEqual([_selectorFirstBarracks]), "Double click did not replace the selection with the barracks");
            CenterCamera(new(65, 45));
            before = _camera.Position;
            Number(1);
            CheckSkirmish(before != _camera.Position, "Repeating the selected barracks did not center the camera");
            Category(QuickSelectorType.None);
            Number(4);
            CheckSkirmish(_quick!.ProductionType == QuickSelectorType.None &&
                _productCards.Any(card => card.Recipe.Id == "site-power"), "Group did not restore the engineer's build panel");
        }
        else if (_skirmishCheck == 12)
        {
            var orders = _session!.GetCommandLog().Where(c => c.Tick == frame.Tick && c.Kind == CommandKind.EnqueueTask).ToArray();
            CheckSkirmish(orders.Length == 2 && orders[0].Recipients!.Ids.SequenceEqual([_selectorFirstBarracks]) &&
                orders[1].Recipients!.Ids.SequenceEqual([_selectorFirstBarracks, _selectorSecondBarracks]) &&
                frame.Tasks.ToArray().Any(task => task.Producer == _selectorSecondBarracks),
                "Production commands did not reach the viewed barracks and distribute across All");
            var plan = _session.GetCommandLog().Single(c => c.Tick == frame.Tick && c.Kind == CommandKind.PlanConstruction);
            CheckSkirmish(plan.Recipients!.Ids.SequenceEqual([new EntityId(2)]) && frame.Poses.ToArray()
                .Single(p => p.Id.Value == 2).Order.Kind == OpenWarfareRTS.Core.Orders.UnitActionKind.Build,
                "The blueprint was not assigned to the builder from Quick Selector");
            Category(QuickSelectorType.Barracks);
            Number(1);
            _session.Submit(CommandKind.Remove, entity: _selectorFirstBarracks);
        }
        else if (_skirmishCheck == 13)
        {
            CheckSkirmish(barracks.Count == 2 && barracks[0] == default && barracks[1] == _selectorSecondBarracks &&
                _quick!.Numbers[1].Disabled && _quick!.ProductionType == QuickSelectorType.None,
                "Removing a producer shifted the surviving slot or kept the lost producer open");
            Category(QuickSelectorType.Barracks);
            CheckSkirmish(_quick!.ProductionSlot == 2 && ProductionRecipients().SequenceEqual([_selectorSecondBarracks]) &&
                _selection.Ids.SequenceEqual([new EntityId(2)]), "Barracks did not skip the empty first slot");
            SpawnSelectorBuilding("barracks", 14, 8);
        }
        else
        {
            CheckSkirmish(barracks.Count == 2 && barracks[0] != default && barracks[0] != _selectorFirstBarracks &&
                barracks[1] == _selectorSecondBarracks, "New producer did not reuse the free number");
            Number(1);
            GD.Print("OPENRTS_SKIRMISH:players, construction, controls, radar and Quick Selector passed");
            _verificationDone = true;
            if (_capturePath is null || DisplayServer.GetName() == "headless") GetTree().Quit();
            else CaptureTerminal();
            return;
        }
        _skirmishRallyTick = frame.Tick;
        _skirmishCheck++;
        _session!.StepOnce();
    }
}
