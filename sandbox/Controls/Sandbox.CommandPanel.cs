using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private ModelCatalog? _modelCatalog;
    private HBoxContainer? _typeRow;
    private BoxContainer? _tasksRow;
    private Container? _customRow;
    private ScrollContainer? _typeScroll, _taskScroll;
    private readonly HudTiles _tiles = new();
    private TerminalQueue? _queue;
    private readonly Dictionary<string, Button> _customButtons = new();
    private readonly Dictionary<string, (Button Button, ProgressBar Progress)> _taskButtons = new();
    private readonly Dictionary<string, ProgressBar> _cooldowns = new();
    private readonly Dictionary<string, Label> _abilityBadges = new();
    private readonly Dictionary<int, Texture2D?> _icons = new();
    private int[] _panelTypes = []; private int _activeType = -1;
    private long _panelRevision = -1, _panelInputRevision = -1;
    private readonly ActionAvailability _availability = new();
    private TaskPose[] _displayTasks = []; private int _displayTaskCount;
    private string? _armedCustom;
    private TaskPose? _productionPlacement;
    private string _taskSignature = "";
    private EntityId[] _activeRecipients = [];
    private long _panelTick = -1; private bool _panelDirty = true;
    private EntityId[] ActiveRecipients() => _issuingOrdersAlongsideRally ? _activeRecipients.Where(IsContextRecipient).ToArray() : _activeRecipients;
    private readonly Dictionary<string, Texture2D> _stateIcons = new(StringComparer.Ordinal);

    private Texture2D? StateIcon(int type, string state)
    {
        if (_catalog!.Presentations[type].Model is not { } id ||
            !_modelCatalog!.Models.TryGetValue(id, out var model) ||
            !model.States.TryGetValue(state, out var style) || style.Icon is not { } path) return null;
        if (_stateIcons.TryGetValue(path, out var icon)) return icon;
        icon = GD.Load<Texture2D>(path);
        if (icon is null) return null;
        if (_terminal is not null && DisplayServer.GetName() != "headless") icon = TerminalIcon(icon);
        return _stateIcons[path] = icon;
    }

    private Texture2D? UnitPortrait(EntityPose pose)
    {
        var states = _catalog!.Units[pose.UnitType].States;
        for (int i = 0; i < states.Count; i++)
            if ((pose.Presentation.States & (1u << i)) != 0 && StateIcon(pose.UnitType, states[i]) is { } icon)
                return icon;
        return UnitIcon(pose.UnitType);
    }

    private Texture2D? UnitIcon(int type)
    {
        if (_icons.TryGetValue(type, out var icon)) return icon;
        var model = _catalog!.Presentations[type].Model;
        if (model is not null && _modelCatalog!.Models.TryGetValue(model, out var definition))
        {
            var part = definition.Parts.FirstOrDefault(p => p.Parent < 0 && p.VisibleWhen is not { Count: > 0 }) ??
                definition.Parts.First(p => p.Parent < 0);
            var frames = definition.Icon is null ? GD.Load<SpriteFrames>(part.Resource) : null;
            if (definition.Icon is not null) icon = GD.Load<Texture2D>(definition.Icon);
            if (icon is null && definition.Icon is not null) frames = GD.Load<SpriteFrames>(part.Resource);
            if (frames is not null)
            {
                string sequence = frames.HasAnimation("icon") ? "icon" : definition.Animations["idle"].Sequence;
                if (part.Facings > 1 && !frames.HasAnimation(sequence)) sequence += "-0";
                icon = frames.GetFrameTexture(sequence, 0);
            }
            if (_terminal is not null && icon is not null && DisplayServer.GetName() != "headless")
                icon = TerminalIcon(icon);
        }
        _icons[type] = icon; return icon;
    }
    private void AddCommandPanel(VBoxContainer column)
    {
        var row = new HBoxContainer(); column.AddChild(row);
        AddTypeStrip(row, 300);
        var actions = new ScrollContainer { CustomMinimumSize = new(700, 52), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled }; row.AddChild(actions); _customRow = new(); actions.AddChild(_customRow);
        AddStoredPanel(row);
        AddQuickSelector(column);
        AddTaskStrip(column);
        AddSelectionExtras(column);
    }

    private void AddTypeStrip(Container parent, int width = 0)
    {
        _typeScroll = new ScrollContainer { CustomMinimumSize = new(width, 52),
            SizeFlagsHorizontal = _terminal is null ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkBegin,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled };
        parent.AddChild(_typeScroll); _typeRow = new(); _typeScroll.AddChild(_typeRow);
    }

    private void AddTaskStrip(VBoxContainer column)
    {
        _taskScroll = new() { CustomMinimumSize = new(0, 44), HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, VerticalScrollMode = ScrollContainer.ScrollMode.Disabled };
        column.AddChild(_taskScroll); _tasksRow = new HBoxContainer(); _taskScroll.AddChild(_tasksRow); _taskScroll.Visible = false;
    }

    private void AddSelectionExtras(VBoxContainer column)
    {
        _cancelProject = _matchText.Button("orders.cancel-construction-delete", "", CancelProject);
        _cancelProject.Hide();
        column.AddChild(_cancelProject);
    }
    private static void ClearChildren(Node node) { foreach (var child in node.GetChildren()) { node.RemoveChild(child); child.QueueFree(); } }
    private Button IconButton(string text, Texture2D? icon, int width = 84)
    {
        var button = new Button { Text = text, Icon = icon, ExpandIcon = true, CustomMinimumSize = new(width, 42), FocusMode = Control.FocusModeEnum.None };
        if (_terminal is not null) button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.AddThemeConstantOverride("icon_max_width", 30); button.AddThemeFontSizeOverride("font_size", 12); return button;
    }
    private Texture2D HudGlyph(string name) => _tiles.Glyph(name);

    private void RefreshCommandSelection()
    {
        if (_typeRow is null || _catalog is null) return;
        if (_panelRevision == _selection.Revision && (!HasOpponent ||
            Controlled().Where(id => _selectionPoses[id].UnitType == _activeType).SequenceEqual(_activeRecipients))) return;
        var types = _selection.Ids.ToArray().Where(_selectionPoses.ContainsKey).Select(id => _selectionPoses[id].UnitType).Distinct()
            .OrderByDescending(t => SelectedBindings(t).Any(b => !b.Binding.Hidden)).ThenBy(t => _catalog.Units[t].Id, StringComparer.Ordinal).ToArray();
        _panelRevision = _selection.Revision; _panelTypes = types;
        _activeType = _selection.Preferred is { Value: > 0 } primary && _selectionPoses.TryGetValue(primary, out var pose)
            ? pose.UnitType : types.FirstOrDefault(-1);
        if (_panelInputRevision != _selection.InputRevision)
        {
            _panelInputRevision = _selection.InputRevision;
            FollowProductionSelection();
        }
        _armedCustom = null;
        RebuildCommandPanel();
    }
    private void RebuildCommandPanel(bool preservePlacement = false)
    {
        if (_typeRow is null || _customRow is null) return;
        if (!preservePlacement)
        {
            _sitePlacement = null;
            ResetPlacementRotation();
        }
        _panelDirty = true; _activeRecipients = Controlled().Where(id => _selectionPoses[id].UnitType == _activeType).ToArray();
        ClearChildren(_typeRow);
        ClearChildren(_customRow);
        _quickOrders.Clear();
        _actionKeyBadges.Clear();
        _customButtons.Clear();
        _cooldowns.Clear();
        _abilityBadges.Clear();
        foreach (int type in _panelTypes)
        {
            int count = _selection.Ids.ToArray().Count(id => _selectionPoses.TryGetValue(id, out var p) && p.UnitType == type);
            string name = Loc.Text(_catalog!.Presentations[type].Name);
            var button = _terminal is null ? IconButton(count.ToString(), UnitIcon(type), 58)
                : HudTile(UnitIcon(type), $"{name} ×{count}", $"×{count}", iconWidth: 34);
            button.TooltipText = name + " · Tab / Shift+Tab";
            button.Modulate = type == _activeType ? ActiveButtonColor : Colors.White;
            button.Pressed += () => ChangeCommandType(type);
            _typeRow.AddChild(button);
        }
        if (_terminal is not null)
        {
            _typeScroll!.Visible = _panelTypes.Length > 0;
            _typeScroll.CustomMinimumSize = new(Math.Min(374, _panelTypes.Length * 48), 48);
        }
        if (_activeType >= 0)
        {
            AddQuickOrders();
            foreach (var card in ActionCard.ForType(_catalog!, _activeType))
            {
                var action = card.Binding;
                var icon = _tiles.ActionIcon(action);
                var button = _terminal is null ? IconButton(Loc.Text(action.Label), action.Icon is null ? UnitIcon(_activeType) : icon, 120)
                    : HudTile(icon, Loc.Text(action.Label));
                if (_terminal is not null)
                {
                    if (action.Hotkey.Length > 0) _actionKeyBadges.Add(action.Id, AddHudBadge(button));
                    var badge = AddHudBadge(button);
                    badge.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomWide);
                    badge.OffsetTop = -17;
                    badge.OffsetBottom = -4;
                    badge.OffsetRight = -4;
                    _abilityBadges.Add(action.Id, badge);
                }
                _cooldowns.Add(action.Id, AddHudProgress(button));
                button.GuiInput += input =>
                {
                    if (button.Disabled || input is not InputEventMouseButton { Pressed: true } click ||
                        click.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
                    ActivateCustom(action.Id, click.ButtonIndex == MouseButton.Right, click.ShiftPressed);
                    button.AcceptEvent();
                };
                _customRow.AddChild(button);
                _customButtons.Add(action.Id, button);
            }
        }
        RebuildProductionPanel();
        RefreshStoredPanel();
        RefreshQuickOrders();
        if (_terminalActions is not null) FitTerminalProduction();
    }
    private IEnumerable<(ActionButtonBinding Binding, bool Production)> SelectedBindings(int type)
    {
        var presentation = _catalog!.Presentations[type];
        return (presentation.Actions ?? []).Select(binding => (binding, false))
            .Concat(presentation.Production.Select(binding => (binding, true)));
    }

    private static bool MatchesHotkey(string hotkey, Key code) => hotkey.Length != 0 && ActionCard.Hotkey(hotkey) == code;

    private bool HandleCustomKey(InputEventKey input, Key code)
    {
        if (input.CtrlPressed || input.AltPressed || input.MetaPressed) return false;
        if (_quickOrderKeys.TryGetValue(code, out var order))
            return _quickOrders[order].Button.Disabled || ActivateAction(order, input.ShiftPressed);
        if (_activeType >= 0 && ActiveRecipients().Length > 0)
            foreach (var action in _catalog!.Presentations[_activeType].Actions ?? [])
                if (MatchesHotkey(PanelHotkey(action), code)) { ActivateCustom(action.Id, false, input.ShiftPressed); return true; }
        foreach (var card in _productCards)
            if (MatchesHotkey(ProductionHotkey(card), code))
            {
                ActivateProduction(card.Recipe, false, input.ShiftPressed);
                return true;
            }
        foreach (int type in ProductionTypes())
        {
            foreach (var binding in _catalog!.Presentations[type].Production)
                if (binding.Hidden && MatchesHotkey(PanelHotkey(binding), code))
                {
                    ActivateProduction(_catalog.Units[type].Products.First(p => p.Id == binding.Id), false, input.ShiftPressed);
                    return true;
                }
            foreach (var upgrade in _catalog.Presentations[type].UpgradeButtons)
                if (MatchesHotkey(PanelHotkey(upgrade), code))
                {
                    ActivateUpgrade(_catalog.Units[type].Upgrades.First(u => u.Id == upgrade.Id));
                    return true;
                }
        }
        return false;
    }
    private bool CycleCommandType(bool previous)
    {
        if (_panelTypes.Length == 0) return false;
        int current = Array.IndexOf(_panelTypes, _activeType);
        ChangeCommandType(_panelTypes[(current + (previous ? _panelTypes.Length - 1 : 1)) % _panelTypes.Length]);
        return true;
    }

    private void ChangeCommandType(int type)
    {
        if (_activeType == type) return;
        _activeType = type;
        _armedCustom = null;
        if (HasProductionMenu(type)) FollowProductionSelection();
        RebuildCommandPanel();
    }
    private WeaponPose? AbilityPose(EntityId id, string action) => MountedAbilityPose(_selectionPoses[id], action);
    private WeaponPose? MountedAbilityPose(EntityPose pose, string action)
    {
        var type = _catalog!.Units[pose.UnitType];
        var skill = type.Abilities.First(a => a.Id == action);
        return _availability.Mounted(type, pose, skill);
    }
    private IEnumerable<EntityId> ActionRecipients(AbilityDefinition action) =>
        Controlled().Where(id => ActionCard.Supports(_catalog!, _activeType, action, _selectionPoses[id]));

    private EntityId CustomTarget(AbilityDefinition action, EntityId id, EntityPose? picked)
    {
        if (picked is not { } target) return default;
        var actor = _selectionPoses[id];
        var type = _catalog!.Units[actor.UnitType];
        var ability = type.Abilities.First(candidate => candidate.Id == action.Id);
        return AbilityTarget(ability, type, target, actor.Presentation.Owner) ? target.Id : default;
    }

    private bool CanCastAtGround(AbilityDefinition action, EntityId id) =>
        _catalog!.Units[_selectionPoses[id].UnitType].Abilities.First(candidate => candidate.Id == action.Id).GroundTarget;

    private void ResetActionTargeting()
    {
        ResetPlacementRotation();
        _armedAction = null; _armedCustom = null; _armedGlobal = null;
        _placing = false; _productionPlacement = null; _sitePlacement = null; _pointerDown = false;
    }

    private void ActivateCustom(string id, bool right, bool shift)
    {
        var ability = _activeType < 0 ? null : _catalog!.Units[_activeType].Abilities.FirstOrDefault(a => a.Id == id);
        if (ability is null)
        {
            if (_productCards.FirstOrDefault(card => card.Recipe.Id == id) is { } product)
                ActivateProduction(product.Recipe, right, shift);
            return;
        }
        var ids = ActionRecipients(ability).ToArray();
        if (ids.Length == 0 || _session is null) return;
        _panelDirty = true;
        ResetActionTargeting();
        if (ability.Kind is AbilityKind.Submerge or AbilityKind.ActiveSonar)
        {
            if (!right) _session.Submit(CommandKind.UseAbility, recipients: new(ids), action: id);
            return;
        }
        if (right)
        {
            if (ability.Kind is AbilityKind.Capture or AbilityKind.Recon or AbilityKind.Deploy) return;
            bool enabled = !ids.All(entity => ability.Kind switch
            {
                AbilityKind.Build => _selectionPoses[entity].AutoBuild,
                AbilityKind.Harvest => _selectionPoses[entity].Supply.Automatic,
                _ => AbilityPose(entity, id)?.AutoCast == true
            });
            _session.Submit(CommandKind.SetAutoCast, recipients: new(ids), action: id, enabled: enabled);
        }
        else _armedCustom = id;
        _notice = "";
        UpdateRtsCursor();
    }
    private bool HandleCustomTarget(InputEventMouseButton click, WorldPosition point, EntityPose? picked, ContactKnowledge? radar = null)
    {
        if (_armedCustom is not { } action) return false;
        _panelDirty = true;
        if (click.ButtonIndex == MouseButton.Right) { _armedCustom = null; return true; }
        if (click.ButtonIndex != MouseButton.Left) return true;
        var type = _catalog!.Units[_activeType]; var ability = type.Abilities.First(a => a.Id == action);
        var ids = ActionRecipients(ability).ToArray();
        if (picked is null && radar is { } mark && Orders.Contacts.SubmitAbility(mark, ability, ids, click.ShiftPressed))
        {
            _rtsOverlay?.Orders.Reveal();
            _armedCustom = null;
            return true;
        }
        if (picked is { } bridge && IsBridgeTarget(bridge) && ability.Kind == AbilityKind.Weapon &&
            type.Weapons.Any(m => m.Id == ability.Mount && m.Weapon.Effect == WeaponEffect.Repair))
        {
            if (IssueAction(UnitActionKind.Repair, point, bridge.Id, click.ShiftPressed)) _armedCustom = null;
            return true;
        }
        EntityId target;
        if (ability.Kind == AbilityKind.Build && PickProject(point) is { } project)
        {
            target = project.Id;
            ids = ids.Where(id => _selectionPoses[id].Presentation.Owner == project.Owner).ToArray();
        }
        else
        {
            var targets = ids.Select(id => (Id: id, Target: CustomTarget(ability, id, picked))).ToArray();
            target = targets.FirstOrDefault(entry => entry.Target != default).Target;
            ids = target != default ? targets.Where(entry => entry.Target != default).Select(entry => entry.Id).ToArray()
                : ids.Where(id => CanCastAtGround(ability, id)).ToArray();
        }
        if (ids.Length == 0) { _notice = "orders.select-a-valid-ability-target"; return true; }
        _session!.Submit(CommandKind.UseAbility, point, recipients: new(ids), targetEntity: target, action: action,
            queued: click.ShiftPressed && ability.Kind is (AbilityKind.Build or AbilityKind.Capture or AbilityKind.Deploy));
        _rtsOverlay?.Orders.Reveal();
        if (ability.Kind == AbilityKind.Recon) RememberReconLine(ids, action, point);
        _armedCustom = null; return true;
    }
    private bool ContextCapture(EntityPose target, bool queued)
    {
        var ids = Controlled().Where(id =>
        {
            var pose = _selectionPoses[id];
            return pose.Presentation.Owner == CommandOwner && !pose.Construction.Active &&
                _catalog!.Units[pose.UnitType].Abilities.Any(a => a.Kind == AbilityKind.Capture);
        }).ToArray();
        if (ids.Length == 0) return false;
        _session!.Submit(CommandKind.CaptureTarget, recipients: new(ids), targetEntity: target.Id, queued: queued);
        return true;
    }
    private void UpdateCommandPanel(FrameExchange.FrameLease frame)
    {
        if (_availability.Tick != frame.Tick || _availability.Viewer != frame.Viewer)
            _availability.Update(frame);
        if (_panelTick == frame.Tick && !_panelDirty) return;
        UpdateQuickSelector(frame);
        _panelTick = frame.Tick; _panelDirty = false;
        RefreshStoredPanel();
        RefreshQuickOrders();
        UpdateGlobalActions(frame);
        if (_displayTasks.Length < frame.Tasks.Length) Array.Resize(ref _displayTasks, frame.Tasks.Length);
        frame.Tasks.CopyTo(_displayTasks); _displayTaskCount = frame.Tasks.Length;
        if (_productionPlacement is { } placement)
        { bool present = false; foreach (var task in frame.Tasks) if (task.Id == placement.Id) { present = true; break; }
            if (!present) { _productionPlacement = null; _placing = false; ResetPlacementRotation(); } }
        if (_tasksRow is null || _catalog is null) return;
        var ids = ProductionRecipients();
        UpdateProductCards(ids, frame.TickRate);
        UpdateUpgradeButtons();
        foreach (var card in _activeType < 0 ? [] : ActionCard.ForType(_catalog, _activeType))
        {
            var action = card.Binding;
            if (!_customButtons.TryGetValue(action.Id, out var button)) continue;
            string status = ""; bool auto = false; double progress = 0;
            var ability = card.Ability;
            var recipients = ActionRecipients(ability).ToArray();
            string key = PanelHotkey(action);
            string shortcut = key.Length == 0 ? "" : $" [{key}]";
            string caption = key.Length == 0 ? Loc.Text(action.Label) : $"{key} · {Loc.Text(action.Label)}";
            if (ability.Kind == AbilityKind.Submerge)
            {
                bool diving = recipients.Length > 0 && recipients.All(id => _selectionPoses[id].Submergence.Diving);
                bool moving = recipients.Any(id => _selectionPoses[id].Submergence is { Depth: > 0 and < 1 });
                button.Text = _terminal is null ? caption : "";
                string depthStatus = diving ? (moving ? Loc.Text("orders.diving") : Loc.Text("orders.submerged")) :
                    (moving ? Loc.Text("orders.surfacing") : Loc.Text("orders.surfaced"));
                button.TooltipText = $"{Loc.Text(action.Label)}{shortcut}\n{depthStatus}";
                button.Disabled = recipients.Length == 0;
                button.Modulate = diving ? ActiveButtonColor : Colors.White;
                _cooldowns[action.Id].Visible = false;
                continue;
            }
            if (ability.Kind is AbilityKind.ActiveSonar or AbilityKind.Deploy)
            {
                bool sonar = ability.Kind == AbilityKind.ActiveSonar;
                bool active = sonar && recipients.Any(id =>
                {
                    var pose = _selectionPoses[id];
                    var type = _catalog.Units[pose.UnitType];
                    return type.States.Contains("active-sonar") &&
                        (pose.Presentation.States & type.StateMask("active-sonar")) != 0;
                });
                button.Text = _terminal is null ? caption : "";
                button.TooltipText = sonar
                    ? Loc.Format("orders.sonar-help", Loc.Text(action.Label), shortcut, (active ? Loc.Text("orders.on") : Loc.Text("orders.off")))
                    : Loc.Format("orders.water-target", Loc.Text(action.Label), shortcut, ability.Cost);
                button.Disabled = recipients.Length == 0;
                button.Modulate = active || _armedCustom == action.Id ? ActiveButtonColor : Colors.White;
                _cooldowns[action.Id].Visible = false;
                continue;
            }
            if (ability.Kind == AbilityKind.Capture)
            {
                var casts = recipients.Select(id => _selectionPoses[id].Order).Where(o => o.Kind == UnitActionKind.Capture && o.CaptureDuration > 0).ToArray();
                progress = casts.Length == 0 ? 0 : casts.Max(o => 100.0 * o.CaptureProgress / o.CaptureDuration);
                button.Text = _terminal is null ? $"{caption} {progress:0}%"
                    : "";
                button.TooltipText = Loc.Format("orders.capture-help", Loc.Text(action.Label), shortcut);
                button.Disabled = recipients.Length == 0 || recipients.All(id => _selectionPoses[id].Construction.Active); _cooldowns[action.Id].Value = progress;
                if (_terminal is not null) _cooldowns[action.Id].Visible = progress > 0;
                button.Modulate = _armedCustom == action.Id ? ActiveButtonColor : Colors.White;
                continue;
            }
            if (ability.Kind == AbilityKind.Build)
            {
                auto = recipients.Length > 0 && recipients.All(id => _selectionPoses[id].AutoBuild);
                if (!auto && recipients.Any(id => _selectionPoses[id].AutoBuild)) status = Loc.Text("orders.auto");
                button.TooltipText = Loc.Format("orders.construction-help", Loc.Text(action.Label), shortcut);
            }
            else if (ability.Kind == AbilityKind.Harvest)
            {
                auto = recipients.Length > 0 && recipients.All(id => _selectionPoses[id].Supply.Automatic);
                string destination = _catalog.Units[_activeType].DroneEscort?.Role == DroneEscortRole.Supply ? Loc.Text("orders.a-mine") : Loc.Text("orders.a-mine-or-supply-center");
                button.TooltipText = Loc.Format("orders.harvest-help", shortcut, destination);
            }
            else
            {
                var availability = AbilityStatus(recipients.Select(id => _selectionPoses[id]), action.Id);
                string badge = AbilityBadge(availability);
                if (_abilityBadges.TryGetValue(action.Id, out var label)) label.Text = badge;
                var states = recipients.Select(id => AbilityPose(id, action.Id)).OfType<WeaponPose>().ToArray();
                auto = states.Length > 0 && states.All(p => p.AutoCast);
                progress = availability.Duration > 0 ? 100.0 * availability.Remaining / availability.Duration : 0;
                status = badge.Length > 0 ? $" {badge}" : "";
                if (states.Any(p => p.AutoCast) && !auto) status += Loc.Text("orders.auto");
                button.TooltipText = Loc.Format("orders.target-help", Loc.Text(action.Label), shortcut);
                if (ability.Kind == AbilityKind.Weapon) button.TooltipText += Loc.Text("orders.right-click-to-toggle-autocast");
            }
            if (_terminal is null)
                button.Text = caption + status + (auto ? " ↻" : "");
            else
                button.TooltipText += (status.Length > 0 ? $"\n{status.Trim()}" : "") + (auto ? Loc.Text("orders.autocast-enabled") : "");
            bool armed = _armedCustom == action.Id;
            button.Disabled = recipients.Length == 0;
            button.Modulate = armed ? ActiveButtonColor : auto ? new(0.55f, 1, 0.65f) : Colors.White;
            _cooldowns[action.Id].Value = Math.Clamp(progress, 0, 100);
            if (_terminal is not null) _cooldowns[action.Id].Visible = progress > 0;
        }
        var selected = ids.ToHashSet();
        if (_terminal is not null)
        {
            UpdateTerminalQueue(_displayTasks.Take(_displayTaskCount).Where(t => selected.Contains(t.Producer)).OrderBy(t => t.Id).ToArray());
            FitTerminalProduction();
            return;
        }
        var tasks = _displayTasks.Take(_displayTaskCount).Where(t => selected.Contains(t.Producer)).Select(t =>
        { var producer = _catalog.Units[_selectionPoses[t.Producer].UnitType]; return (Task: t, Action: producer.Products[t.Product].Id, Queue: producer.TaskQueues[t.Queue].Id); }).ToArray();
        string signature = string.Join(';', tasks.Select(t => $"{t.Task.Id}:{t.Task.Ready}"));
        if (signature != _taskSignature)
        {
            _taskSignature = signature; ClearChildren(_tasksRow); _taskButtons.Clear();
            foreach (var group in tasks.GroupBy(t => t.Queue + ":" + t.Action + ":" + t.Task.Repeat))
            {
                var first = group.First(); string action = first.Action, queue = first.Queue; bool repeat = first.Task.Repeat;
                var button = IconButton("", UnitIcon(first.Task.UnitType), 100);
                var bar = new ProgressBar { ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Ignore, AnchorTop = 1, AnchorBottom = 1, AnchorRight = 1, OffsetTop = -4 }; button.AddChild(bar);
                button.GuiInput += input => { if (input is InputEventMouseButton { Pressed: true } click && click.ButtonIndex is MouseButton.Left or MouseButton.Right && ProductionRecipients() is { Length: > 0 } recipients)
                    { _session!.Submit(CommandKind.CancelTasks, recipients: new(recipients), action: action, queue: queue, repeat: repeat, amount: click.ButtonIndex == MouseButton.Right ? int.MaxValue : click.ShiftPressed ? 5 : 1); button.AcceptEvent(); } };
                _tasksRow.AddChild(button); _taskButtons.Add(group.Key, (button, bar));
            }
        }
        foreach (var group in tasks.GroupBy(t => t.Queue + ":" + t.Action + ":" + t.Task.Repeat))
        {
            var (button, bar) = _taskButtons[group.Key]; var first = group.First(); bool ready = group.Any(t => t.Task.Ready);
            button.Text = $"×{group.Count()}{(first.Task.Repeat ? " ∞" : "")}{(ready ? " ✓" : "")}";
            button.TooltipText = Loc.Text(_catalog.Presentations[first.Task.UnitType].Name) + Loc.Format("orders.cancel-help", first.Queue);
            bar.Value = group.Max(t => 100.0 * t.Task.Progress / t.Task.Duration);
        }
        _taskScroll!.Visible = tasks.Length > 0;
    }

    private void UpdateTerminalQueue(TaskPose[] tasks) => _queue!.Update(tasks);

    private void CancelStack(IEnumerable<TaskPose> tasks)
    {
        try
        {
            foreach (var task in tasks)
            {
                if (!ProductionRecipients().Contains(task.Producer)) return;
                var type = _catalog!.Units[_selectionPoses[task.Producer].UnitType];
                _session!.Submit(ProductionCard.CancelTask(type, task, new([task.Producer])));
            }
        }
        catch (InvalidOperationException) when (_session?.Network is not null)
        {
            _notice = "orders.some-orders-could-not-be-canceled";
        }
    }
}
