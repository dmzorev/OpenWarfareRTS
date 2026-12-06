using System;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private bool _verifyUtilityDrones;
    private long _nextUtilityTick;
    private EntityId _utilityPatrol, _utilityCombat, _utilityTarget;
    private bool _utilityPatrolLaunched, _utilityCombatLaunched;

    private void VerifyUtilityDrones(FrameExchange.FrameLease frame)
    {
        if (frame.Tick < _nextUtilityTick) return;
        if (frame.Tick == 0)
        {
            _utilityPatrol = Find("lab-engineer-squad").Id;
            _utilityCombat = Find("lab-drone-hangar").Id;
            _utilityTarget = Find("lab-hangar-target").Id;
            var click = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
            _selected = Find("lab-engineer").Id;
            RefreshCommandSelection();
            _productCards.Single(card => card.Recipe.Id == "workshop").Button.EmitSignal(Control.SignalName.GuiInput, click);
            if (_sitePlacement is null || !HandleConstructionClick(click, new(15360, 8192), null))
                throw new InvalidOperationException("The selected engineer did not offer workshop placement.");
            _selected = Find("lab-supply-station").Id;
            RefreshCommandSelection();
            var mine = Find("mine");
            _customButtons["harvest"].EmitSignal(Control.SignalName.GuiInput, click);
            if (_armedCustom != "harvest" || !HandleCustomTarget(click, mine.Current, mine))
                throw new InvalidOperationException("The station did not accept the mine from its harvest action.");
        }
        if (frame.Tick == 2)
        {
            _selected = _utilityPatrol;
            RefreshCommandSelection();
            PressQuickOrder(UnitActionKind.LaunchDrones);
            _selected = _utilityCombat;
            RefreshCommandSelection();
            var target = _selectionPoses[_utilityTarget];
            if (!IssueAction(UnitActionKind.Attack, target.Current, target.Id, queued: false))
                throw new InvalidOperationException("The selected hangar did not accept the attack order.");
        }
        bool built = false, delivered = false, targetAlive = false;
        int parkedCombatDrones = 0, parkedPatrolDrones = 0, airbornePatrolDrones = 0;
        foreach (var actor in frame.Poses)
        {
            built |= _catalog!.Units[actor.UnitType].Id == "lab-workshop" && !actor.Construction.Active;
            targetAlive |= actor.Id == _utilityTarget;
            if (actor.DroneController == _utilityPatrol)
            {
                if (actor.Carrier == _utilityPatrol) parkedPatrolDrones++;
                else if (actor.Flight.Airborne) airbornePatrolDrones++;
            }
            if (actor.DroneController == _utilityCombat)
            {
                if (actor.Carrier == _utilityCombat) parkedCombatDrones++;
                else if (actor.Flight.Airborne) _utilityCombatLaunched = true;
            }
        }
        if (!_utilityPatrolLaunched && airbornePatrolDrones == 3 && frame.Tick > 30)
        {
            _utilityPatrolLaunched = true;
            _selected = _utilityPatrol;
            RefreshCommandSelection();
            PressQuickOrder(UnitActionKind.RecallDrones);
        }
        foreach (var player in frame.Players)
            delivered |= player.Id == 1 && player.Credits >= 24;
        if (built && delivered && _utilityPatrolLaunched && parkedPatrolDrones == 3 &&
            _utilityCombatLaunched && !targetAlive && parkedCombatDrones == 3)
        {
            GD.Print($"OPENRTS_UTILITY_DRONES:PASS patrol, combat, workshop placement and mobile deliveries at tick {frame.Tick}");
            _verificationDone = true;
            GetTree().Quit();
            return;
        }
        if (frame.Tick > 1000)
            throw new InvalidOperationException($"Utility drone lab timed out. Built {built}, delivered {delivered}, " +
                $"patrol launched {_utilityPatrolLaunched}, patrol docked {parkedPatrolDrones}, target alive {targetAlive}, combat docked {parkedCombatDrones}.");
        _nextUtilityTick = frame.Tick + 1;
        _session!.StepOnce();

        void PressQuickOrder(UnitActionKind kind)
        {
            var button = _quickOrders[kind].Button;
            if (!button.Visible || button.Disabled) throw new InvalidOperationException($"Unavailable drone order {kind}.");
            button.EmitSignal(BaseButton.SignalName.Pressed);
        }

        EntityPose Find(string id) => _selectionPoses.Values.Single(pose => _catalog!.Units[pose.UnitType].Id == id);
    }
}
