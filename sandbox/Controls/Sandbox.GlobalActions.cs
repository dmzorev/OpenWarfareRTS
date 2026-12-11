using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private readonly Dictionary<(EntityId Actor, int Ability), long> _abilityCooldowns = new();
    private readonly Dictionary<string, List<EntityPose>> _globalSources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActionButtonBinding> _globalBindings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Button Button, Label Badge, ActionButtonBinding Binding)> _globalTiles = new(StringComparer.Ordinal);
    private VBoxContainer? _globalPanel;
    private string? _armedGlobal;

    private void AddGlobalActionPanel(Node parent)
    {
        _globalPanel = new VBoxContainer { Name = "GlobalActionPanel", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        if (parent is CanvasLayer) _globalPanel.Theme = TerminalTheme();
        parent.AddChild(_globalPanel);
        _globalPanel.AnchorTop = _globalPanel.AnchorBottom = 0.28f;
        _globalPanel.OffsetLeft = HudMargin;
        _rtsPanels.Add(_globalPanel);
    }

    private void UpdateGlobalActions(FrameExchange.FrameLease frame)
    {
        _abilityCooldowns.Clear();
        foreach (var cooldown in frame.AbilityCooldowns) _abilityCooldowns.Add((cooldown.Actor, cooldown.Ability), cooldown.ReadyTick);
        if (_globalPanel is null || _catalog is null) return;

        foreach (var sources in _globalSources.Values) sources.Clear();
        _globalBindings.Clear();
        uint owner = PlayerFog || _networkMode != 0 ? _fogViewer : 1;
        if (_session is { Replay: null } && owner != 0)
            foreach (var actor in frame.Poses)
            {
                if (actor.Presentation.Owner != owner || actor.Construction.Active) continue;
                var bindings = _catalog.Presentations[actor.UnitType].GlobalActions;
                for (int i = 0; i < bindings.Count; i++)
                {
                    var binding = bindings[i];
                    if (!_globalSources.TryGetValue(binding.Id, out var sources)) _globalSources.Add(binding.Id, sources = new());
                    sources.Add(actor);
                    if (!_globalBindings.TryGetValue(binding.Id, out var current) ||
                        current.Hidden && !binding.Hidden || current.Hidden == binding.Hidden && binding.Order < current.Order)
                        _globalBindings[binding.Id] = binding;
                }
            }

        foreach (string id in _globalSources.Keys.Where(id => !_globalBindings.ContainsKey(id)).ToArray())
            _globalSources.Remove(id);
        foreach (string id in _globalTiles.Keys.ToArray())
        {
            if (_globalBindings.TryGetValue(id, out var binding) && !binding.Hidden) continue;
            var button = _globalTiles[id].Button;
            _globalPanel.RemoveChild(button);
            button.QueueFree();
            _globalTiles.Remove(id);
        }

        int index = 0;
        foreach (var binding in _globalBindings.Values.OrderBy(b => b.Order).ThenBy(b => b.Id, StringComparer.Ordinal))
        {
            if (binding.Hidden) continue;
            string id = binding.Id;
            if (!_globalTiles.TryGetValue(id, out var tile))
            {
                var button = HudTile(null, binding.Label, size: 52, iconWidth: 26);
                button.Icon = GlobalIcon(binding);
                tile = (button, AddHudBadge(button), binding);
                button.Pressed += () => ArmGlobal(id);
                _globalPanel.AddChild(button);
                _globalTiles.Add(id, tile);
            }
            else if (tile.Binding != binding)
            {
                tile.Button.Icon = GlobalIcon(binding);
                tile.Button.AccessibilityName = binding.Label;
                _globalTiles[id] = (tile.Button, tile.Badge, binding);
            }
            if (tile.Button.GetIndex() != index) _globalPanel.MoveChild(tile.Button, index);
            index++;
            var state = AbilityStatus(_globalSources[id], id);
            tile.Button.Disabled = state.Ready == 0;
            tile.Button.Modulate = _armedGlobal == id ? ActiveButtonColor : Colors.White;
            tile.Badge.Text = AbilityBadge(state);
            tile.Button.TooltipText = binding.Label + (binding.Hotkey.Length == 0 ? "" : $" [{binding.Hotkey}]") +
                (state.Ready > 0 ? $"\nГотово к применению: {state.Ready}" : $"\n{tile.Badge.Text}");
        }
        _globalPanel.Visible = _globalTiles.Count != 0;
        if (_armedGlobal is { } armed && !_globalSources.ContainsKey(armed)) _armedGlobal = null;
    }

    private Texture2D GlobalIcon(ActionButtonBinding binding) =>
        binding.Icon is null ? HudGlyph("action-scan") : GD.Load<Texture2D>(binding.Icon);

    private void ArmGlobal(string id)
    {
        if (!_globalSources.TryGetValue(id, out var sources) || AbilityStatus(sources, id).Ready == 0) return;
        _armedGlobal = id;
        _armedAction = null;
        _armedCustom = null;
        _placing = false;
        _productionPlacement = null;
        _sitePlacement = null;
        _pointerDown = false;
        _panelDirty = true;
        ResetPlacementRotation();
        UpdateRtsCursor();
    }

    private bool HandleGlobalKey(InputEventKey key, Key code)
    {
        if (key.CtrlPressed || key.MetaPressed || key.AltPressed) return false;
        foreach (var binding in _globalBindings.Values)
        {
            if (!MatchesHotkey(binding.Hotkey, code)) continue;
            ArmGlobal(binding.Id);
            return true;
        }
        return false;
    }

    private bool HandleGlobalTarget(InputEventMouseButton click, WorldPosition point, EntityPose? picked)
    {
        if (_armedGlobal is not { } id) return false;
        if (click.ButtonIndex != MouseButton.Left || !_globalSources.TryGetValue(id, out var sources)) return true;

        var candidates = new List<EntityId>();
        EntityId target = default;
        foreach (var actor in sources.OrderBy(a => a.Id.Value))
        {
            var type = _catalog!.Units[actor.UnitType];
            var ability = type.Abilities.First(a => a.Id == id);
            if (!TryAbilityReady(actor, id, out long ready, out bool busy, out _) || busy || ready > _displayTick) continue;
            var actorTarget = picked is { } p && AbilityTarget(ability, type, p, actor.Presentation.Owner) ? p.Id : default;
            if (ability.Kind == AbilityKind.Build && PickProject(point) is { } project && project.Owner == actor.Presentation.Owner)
                actorTarget = project.Id;
            if (actorTarget == default && !ability.GroundTarget) continue;
            if (candidates.Count == 0) target = actorTarget;
            if (actorTarget != target) continue;
            if (candidates.Count != 0 && ability.Kind is not (AbilityKind.Weapon or AbilityKind.Recon)) continue;
            candidates.Add(actor.Id);
            if (ability.Kind is not (AbilityKind.Weapon or AbilityKind.Recon)) break;
        }
        if (candidates.Count == 0)
        {
            _notice = "Выберите допустимую цель готовой способности.";
            return true;
        }
        _session!.Submit(CommandKind.UseAbility, point, recipients: new(candidates), targetEntity: target, action: id);
        _rtsOverlay?.Orders.Reveal();
        if (_catalog!.Units[_selectionPoses[candidates[0]].UnitType].Abilities.Any(a => a.Id == id && a.Kind == AbilityKind.Recon))
            RememberReconLine(candidates.ToArray(), id, point);
        _armedGlobal = null;
        _panelDirty = true;
        _notice = "";
        UpdateRtsCursor();
        return true;
    }

    private bool TryAbilityReady(EntityPose actor, string id, out long ready, out bool busy, out int duration)
    {
        var type = _catalog!.Units[actor.UnitType];
        int index = 0;
        while (index < type.Abilities.Count && type.Abilities[index].Id != id) index++;
        ready = 0;
        duration = 0;
        busy = false;
        if (index == type.Abilities.Count || actor.Construction.Active || actor.Upgrade.Active && type.Movable || actor.Carrier != default) return false;
        var ability = type.Abilities[index];
        if (ability.Kind == AbilityKind.Recon)
        {
            ready = _abilityCooldowns.GetValueOrDefault((actor.Id, index));
            duration = ability.CooldownTicks;
        }
        if (ability.Kind == AbilityKind.Weapon)
        {
            if (actor.TerrainStranded || MountedAbilityPose(actor, id) is not { } mount ||
                !type.MountEnabled(mount.Mount, actor.Upgrade, actor.Submergence.Depth >= 0.75f)) return false;
            ready = mount.ReadyTick;
            busy = mount.Busy || actor.Order.Kind == UnitActionKind.Ability;
            duration = type.Weapons[mount.Mount].Weapon.CooldownTicks;
        }
        return true;
    }

    private (int Ready, long Remaining, int Duration) AbilityStatus(IEnumerable<EntityPose> actors, string id)
    {
        int count = 0, duration = 0;
        long remaining = 0;
        foreach (var actor in actors)
        {
            if (!TryAbilityReady(actor, id, out long ready, out bool busy, out int cooldown)) continue;
            long time = ready - _displayTick;
            if (time <= 0)
            {
                if (!busy) count++;
            }
            else if (remaining == 0 || time < remaining)
            {
                remaining = time;
                duration = cooldown;
            }
        }
        return count == 0 ? (count, remaining, duration) : (count, 0, 0);
    }

    private string AbilityBadge((int Ready, long Remaining, int Duration) status) =>
        status.Ready > 0 ? $"×{status.Ready}" :
        status.Remaining > 0 ? $"{status.Remaining / (double)_displayRate:0.0}с" : "Занято";
}
