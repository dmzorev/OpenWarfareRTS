using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private string ActiveShortcutPanel()
    {
        if (_activeType >= 0)
            foreach (var binding in _catalog!.Presentations[_activeType].Actions ?? [])
                if (Hotkeys.Actions.TryGetValue(binding.Shortcut, out var def) && def.Context.StartsWith("panel-", StringComparison.Ordinal))
                    return def.Context;
        return "panel-builder";
    }

    private static string DefaultShortcut(ActionButtonBinding binding) =>
        binding.PanelSlot == 0 ? binding.Shortcut : Hotkeys.SlotId("panel", binding.PanelSlot);
    private readonly Dictionary<UnitActionKind, (Button Button, Label Badge)> _quickOrders = new();
    private readonly Dictionary<string, UnitActionKind> _quickOrderKeys = new();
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
                CargoPanel.BindUnload(button, (action, queued) => ActivateAction(action, queued));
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
                    UnitActionKind.UnloadAt => actors.Any(p => _transport.Loaded(p.Id)),
                    UnitActionKind.ReloadDrone => actors.Any(p => _recallableDroneOperators.Contains(p.Id)),
                    UnitActionKind.LaunchDrones or UnitActionKind.RecallDrones => actors.Any(SupportsDronePatrol),
                    _ => actors.Any(p => SupportsAirOrder(p, kind))
                };
                button.Visible = enabled || kind == UnitActionKind.ReloadDrone && actors.Any(p =>
                    _catalog!.Units[p.UnitType].EscortFor(p.Upgrade.Completed) is { ReloadTicks: > 0 });
                if (!button.Visible) continue;

                string key = "";
                if (Hotkeys.SlotId("panel", ++slot) is { Length: > 0 } action)
                {
                    _quickOrderKeys.Add(action, kind);
                    key = Hotkeys.Label(action);
                }
                bool ambush = kind == UnitActionKind.Land && actors.Any(p => SupportsAirOrder(p, kind) &&
                    _catalog!.Units[p.UnitType].Weapon?.ConsumesSource == true);
                bool landing = ambush && actors.Any(p => SupportsAirOrder(p, kind) &&
                    _catalog!.Units[p.UnitType].Weapon?.ConsumesSource != true);
                string name = kind switch
                {
                    UnitActionKind.UnloadAt => Loc.Text("orders.unload-all"),
                    UnitActionKind.ReturnToBase => Loc.Text("orders.return-to-base"),
                    UnitActionKind.Land => ambush ? landing ? Loc.Text("orders.land-hide") : Loc.Text("orders.hide") : Loc.Text("orders.land"),
                    UnitActionKind.LaunchDrones => Loc.Text("orders.launch-drones"),
                    UnitActionKind.RecallDrones => Loc.Text("orders.return-drones-to-hangar"),
                    _ => Loc.Text("orders.recall-drone")
                };
                button.Disabled = !enabled;
                button.AccessibilityName = name;
                if (_terminal is null) button.Text = name;
                badge.Text = key;
                button.TooltipText = kind == UnitActionKind.UnloadAt
                    ? CargoPanel.UnloadHint(key)
                    : $"{key} · {name}";
                button.Modulate = _armedAction == kind ? ActiveButtonColor : Colors.White;
            }

            var bindings = SelectedBindings(_activeType).Select(item => item.Binding)
                .Concat(_catalog!.Presentations[_activeType].UpgradeButtons)
                .Where(binding => DefaultShortcut(binding).Length > 0).ToArray();
            var occupied = bindings.Select(DefaultShortcut).ToHashSet(StringComparer.Ordinal);
            var free = Hotkeys.PanelSlots.Skip(slot).Where(key => !occupied.Contains(key)).ToArray();
            int next = 0;
            foreach (var binding in bindings)
                if (_quickOrderKeys.ContainsKey(DefaultShortcut(binding)))
                    _displacedPanelKeys.TryAdd(DefaultShortcut(binding), next < free.Length ? free[next++] : "");
            foreach (var binding in bindings)
                if (_actionKeyBadges.TryGetValue(binding.Id, out var badge))
                    badge.Text = PanelHotkey(binding);
        }
        if (_terminalActions is not null)
            _terminalActions.Visible = _terminalActions.GetChildren().OfType<Control>().Any(button => button.Visible);
    }

    private string PanelShortcut(ActionButtonBinding binding)
    {
        var id = DefaultShortcut(binding);
        if (Hotkeys.Actions.TryGetValue(id, out var def) && def.Context.StartsWith("panel-", StringComparison.Ordinal)
            && def.Context != ActiveShortcutPanel()) return "";
        return _displacedPanelKeys.GetValueOrDefault(id, id);
    }
    private string PanelHotkey(ActionButtonBinding binding) => Hotkeys.Label(PanelShortcut(binding));
}
