using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Content;

public partial class Sandbox
{
    private ModelCatalog? _modelCatalog;
    private HBoxContainer? _typeRow;
    private BoxContainer? _tasksRow;
    private Container? _customRow;
    private ScrollContainer? _typeScroll, _taskScroll;
    private readonly Dictionary<string, Texture2D> _hudGlyphs = new();
    private readonly Dictionary<long, (Button Button, ProgressBar Progress, Label Badge)> _terminalQueueButtons = new();
    private readonly Dictionary<string, Button> _customButtons = new();
    private readonly Dictionary<string, (Button Button, ProgressBar Progress)> _taskButtons = new();
    private readonly Dictionary<string, ProgressBar> _cooldowns = new();
    private readonly Dictionary<string, Label> _abilityBadges = new();
    private readonly Dictionary<int, Texture2D?> _icons = new();
    private int[] _panelTypes = []; private int _activeType = -1;
    private long _panelRevision = -1, _panelInputRevision = -1, _displayTick; private int _displayRate = 25;
    private WeaponPose[] _displayWeapons = []; private int _displayWeaponCount;
    private TaskPose[] _displayTasks = []; private int _displayTaskCount;
    private string? _armedCustom;
    private TaskPose? _productionPlacement;
    private string _taskSignature = "";
    private EntityId[] _activeRecipients = [];
    private long _panelTick = -1; private bool _panelDirty = true;
    private EntityId[] ActiveRecipients() => _issuingOrdersAlongsideRally ? _activeRecipients.Where(IsContextRecipient).ToArray() : _activeRecipients;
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
        _cancelProject = new Button { Text = "Отменить проект · Delete", FocusMode = Control.FocusModeEnum.None, Visible = false };
        _cancelProject.Pressed += CancelProject;
        column.AddChild(_cancelProject);
    }
    private static void ClearChildren(Node node) { foreach (var child in node.GetChildren()) { node.RemoveChild(child); child.QueueFree(); } }
    private Button IconButton(string text, Texture2D? icon, int width = 84)
    {
        var button = new Button { Text = text, Icon = icon, ExpandIcon = true, CustomMinimumSize = new(width, 42), FocusMode = Control.FocusModeEnum.None };
        if (_terminal is not null) button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.AddThemeConstantOverride("icon_max_width", 30); button.AddThemeFontSizeOverride("font_size", 12); return button;
    }
    private Texture2D HudGlyph(string name)
    {
        if (!_hudGlyphs.TryGetValue(name, out var glyph))
            _hudGlyphs.Add(name, glyph = GD.Load<Texture2D>($"res://resources/ui/hud/{name}.svg"));
        return glyph;
    }

    private static Button HudTile(Texture2D? icon, string name, string badge = "", int size = 44, int iconWidth = 22)
    {
        var button = new Button { Icon = icon, ExpandIcon = true, IconAlignment = HorizontalAlignment.Center,
            AccessibilityName = name, CustomMinimumSize = new(size, size), FocusMode = Control.FocusModeEnum.None };
        button.AddThemeConstantOverride("icon_max_width", iconWidth);
        if (badge.Length > 0) AddHudBadge(button).Text = badge;
        return button;
    }

    private static Label AddHudBadge(Button button)
    {
        var label = new Label { HorizontalAlignment = HorizontalAlignment.Right, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", 10);
        button.AddChild(label);
        label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        label.OffsetRight = -4;
        label.OffsetTop = 1;
        return label;
    }

    private Button CatalogueTile(string text, Texture2D? icon)
    {
        var button = IconButton(text, icon, 76);
        button.CustomMinimumSize = new(76, 64);
        button.IconAlignment = HorizontalAlignment.Center;
        button.VerticalIconAlignment = VerticalAlignment.Top;
        button.AddThemeConstantOverride("icon_max_width", 32);
        button.AddThemeFontSizeOverride("font_size", 11);
        return button;
    }

    private static ProgressBar AddHudProgress(Button button)
    {
        var bar = new ProgressBar { ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Ignore,
            AnchorTop = 1, AnchorBottom = 1, AnchorRight = 1, OffsetTop = -5, OffsetBottom = -2, OffsetLeft = 3, OffsetRight = -3 };
        button.AddChild(bar);
        return bar;
    }

    private void RefreshCommandSelection()
    {
        if (_typeRow is null || _catalog is null) return;
        if (_panelRevision == _selection.Revision && (_opponentProfile is null ||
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
    private void RebuildCommandPanel()
    {
        if (_typeRow is null || _customRow is null) return;
        _sitePlacement = null;
        ResetPlacementRotation();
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
            string name = _catalog!.Presentations[type].Name;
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
            foreach (var action in _catalog!.Presentations[_activeType].Actions ?? [])
            {
                if (action.Hidden) continue;
                var icon = action.Icon is not null ? GD.Load<Texture2D>(action.Icon) : HudGlyph(action.Id switch
                {
                    "repair" => "action-repair",
                    "capture" => "action-capture",
                    "build" => "action-deploy",
                    "harvest" => "action-rally",
                    _ => "action-scan"
                });
                var button = _terminal is null ? IconButton(action.Label, action.Icon is null ? UnitIcon(_activeType) : icon, 120)
                    : HudTile(icon, action.Label);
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

    private static bool MatchesHotkey(string hotkey, Key code)
    {
        if (hotkey.Length == 0) return false;
        string name = hotkey.Length == 1 && char.IsDigit(hotkey[0]) ? "Key" + hotkey : hotkey;
        if (!Enum.TryParse<Key>(name, true, out var key))
            throw new InvalidOperationException("Unknown custom hotkey: " + hotkey);
        return key == code;
    }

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
        var type = _catalog!.Units[pose.UnitType]; var skill = type.Abilities.First(a => a.Id == action);
        if (skill.Kind != AbilityKind.Weapon) return null;
        int mount = 0; while (mount < type.Weapons.Count && type.Weapons[mount].Id != skill.Mount) mount++;
        int offset = pose.WeaponOffset + mount;
        return offset >= 0 && offset < _displayWeaponCount && _displayWeapons[offset].Entity == pose.Id ? _displayWeapons[offset] : null;
    }
    private IEnumerable<EntityId> ActionRecipients(AbilityDefinition action)
    {
        var active = _catalog!.Units[_activeType];
        WeaponEffect? effect = action.Kind == AbilityKind.Weapon
            ? active.Weapons.First(mount => mount.Id == action.Mount).Weapon.Effect : null;
        foreach (var id in Controlled())
        {
            var actor = _selectionPoses[id];
            if (actor.Construction.Active) continue;
            if (actor.UnitType == _activeType) { yield return id; continue; }
            if (_catalog.Presentations[actor.UnitType].Actions?.Any(binding => binding.Id == action.Id && !binding.Hidden) != true) continue;
            var type = _catalog.Units[actor.UnitType];
            if (type.Abilities.FirstOrDefault(candidate => candidate.Id == action.Id && candidate.Kind == action.Kind) is not { } ability) continue;
            if (effect is null || type.Weapons.First(mount => mount.Id == ability.Mount).Weapon.Effect == effect) yield return id;
        }
    }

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
    private bool HandleCustomTarget(InputEventMouseButton click, WorldPosition point, EntityPose? picked)
    {
        if (_armedCustom is not { } action) return false;
        _panelDirty = true;
        if (click.ButtonIndex == MouseButton.Right) { _armedCustom = null; return true; }
        if (click.ButtonIndex != MouseButton.Left) return true;
        var type = _catalog!.Units[_activeType]; var ability = type.Abilities.First(a => a.Id == action);
        var ids = ActionRecipients(ability).ToArray();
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
        if (ids.Length == 0) { _notice = "Выберите допустимую цель способности."; return true; }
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
    private bool ContextRepair(EntityPose target)
    {
        foreach (var id in Controlled())
        {
            var unit = _selectionPoses[id]; var type = _catalog!.Units[unit.UnitType];
            var ability = type.Abilities.FirstOrDefault(a => a.Kind == AbilityKind.Weapon &&
                type.Weapons.First(m => m.Id == a.Mount).Weapon.Effect == WeaponEffect.Repair && AbilityTarget(a, type, target));
            if (ability is null) continue;
            var recipients = Controlled().Where(e => _selectionPoses[e].UnitType == unit.UnitType && _selectionPoses[e].Presentation.Owner == target.Presentation.Owner);
            _session!.Submit(CommandKind.UseAbility, target.Current, targetEntity: target.Id, recipients: new(recipients), action: ability.Id); return true;
        }
        return false;
    }
    private void UpdateCommandPanel(FrameExchange.FrameLease frame)
    {
        if (_panelTick == frame.Tick && !_panelDirty) return;
        UpdateQuickSelector(frame);
        _panelTick = frame.Tick; _panelDirty = false;
        RefreshStoredPanel();
        RefreshQuickOrders();
        _displayTick = frame.Tick; _displayRate = frame.TickRate;
        if (_displayWeapons.Length < frame.Weapons.Length) Array.Resize(ref _displayWeapons, frame.Weapons.Length);
        frame.Weapons.CopyTo(_displayWeapons); _displayWeaponCount = frame.Weapons.Length;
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
        var actions = _activeType < 0 ? null : _catalog.Presentations[_activeType].Actions;
        foreach (var action in actions ?? [])
        {
            if (!_customButtons.TryGetValue(action.Id, out var button)) continue;
            string status = ""; bool auto = false; double progress = 0;
            var ability = _catalog.Units[_activeType].Abilities.First(a => a.Id == action.Id);
            var recipients = ActionRecipients(ability).ToArray();
            string key = PanelHotkey(action);
            string shortcut = key.Length == 0 ? "" : $" [{key}]";
            string caption = key.Length == 0 ? action.Label : $"{key} · {action.Label}";
            if (ability.Kind == AbilityKind.Submerge)
            {
                bool diving = recipients.Length > 0 && recipients.All(id => _selectionPoses[id].Submergence.Diving);
                bool moving = recipients.Any(id => _selectionPoses[id].Submergence is { Depth: > 0 and < 1 });
                button.Text = _terminal is null ? caption : "";
                string depthStatus = diving ? (moving ? "Погружается" : "Под водой") :
                    (moving ? "Всплывает" : "На поверхности");
                button.TooltipText = $"{action.Label}{shortcut}\n{depthStatus}";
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
                    ? $"{action.Label}{shortcut}\n{(active ? "Включён" : "Выключен")}\nАктивный сонар выдаёт подлодку."
                    : $"{action.Label}{shortcut}\n{ability.Cost} кредитов. Укажите точку на воде.";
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
                button.TooltipText = $"{action.Label}{shortcut}\nЛКМ/хоткей → чужой или нейтральный объект. Сохраняет HP.";
                button.Disabled = recipients.Length == 0 || recipients.All(id => _selectionPoses[id].Construction.Active); _cooldowns[action.Id].Value = progress;
                if (_terminal is not null) _cooldowns[action.Id].Visible = progress > 0;
                button.Modulate = _armedCustom == action.Id ? ActiveButtonColor : Colors.White;
                continue;
            }
            if (ability.Kind == AbilityKind.Build)
            {
                auto = recipients.Length > 0 && recipients.All(id => _selectionPoses[id].AutoBuild);
                if (!auto && recipients.Any(id => _selectionPoses[id].AutoBuild)) status = " ±авто";
                button.TooltipText = $"{action.Label}{shortcut}\nЛКМ — помочь своей стройке. ПКМ — автопомощь стройке в радиусе, пока нет приказов.";
            }
            else if (ability.Kind == AbilityKind.Harvest)
            {
                auto = recipients.Length > 0 && recipients.All(id => _selectionPoses[id].Supply.Automatic);
                string destination = _catalog.Units[_activeType].DroneEscort?.Role == DroneEscortRole.Supply ? "шахту" : "шахту или центр снабжения";
                button.TooltipText = $"Добыча{shortcut}\nЛКМ — назначить {destination}. ПКМ — переключить автоматическую добычу.";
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
                if (states.Any(p => p.AutoCast) && !auto) status += " ±авто";
                button.TooltipText = $"{action.Label}{shortcut}\nЛКМ/хоткей — выбрать цель. Один исполнитель на приказ.";
                if (ability.Kind == AbilityKind.Weapon) button.TooltipText += "\nПКМ — автоприменение.";
            }
            if (_terminal is null)
                button.Text = caption + status + (auto ? " ↻" : "");
            else
                button.TooltipText += (status.Length > 0 ? $"\n{status.Trim()}" : "") + (auto ? "\nАвтоприменение включено." : "");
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
            button.TooltipText = _catalog.Presentations[first.Task.UnitType].Name + $" · {first.Queue}\nЛКМ: −1 · Shift: −5 · ПКМ: вся стопка";
            bar.Value = group.Max(t => 100.0 * t.Task.Progress / t.Task.Duration);
        }
        _taskScroll!.Visible = tasks.Length > 0;
    }

    private void UpdateTerminalQueue(TaskPose[] tasks)
    {
        string signature = string.Join(';', tasks.Select(task => task.Id));
        if (signature != _taskSignature)
        {
            _taskSignature = signature;
            ClearChildren(_tasksRow!);
            _terminalQueueButtons.Clear();
            var tiles = new List<(TaskPose[] Orders, bool Active)>();
            foreach (var queue in tasks.GroupBy(task => (task.Producer, task.Queue)))
            {
                var orders = queue.ToArray();
                tiles.Add(([orders[0]], true));
                for (int first = 1, end; first < orders.Length; first = end)
                {
                    var order = orders[first];
                    end = first + 1;
                    while (end < orders.Length && orders[end].Product == order.Product && orders[end].Repeat == order.Repeat)
                        end++;
                    tiles.Add((orders[first..end], false));
                }
            }
            foreach (var (orders, active) in tiles.OrderBy(tile => tile.Orders[0].Id))
                AddTerminalQueueTile(orders, active);
        }
        foreach (var task in tasks)
        {
            if (!_terminalQueueButtons.TryGetValue(task.Id, out var tile) || !tile.Progress.Visible) continue;
            tile.Badge.Text = (task.Repeat ? "∞" : "") + (task.Ready ? "✓" : "");
            tile.Button.TooltipText = $"{tile.Button.AccessibilityName} · {(task.Ready ? "Готово" : $"{100.0 * task.Progress / task.Duration:0}%")}";
            tile.Progress.Value = 100.0 * task.Progress / task.Duration;
        }
        _taskScroll!.Visible = tasks.Length > 0;
    }
    private void AddTerminalQueueTile(TaskPose[] orders, bool active)
    {
        var task = orders[0];
        var type = _catalog!.Units[_selectionPoses[task.Producer].UnitType];
        string action = type.Products[task.Product].Id, queue = type.TaskQueues[task.Queue].Id;
        string name = _catalog.Presentations[task.UnitType].Name;
        var button = HudTile(UnitIcon(task.UnitType), $"Отменить заказ «{name}»", size: QueueTileSize, iconWidth: 36);
        button.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        var bar = AddHudProgress(button);
        bar.Visible = active;
        var badge = AddHudBadge(button);
        if (active)
            button.AddThemeStyleboxOverride("normal", TerminalBox(new("#16343c"), HudCyan, 4));
        else
        {
            badge.Text = $"×{orders.Length}" + (task.Repeat ? " ∞" : "");
            button.TooltipText = $"{name} · {orders.Length} в очереди\nЛКМ отменяет последний заказ в стопке, Shift — до пяти, ПКМ — всю стопку";
            button.AccessibilityName = $"{name} · {orders.Length} в очереди";
        }
        button.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { Pressed: true } click ||
                click.ButtonIndex is not (MouseButton.Left or MouseButton.Right) ||
                !ProductionRecipients().Contains(task.Producer)) return;

            int amount = click.ButtonIndex == MouseButton.Right ? orders.Length : click.ShiftPressed ? 5 : 1;
            try
            {
                var recipient = new EntitySet([task.Producer]);
                foreach (var order in orders.Reverse().Take(amount))
                    _session!.Submit(CommandKind.CancelTasks, recipients: recipient, action: action, queue: queue,
                        repeat: task.Repeat, taskId: order.Id);
            }
            catch (InvalidOperationException) when (_session?.Network is not null)
            {
                _notice = "Не все заказы удалось отменить. Проверьте очередь после следующего тика.";
            }
            button.AcceptEvent();
        };
        _tasksRow!.AddChild(button);
        _terminalQueueButtons.Add(task.Id, (button, bar, badge));
    }

}
