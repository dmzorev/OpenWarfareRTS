using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private const int QuickSlotsPerPage = 10;
    private static readonly (QuickSelectorType Type, string Icon, string Label)[] QuickCategories =
    [
        (QuickSelectorType.None, "quick-group", "Группы"),
        (QuickSelectorType.Builders, "quick-builders", "Строители"),
        (QuickSelectorType.Supply, "quick-support", "Центры снабжения"),
        (QuickSelectorType.Barracks, "quick-barracks", "Бараки"),
        (QuickSelectorType.Factory, "quick-factories", "Заводы"),
        (QuickSelectorType.Airfields, "quick-airfields", "Аэродромы и вертолётные площадки")
    ];
    private readonly Dictionary<QuickSelectorType, List<EntityId>> _quickSlots = [];
    private readonly Dictionary<EntityId, QuickSelectorType> _quickActors = [];
    private readonly Dictionary<QuickSelectorType, Button> _quickTabs = [];
    private readonly List<Button> _quickNumbers = [];
    private VBoxContainer? _quickSelector;
    private Button? _quickPrevious, _quickNext;
    private Label? _quickPageText;
    private QuickSelectorType _quickTab, _quickProductionType;
    private int _quickPage, _quickProductionSlot;
    private EntityId _quickProducer;
    private EntityId[] _quickProducers = [];
    private uint QuickSelectorOwner => PlayerFog || _networkMode != 0 ? _fogViewer : 1;

    private void AddQuickSelector(Container parent)
    {
        _quickSelector = new VBoxContainer { Name = "QuickSelector" };
        parent.AddChild(_quickSelector);
        _rtsPanels.Add(_quickSelector);
        var categories = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _quickSelector.AddChild(categories);
        foreach (var (type, icon, label) in QuickCategories)
        {
            _quickSlots.Add(type, []);
            var button = HudTile(HudGlyph(icon), label, size: 32, iconWidth: 22);
            button.TooltipText = label;
            button.Pressed += () => UseQuickCategory(type);
            _quickTabs.Add(type, button);
            categories.AddChild(button);
        }
        var numbers = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        numbers.AddThemeConstantOverride("separation", 2);
        _quickSelector.AddChild(numbers);
        for (int index = 0; index <= QuickSlotsPerPage; index++)
        {
            int slot = index;
            var button = new Button { FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new(slot == 0 ? 32 : 20, 26) };
            button.AddThemeFontSizeOverride("font_size", 11);
            button.GuiInput += input =>
            {
                if (button.Disabled || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
                UseQuickSlot(slot == 0 ? 0 : _quickPage * QuickSlotsPerPage + slot, click.ShiftPressed, click.DoubleClick);
                button.AcceptEvent();
            };
            _quickNumbers.Add(button);
            numbers.AddChild(button);
        }
        var pages = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _quickSelector.AddChild(pages);
        _quickPrevious = TerminalButton("‹", "Предыдущие номера", () => { _quickPage--; RefreshQuickSelectorButtons(); });
        _quickPageText = new Label();
        _quickNext = TerminalButton("›", "Следующие номера", () => { _quickPage++; RefreshQuickSelectorButtons(); });
        pages.AddChild(_quickPrevious);
        pages.AddChild(_quickPageText);
        pages.AddChild(_quickNext);
        RefreshQuickSelectorButtons();
    }

    private void ResetQuickSelector()
    {
        foreach (var slots in _quickSlots.Values) slots.Clear();
        _quickTab = _quickProductionType = QuickSelectorType.None;
        _quickPage = _quickProductionSlot = 0;
        _quickProducer = default;
        _quickProducers = [];
        if (_terminalBuildTitle is not null) _terminalBuildTitle.Text = "СТРОИТЕЛЬСТВО И УЛУЧШЕНИЯ";
    }

    private void UpdateQuickSelector(FrameExchange.FrameLease frame)
    {
        if (_quickSelector is null || _catalog is null) return;
        _quickSelector.Visible = _session is { Replay: null };
        if (!_quickSelector.Visible) return;
        uint owner = QuickSelectorOwner;
        _quickActors.Clear();
        foreach (var pose in frame.Poses)
        {
            if (pose.Presentation.Owner != owner || pose.Construction.Active) continue;
            var type = _catalog.Presentations[pose.UnitType].QuickSelector;
            if (type != QuickSelectorType.None) _quickActors.Add(pose.Id, type);
        }

        // Preserve the surviving numbers and fill the lowest free slot for new actors.
        foreach (var (type, slots) in _quickSlots)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                var id = slots[i];
                if (id != default && _quickActors.TryGetValue(id, out var category) && category == type) _quickActors.Remove(id);
                else slots[i] = default;
            }
            int next = 0;
            foreach (var (id, _) in _quickActors.Where(pair => pair.Value == type).OrderBy(pair => pair.Key.Value))
            {
                while (next < slots.Count && slots[next] != default) next++;
                if (next == slots.Count) slots.Add(id);
                else slots[next] = id;
                next++;
            }
            while (slots.Count > 0 && slots[^1] == default) slots.RemoveAt(slots.Count - 1);
        }

        if (_quickProductionType != QuickSelectorType.None)
            ShowQuickProduction(_quickProductionType, _quickProductionSlot, _quickProducer);
        RefreshQuickSelectorButtons();
    }

    private EntityId QuickActor(int number)
    {
        var entries = _quickSlots[_quickTab];
        return number > 0 && number <= entries.Count && _selectionPoses.ContainsKey(entries[number - 1]) ? entries[number - 1] : default;
    }

    private EntityId[] QuickGroup(int number) => _selection.GroupMembers(number).ToArray()
        .Where(id => _selectionPoses.TryGetValue(id, out var pose) && Controls(pose.Presentation.Owner))
        .OrderBy(id => id.Value).ToArray();

    private void RefreshQuickSelectorButtons()
    {
        if (_quickNumbers.Count == 0) return;
        var slots = _quickSlots[_quickTab];
        int pages = Math.Max(1, (slots.Count + QuickSlotsPerPage - 1) / QuickSlotsPerPage);
        _quickPage = Math.Clamp(_quickPage, 0, pages - 1);
        foreach (var (type, button) in _quickTabs)
        {
            button.Disabled = type != QuickSelectorType.None && !_quickSlots[type].Any(_selectionPoses.ContainsKey);
            button.Modulate = type == _quickTab ? ActiveButtonColor : Colors.White;
        }
        _quickPrevious!.GetParent<Control>().Visible = pages > 1;
        _quickPrevious.Disabled = _quickPage == 0;
        _quickNext!.Disabled = _quickPage == pages - 1;
        _quickPageText!.Text = $"{_quickPage + 1}/{pages}";

        var all = _quickNumbers[0];
        all.Text = "All";
        all.Disabled = _quickTab == QuickSelectorType.None || !slots.Any(_selectionPoses.ContainsKey);
        all.Modulate = _quickTab != QuickSelectorType.None && _quickProductionType == _quickTab && _quickProductionSlot == 0
            ? ActiveButtonColor : Colors.White;
        all.TooltipText = _quickTab == QuickSelectorType.Builders ? "Выбрать всех строителей" : "Производство во всех зданиях категории";
        bool canCreateGroup = _quickTab == QuickSelectorType.None && CanIssue(UnitActionKind.Stop);
        for (int index = 1; index <= QuickSlotsPerPage; index++)
        {
            int number = _quickPage * QuickSlotsPerPage + index;
            var button = _quickNumbers[index];
            button.Text = number.ToString();
            if (_quickTab == QuickSelectorType.None)
            {
                int count = 0;
                bool selected = true;
                foreach (var member in _selection.GroupMembers(number))
                {
                    if (!_selectionPoses.TryGetValue(member, out var actor) || !Controls(actor.Presentation.Owner)) continue;
                    count++;
                    selected &= _selection.Contains(member);
                }
                button.Disabled = count == 0 && !canCreateGroup;
                button.Modulate = count > 0 && selected && count == _selection.Count ? ActiveButtonColor : Colors.White;
                button.TooltipText = count == 0 ? "Создать группу из выделения" : $"Группа {number} · {count} · Shift — добавить";
            }
            else
            {
                var id = QuickActor(number);
                button.Disabled = id == default;
                button.Modulate = id != default && (_quickProducer == id || _selection.Contains(id)) ? ActiveButtonColor : Colors.White;
                button.TooltipText = _selectionPoses.TryGetValue(id, out var pose)
                    ? _catalog!.Presentations[pose.UnitType].Name + (_quickTab == QuickSelectorType.Builders
                        ? " · Shift — добавить к выделению" : " · двойной клик — выделить · Shift — добавить") : "";
            }
        }
    }

    private void UseQuickCategory(QuickSelectorType type)
    {
        _quickTab = type;
        _quickPage = 0;
        if (type == QuickSelectorType.None) ShowQuickProduction(QuickSelectorType.None, 0, default);
        else if (type != QuickSelectorType.Builders)
        {
            for (int number = 1; number <= _quickSlots[type].Count; number++)
            {
                var actor = QuickActor(number);
                if (actor == default) continue;
                _quickPage = (number - 1) / QuickSlotsPerPage;
                ShowQuickProduction(type, number, actor);
                break;
            }
        }
        RefreshQuickSelectorButtons();
    }

    private void UseQuickSlot(int number, bool shift, bool doubleClick)
    {
        if (_quickTab == QuickSelectorType.None)
        {
            if (number != 0) UseControlGroup(number, shift, doubleClick, create: true);
        }
        else
        {
            var id = QuickActor(number);
            EntityId[] ids = number == 0 ? _quickSlots[_quickTab].Where(_selectionPoses.ContainsKey).ToArray()
                : id == default ? [] : [id];
            if (ids.Length == 0) return;
            if (_quickTab == QuickSelectorType.Builders || shift || doubleClick)
            {
                bool center = !shift && _quickTab == QuickSelectorType.Builders &&
                    (doubleClick || _selection.Ids.SequenceEqual(ids.OrderBy(member => member.Value).ToArray()));
                SelectQuickActors(ids, shift, center, primary: shift ? id : default);
            }
            else if (number != 0 && _selection.Contains(id))
            {
                ShowQuickProduction(_quickTab, number, id);
                CenterQuickActors(ids);
            }
            else ShowQuickProduction(_quickTab, number, id);
        }
        RefreshQuickSelectorButtons();
    }

    private void UseControlGroup(int number, bool additive, bool doubleClick, bool create)
    {
        var ids = QuickGroup(number);
        if (ids.Length > 0)
            SelectQuickActors(ids, additive, !additive && (doubleClick || _selection.Ids.SequenceEqual(ids)));
        else if (create && CanIssue(UnitActionKind.Stop))
        {
            _selection.StoreGroup(number);
            ShowQuickProduction(QuickSelectorType.None, 0, default);
        }
    }

    private void SelectQuickActors(EntityId[] ids, bool additive, bool center, EntityId primary = default)
    {
        _selectedProject = default;
        ShowQuickProduction(QuickSelectorType.None, 0, default);
        _selection.Change(ids, additive ? SelectionChange.Add : SelectionChange.Replace);
        if (primary != default) _selection.SetPrimary(primary);
        RefreshSelection();
        UpdateSelection(1);
        UpdateRtsCursor();
        if (center) CenterQuickActors(ids);
    }

    private void CenterQuickActors(EntityId[] ids) => CenterCamera(new(
        (float)ids.Average(id => _selectionPoses[id].Current.X) / WorldPosition.UnitsPerCell,
        (float)ids.Average(id => _selectionPoses[id].Current.Y) / WorldPosition.UnitsPerCell));

    private void ShowQuickProduction(QuickSelectorType type, int slot, EntityId producer)
    {
        EntityId[] ids = type == QuickSelectorType.None ? []
            : slot == 0 ? _quickSlots[type].Where(_selectionPoses.ContainsKey).ToArray()
            : slot <= _quickSlots[type].Count && _quickSlots[type][slot - 1] == producer && _selectionPoses.ContainsKey(producer) ? [producer] : [];
        if (ids.Length == 0) { type = QuickSelectorType.None; slot = 0; producer = default; }
        if (_quickProductionType == type && _quickProductionSlot == slot && _quickProducers.SequenceEqual(ids)) return;
        _quickProductionType = type;
        _quickProductionSlot = slot;
        _quickProducer = producer;
        _quickProducers = ids;
        _sitePlacement = null;
        if (_productionPlacement is not null) { _productionPlacement = null; _placing = false; }
        if (_terminalBuildTitle is not null)
        {
            var label = QuickCategories.First(category => category.Type == type).Label;
            _terminalBuildTitle.Text = type == QuickSelectorType.None ? "СТРОИТЕЛЬСТВО И УЛУЧШЕНИЯ"
                : slot == 0 ? $"{label} · All" : $"{label} · {slot}";
        }
        RebuildProductionPanel();
    }
}
