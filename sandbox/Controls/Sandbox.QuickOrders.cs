using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private static readonly Key[] QuickOrderSlots = [Key.Q, Key.W, Key.E, Key.R, Key.T, Key.Y];
    private readonly Dictionary<UnitActionKind, (Button Button, Label Badge)> _quickOrders = new();
    private readonly Dictionary<Key, UnitActionKind> _quickOrderKeys = new();
    private readonly Dictionary<string, string> _displacedPanelKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Label> _actionKeyBadges = new();

    private bool SupportsAirOrder(EntityPose actor, UnitActionKind kind)
    {
        if (actor.Construction.Active) return false;
        var type = _catalog!.Units[actor.UnitType];
        return kind == UnitActionKind.ReturnToBase
            ? type.Flight is not null && actor.DroneController == default
            : type.Flight is { NeedsRunway: false } && (actor.DroneController == default || type.Weapon?.ConsumesSource == true);
    }

    private bool SupportsDronePatrol(EntityPose actor) => !actor.Construction.Active &&
        _catalog!.Units[actor.UnitType].EscortFor(actor.Upgrade.Completed)?.Deployment == DroneDeployment.TogglePatrol;

    private void AddQuickOrders()
    {
        Add(UnitActionKind.UnloadAt, "action-unload");
        Add(UnitActionKind.ReturnToBase, "action-rally");
        Add(UnitActionKind.Land, "action-deploy");
        Add(UnitActionKind.ReloadDrone, "ability-drone-reload");
        Add(UnitActionKind.LaunchDrones, "ability-drone-launch");
        Add(UnitActionKind.RecallDrones, "ability-drone-recall");

        void Add(UnitActionKind kind, string icon)
        {
            var glyph = HudGlyph(icon);
            var button = _terminal is null ? IconButton("", glyph, 120) : HudTile(glyph, "");
            button.Visible = false;
            _quickOrders.Add(kind, (button, AddHudBadge(button)));
            if (kind == UnitActionKind.UnloadAt)
                button.GuiInput += input =>
                {
                    if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
                    if (click.DoubleClick)
                    {
                        _armedAction = null;
                        ActivateAction(UnitActionKind.Unload);
                    }
                    else ActivateAction(kind, click.ShiftPressed);
                };
            else button.Pressed += () => ActivateAction(kind, Input.IsPhysicalKeyPressed(Key.Shift));
            _customRow!.AddChild(button);
        }
    }

    private void RefreshQuickOrders()
    {
        _quickOrderKeys.Clear();
        _displacedPanelKeys.Clear();
        if (_activeType >= 0)
        {
            var actors = Controlled().Select(id => _selectionPoses[id]).ToArray();
            int slot = 0;
            foreach (var (kind, (button, badge)) in _quickOrders)
            {
                bool enabled = kind switch
                {
                    UnitActionKind.UnloadAt => actors.Any(p => _loadedTransports.Contains(p.Id)),
                    UnitActionKind.ReloadDrone => actors.Any(p => _recallableDroneOperators.Contains(p.Id)),
                    UnitActionKind.LaunchDrones or UnitActionKind.RecallDrones => actors.Any(SupportsDronePatrol),
                    _ => actors.Any(p => SupportsAirOrder(p, kind))
                };
                button.Visible = enabled || kind == UnitActionKind.ReloadDrone && actors.Any(p =>
                    _catalog!.Units[p.UnitType].EscortFor(p.Upgrade.Completed) is { ReloadTicks: > 0 });
                if (!button.Visible) continue;

                var key = QuickOrderSlots[slot++];
                _quickOrderKeys.Add(key, kind);
                bool ambush = kind == UnitActionKind.Land && actors.Any(p => SupportsAirOrder(p, kind) &&
                    _catalog!.Units[p.UnitType].Weapon?.ConsumesSource == true);
                bool landing = ambush && actors.Any(p => SupportsAirOrder(p, kind) &&
                    _catalog!.Units[p.UnitType].Weapon?.ConsumesSource != true);
                string name = kind switch
                {
                    UnitActionKind.UnloadAt => "Высадить всех",
                    UnitActionKind.ReturnToBase => "Вернуться на базу",
                    UnitActionKind.Land => ambush ? landing ? "Посадка / засада" : "Засада" : "Посадка",
                    UnitActionKind.LaunchDrones => "Выпустить дроны",
                    UnitActionKind.RecallDrones => "Вернуть дроны в ангар",
                    _ => "Отозвать дрон"
                };
                button.Disabled = !enabled;
                button.AccessibilityName = name;
                if (_terminal is null) button.Text = name;
                badge.Text = key.ToString();
                button.TooltipText = kind == UnitActionKind.UnloadAt
                    ? $"{key} или клик: выбрать точку высадки. Двойной клик: высадить на месте."
                    : $"{key} · {name}";
                button.Modulate = _armedAction == kind ? ActiveButtonColor : Colors.White;
            }

            var bindings = SelectedBindings(_activeType).Select(item => item.Binding)
                .Concat(_catalog!.Presentations[_activeType].UpgradeButtons)
                .Where(binding => binding.Hotkey.Length > 0).ToArray();
            var occupied = bindings.Select(binding => binding.Hotkey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var free = QuickOrderSlots.Skip(slot).Select(key => key.ToString()).Where(key => !occupied.Contains(key)).ToArray();
            int next = 0;
            foreach (var binding in bindings)
                if (_quickOrderKeys.Keys.Any(key => MatchesHotkey(binding.Hotkey, key)))
                    _displacedPanelKeys.Add(binding.Hotkey, next < free.Length ? free[next++] : "");
            foreach (var binding in bindings)
                if (_actionKeyBadges.TryGetValue(binding.Id, out var badge))
                    badge.Text = PanelHotkey(binding);
        }
        if (_terminalActions is not null)
            _terminalActions.Visible = _terminalActions.GetChildren().OfType<Control>().Any(button => button.Visible);
    }

    private string PanelHotkey(ActionButtonBinding binding) => _displacedPanelKeys.GetValueOrDefault(binding.Hotkey, binding.Hotkey);
}
