using OpenWarfareRTS.Godot.Controls;
using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using System.IO;
using Godot;
using System.Linq;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private bool HandleNavalPoseKey()
    {
        if (_networkMode != 0 || Selected() is not { } unit || !CanControlPose(unit)) return false;
        var type = _catalog!.Units[unit.UnitType];
        string? state = type.States.Contains("ramp-open") ? "ramp-open" : type.Id == "naval-shipyard" ? "working" : null;
        if (state is null) return false;
        _session!.Submit(CommandKind.ToggleVisualState, entity: unit.Id, states: type.StateMask(state));
        return true;
    }

    private bool HandleShowcaseKey(string key)
    {
        if (_networkMode != 0) return false;
        if (key is not ("lab-fire" or "lab-damaged" or "lab-swim")) return false;
        if (Selected() is not { } unit) return true;
        if (unit.Presentation.Owner != 1) { _notice = "showcase.you-can-only-command-your-own"; return true; }
        var type = _catalog!.Units[unit.UnitType];
        if (key == "lab-fire")
            _session!.Submit(CommandKind.PlayAnimation, entity: unit.Id, animation: type.AnimationIndex(type.Weapons.Count > 0 ? type.Weapons[0].Animation : "fire"), durationTicks: 12);
        else
        {
            string state = key == "lab-damaged" ? "damaged" : "swimming";
            if (!type.States.Contains(state)) { _notice = "showcase.this-state-is-unavailable-for-the"; return true; }
            _session!.Submit(CommandKind.ToggleVisualState, entity: unit.Id, states: type.StateMask(state));
        }
        return true;
    }
    private string ShowcaseLabel(long tick)
    {
        if (_assetShowcase)
        {
            string controls = Loc.Text("showcase.wheel-to-zoom-middle-mouse-to");
            if (Selected() is not { } sample)
                return Loc.Format("showcase.model-showcase-left-click-for-model", (_paused ? Loc.Text("hud.paused") : ""), controls);
            var binding = _catalog!.Presentations[sample.UnitType];
            var type = _catalog.Units[sample.UnitType].WithRotation(sample.QuarterTurns);
            string scale = binding.Model is { } model ? $"Scale {_modelCatalog!.Models[model].Scale:0.#####}" : "";
            string cells = type.Footprint is { } footprint ? Loc.Format("showcase.cells", footprint.Width, footprint.Height) : "";
            return $"{Loc.Text(binding.Name)}\n{scale}{cells}\n{controls}";
        }
        if (_bridges)
        {
            string picked = Selected() is { } selected
                ? _selection.Count > 1 ? Loc.Format("showcase.selected", _selection.Count) : Loc.Text(_catalog!.Presentations[selected.UnitType].Name)
                : Loc.Text("showcase.select-a-squad");
            string crossing = _underpassScenario ? (_pickUnderpassFloor ? Loc.Text("showcase.target-lower-level") : Loc.Text("showcase.target-bridge-deck")) :
                BridgeStatus(CrossBridgeId, Loc.Text("showcase.cross-bridge"));
            if (Selected() is { UnderBridge: true }) picked += Loc.Text("showcase.under-bridge");
            return $"{BridgeStatus(BridgeId, Loc.Text("showcase.main-bridge"))}\n{crossing}\n{picked}" +
                (_notice.Length == 0 ? "" : "\n" + NoticeText());

            string BridgeStatus(EntityId id, string name)
            {
                if (!_selectionPoses.TryGetValue(id, out var bridge)) return name;
                string state = _bridgeViews[id].Row switch { 2 => Loc.Text("showcase.closed"), 1 => Loc.Text("showcase.damaged"), _ => Loc.Text("showcase.open") };
                return $"{name} · {bridge.Health}/{_catalog!.Units[bridge.UnitType].MaxHealth} HP · {state}";
            }
        }
        string selection = Loc.Text("showcase.select-a-unit");
        if (Selected() is { } pose)
        {
            uint owner = pose.Presentation.Owner;
            string side = DisplayPlayerName(owner, owner switch
            {
                0 => Loc.Text("showcase.neutral-object"),
                <= MapScenario.MaximumPlayers => MapScenario.PlayerName((int)owner - 1),
                _ => Loc.Format("lobby.player-number", owner)
            });
            selection = (_selection.Count > 1 ? Loc.Format("showcase.selection-prefix", _selection.Count) : "") + side + " · " + Loc.Text(_catalog!.Presentations[pose.UnitType].Name);
            var type = _catalog.Units[pose.UnitType];
            if (_displayGrid is { } grid && _catalog.Locomotion is { } locomotion)
            {
                int terrain = grid.TerrainAt(pose.Current);
                string ground = locomotion.Terrains[terrain] switch
                { "road" => Loc.Text("showcase.concrete"), "grass" => Loc.Text("showcase.grass"), "mud" => Loc.Text("showcase.mud"), "water" => Loc.Text("showcase.water"), "forest" => Loc.Text("showcase.forest"), "swamp" => Loc.Text("showcase.swamp"), _ => Loc.Text("showcase.mountains") };
                string phase = pose.Order.Phase switch { OpenWarfareRTS.Core.Orders.OrderPhase.Moving => Loc.Text("showcase.moving"), OpenWarfareRTS.Core.Orders.OrderPhase.Approaching => Loc.Text("showcase.approaching"),
                    OpenWarfareRTS.Core.Orders.OrderPhase.Withdrawing => Loc.Text("showcase.retreating"),
                    OpenWarfareRTS.Core.Orders.OrderPhase.Engaging => Loc.Text("showcase.in-combat"), OpenWarfareRTS.Core.Orders.OrderPhase.Holding => Loc.Text("showcase.holding-position"), _ => Loc.Text("showcase.waiting") };
                string armor = type.Armor switch
                {
                    "Living" => Loc.Text("showcase.organic"), "Light" => Loc.Text("showcase.light-armor"), "Mechanical" => Loc.Text("showcase.vehicle"),
                    "Building" => Loc.Text("showcase.building"), null => Loc.Text("showcase.unarmored"), _ => type.Armor
                };
                string movement = type.Movable ? Loc.Format("showcase.speed", type.Locomotor.Rules[terrain].Speed * 100.0 / 1024) : Loc.Text("showcase.stationary");
                selection += Loc.Format("showcase.unit-info", pose.Health, type.MaxHealth, armor, phase, pose.Order.QueuedCount, ground, movement);
                if (_rampTerrain is not null) selection += Loc.Format("showcase.elevation", pose.Current.Elevation / 1024f);
            }
            if (type.TaskQueues.Count > 0) selection += Loc.Format("showcase.production-tasks-queues", _displayTasks.Take(_displayTaskCount).Count(t => t.Producer == pose.Id), type.TaskQueues.Count);
            selection += "\n" + string.Join(" · ", type.Weapons.Select(m => m.Weapon.MinRange > 0
                ? $"{WeaponName(m.Weapon.Id)} ({m.Weapon.MinRange / 1024.0:0.#}–{m.Weapon.Range / 1024.0:0.#})"
                : $"{WeaponName(m.Weapon.Id)} ({m.Weapon.Range / 1024.0:0.#})"));
            if (_buildings && type.Footprint is { } fp) selection += Loc.Format("showcase.footprint-o-for-door-c-f", fp.Width, fp.Height);
            if (pose.TerrainStranded) selection += Loc.Text("showcase.no-valid-terrain-waiting-for-recovery");
            for (int i = 0; i < type.States.Count; i++) if ((pose.Presentation.States & (1u << i)) != 0)
                selection += type.States[i] switch { "damaged" => Loc.Text("showcase.damage-suffix"), "working" => Loc.Text("showcase.operational"), "destroyed" => Loc.Text("showcase.destroyed"),
                    "swimming" => Loc.Text("showcase.in-water"), "submerged" => Loc.Text("showcase.submerged"), _ => " · " + type.States[i] };
        }
        string title = _rampTerrain is not null ? Loc.Text("showcase.terrain") : _buildings ? Loc.Text("showcase.production-and-buildings") : Loc.Text("showcase.sandbox");
        return Loc.Format("showcase.status", title, selection, _displayCount, tick, _playbackSpeed, (_paused ? Loc.Text("showcase.paused") : "")) +
            (_notice.Length == 0 ? "" : "\n" + NoticeText());
    }

    private async void CaptureShowcase(string path)
    {
        try
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var image = GetViewport().GetTexture().GetImage();
            if (image.SavePng(path) != Error.Ok) throw new IOException($"Could not save capture to {path}.");
        }
        catch (Exception error) { GD.PushError(error.ToString()); }
    }

    private static string WeaponName(string id) => id switch
    {
        "rifle" => Loc.Text("showcase.rifle"), "cannon" or "naval-heavy-gun" => Loc.Text("showcase.cannon"), "missile" => Loc.Text("showcase.missiles"),
        "grenade" => Loc.Text("showcase.grenade"), "repair" => Loc.Text("showcase.repair"), "naval-submarine-strike" => Loc.Text("showcase.torpedoes"),
        "naval-asw-torpedo" => Loc.Text("showcase.anti-submarine-torpedoes"),
        "naval-submarine-ballistic" => Loc.Text("showcase.ballistic-missiles"), "bastion-artillery" => Loc.Text("showcase.twin-artillery"),
        "naval-mine-impact" => Loc.Text("showcase.magnetic-mine"), _ => id
    };
    private void AddShowcaseFooter()
    {
        var layer = new CanvasLayer { Layer = 2 }; AddChild(layer);
        AddGlobalActionPanel(layer);
        var panel = new PanelContainer { AnchorTop = 1, AnchorBottom = 1, AnchorRight = 1,
            OffsetTop = _buildings ? -230 : -158, OffsetBottom = -18, OffsetLeft = 24, OffsetRight = -24, MouseFilter = Control.MouseFilterEnum.Stop };
        layer.AddChild(panel);
        _rtsPanels.Add(panel);
        var margin = new MarginContainer(); foreach (string side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 10);
        panel.AddChild(margin); var column = new VBoxContainer(); margin.AddChild(column);
        AddCommandPanel(column);
        var row = new HBoxContainer(); column.AddChild(row);
        AddOrderButtons(row);
        if (_buildings) AddBuildingTools(column);
        else if (_underpassScenario) AddFootprintView();
        var label = new Label { Text = _underpassScenario
            ? Loc.Text("showcase.underpass-help")
            : _bridges
            ? Loc.Text("showcase.bridge-help")
            : Loc.Text("showcase.controls") };
        label.AddThemeFontSizeOverride("font_size", 12); column.AddChild(label);
    }

    private void AddOrderButtons(Container row)
    {
        if (_terminal is not null)
        {
            _tiles.AddOrders(_matchText, row, _actionButtons, (kind, queued) => ActivateAction(kind, queued));
            return;
        }
        Add(UnitActionKind.Move, Loc.Text("orders.m-move"), Loc.Text("orders.m-choose-destination"));
        Add(UnitActionKind.AttackMove, Loc.Text("orders.a-attack-move"), Loc.Text("orders.a-attack-a-target-or-attack"));
        Add(UnitActionKind.Stop, Loc.Text("orders.s-stop"), Loc.Text("orders.s-stop-and-clear-orders"));
        Add(UnitActionKind.Defend, Loc.Text("orders.d-guard"), Loc.Text("orders.d-guard-an-area-or-escort"));
        Add(UnitActionKind.ForceFire, Loc.Text("orders.f-force-fire"), Loc.Text("orders.f-keep-firing-at-a-location"));
        Add(UnitActionKind.Patrol, Loc.Text("orders.g-patrol"), Loc.Text("orders.g-patrol-shift-left-click-to"));
        Add(UnitActionKind.HoldPosition, Loc.Text("orders.h-hold"), Loc.Text("orders.h-hold-position"));

        void Add(UnitActionKind kind, string text, string tooltip)
        {
            void Activate() => ActivateAction(kind, Input.IsPhysicalKeyPressed(Key.Shift));
            var button = TerminalButton(text, tooltip, Activate);
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            _actionButtons.Add(kind, button);
            row.AddChild(button);
        }
    }
}
