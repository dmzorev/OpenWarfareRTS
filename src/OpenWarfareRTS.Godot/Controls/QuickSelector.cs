using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Stable numbered groups and production slots. Browsing a catalogue need not change world selection.</summary>
internal sealed class QuickSelector
{
    private readonly IOrderView _view;
    private readonly Action<EntityId[], bool, EntityId> _select;
    private readonly Action<EntityId[]> _center;
    private readonly Action<bool> _productionChanged;
    private SelectionState Selection => _view.Selection;
    private bool Exists(EntityId id) => _view.TryPose(id, out _);
    private bool CanGroup()
    {
        foreach (var id in Selection.Ids)
            if (!_view.TryPose(id, out var actor) || !_view.Controlled(actor)) return false;
        return Selection.Count > 0;
    }

    private long _scanTick = -1;
    private uint _scanOwner;

    internal const int SlotsPerPage = 10;
    private static readonly (QuickSelectorType Type, string Icon, string Label)[] QuickCategories =
    [
        (QuickSelectorType.None, "quick-group", "groups.groups"),
        (QuickSelectorType.Builders, "quick-builders", "groups.builders"),
        (QuickSelectorType.Supply, "quick-support", "groups.supply-centers"),
        (QuickSelectorType.Barracks, "quick-barracks", "groups.barracks"),
        (QuickSelectorType.Factory, "quick-factories", "groups.factories"),
        (QuickSelectorType.Airfields, "quick-airfields", "groups.airfields-and-helipads")
    ];
    internal readonly Dictionary<QuickSelectorType, List<EntityId>> Slots = [];
    private readonly Dictionary<EntityId, QuickSelectorType> _quickActors = [];
    internal readonly Dictionary<QuickSelectorType, Button> Tabs = [];
    internal readonly List<Button> Numbers = [];
    private readonly VBoxContainer _quickSelector;
    private Button? _quickPrevious, _quickNext;
    private Label? _quickPageText;
    internal QuickSelectorType Tab { get; private set; }
    internal QuickSelectorType ProductionType { get; private set; }
    private int _quickPage;
    internal int ProductionSlot { get; private set; }
    private EntityId _quickProducer;
    internal EntityId[] Producers { get; private set; } = [];
    internal string? Title => ProductionType == QuickSelectorType.None ? null :
        Loc.Text(QuickCategories.First(category => category.Type == ProductionType).Label) +
        (ProductionSlot == 0 ? " · " + Loc.Text("groups.all") : $" · {ProductionSlot}");

    internal QuickSelector(MatchText text, Container parent, List<Control> panels, HudTiles tiles, IOrderView view,
        Action<EntityId[], bool, EntityId> select, Action<EntityId[]> center, Action<bool> productionChanged)
    {
        _view = view;
        _select = select;
        _center = center;
        _productionChanged = productionChanged;
        _quickSelector = new VBoxContainer { Name = "QuickSelector" };
        parent.AddChild(_quickSelector);
        panels.Add(_quickSelector);
        var categories = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _quickSelector.AddChild(categories);
        foreach (var (type, icon, label) in QuickCategories)
        {
            Slots.Add(type, []);
            var button = HudTile(tiles.Glyph(icon), "", size: 32, iconWidth: 22);
            text.Bind(() => button.AccessibilityName = button.TooltipText = Loc.Text(label));
            button.Pressed += () => UseQuickCategory(type);
            Tabs.Add(type, button);
            categories.AddChild(button);
        }
        var numbers = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        numbers.AddThemeConstantOverride("separation", 2);
        _quickSelector.AddChild(numbers);
        for (int index = 0; index <= SlotsPerPage; index++)
        {
            int slot = index;
            var button = new Button { FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new(slot == 0 ? 32 : 20, 26) };
            button.AddThemeFontSizeOverride("font_size", 11);
            button.GuiInput += input =>
            {
                if (button.Disabled || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
                UseQuickSlot(slot == 0 ? 0 : _quickPage * SlotsPerPage + slot, click.ShiftPressed, click.DoubleClick);
                button.AcceptEvent();
            };
            Numbers.Add(button);
            numbers.AddChild(button);
        }
        var pages = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _quickSelector.AddChild(pages);
        _quickPrevious = text.Button("‹", "groups.previous-groups", () => { _quickPage--; Refresh(); });
        _quickPageText = new Label();
        _quickNext = text.Button("›", "groups.next-groups", () => { _quickPage++; Refresh(); });
        pages.AddChild(_quickPrevious);
        pages.AddChild(_quickPageText);
        pages.AddChild(_quickNext);
        Refresh();
    }

    internal void Reset()
    {
        foreach (var slots in Slots.Values) slots.Clear();
        Tab = ProductionType = QuickSelectorType.None;
        _quickPage = ProductionSlot = 0;
        _quickProducer = default;
        Producers = [];
        _scanTick = -1;
    }

    internal void Update(FrameExchange.FrameLease frame, uint owner, bool enabled = true)
    {
        _quickSelector.Visible = enabled;
        if (!enabled) return;
        if (_scanTick == frame.Tick && owner == _scanOwner)
        {
            Refresh();
            return;
        }
        _scanTick = frame.Tick;
        _scanOwner = owner;
        _quickActors.Clear();
        foreach (var pose in frame.Poses)
        {
            if (pose.Carrier != default || pose.Presentation.Owner != owner || pose.Construction.Active) continue;
            var type = _view.Catalog.Presentations[pose.UnitType].QuickSelector;
            if (type != QuickSelectorType.None) _quickActors.Add(pose.Id, type);
        }

        // Preserve the surviving numbers and fill the lowest free slot for new actors.
        foreach (var (type, slots) in Slots)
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

        if (ProductionType != QuickSelectorType.None)
            ShowQuickProduction(ProductionType, ProductionSlot, _quickProducer);
        Refresh();
    }

    private EntityId QuickActor(int number)
    {
        var entries = Slots[Tab];
        return number > 0 && number <= entries.Count && Exists(entries[number - 1]) ? entries[number - 1] : default;
    }

    private EntityId[] QuickGroup(int number) => Selection.GroupMembers(number).ToArray()
        .Where(id => _view.TryPose(id, out var pose) && _view.Controlled(pose))
        .OrderBy(id => id.Value).ToArray();

    internal void Refresh()
    {
        if (Numbers.Count == 0) return;
        var slots = Slots[Tab];
        int pages = Math.Max(1, (slots.Count + SlotsPerPage - 1) / SlotsPerPage);
        _quickPage = Math.Clamp(_quickPage, 0, pages - 1);
        foreach (var (type, button) in Tabs)
        {
            button.Disabled = type != QuickSelectorType.None && !Slots[type].Any(Exists);
            button.Modulate = type == Tab ? TerminalHud.ActiveColor : Colors.White;
        }
        _quickPrevious!.GetParent<Control>().Visible = pages > 1;
        _quickPrevious.Disabled = _quickPage == 0;
        _quickNext!.Disabled = _quickPage == pages - 1;
        _quickPageText!.Text = $"{_quickPage + 1}/{pages}";

        var all = Numbers[0];
        all.Text = Loc.Text("groups.all");
        all.Disabled = Tab == QuickSelectorType.None || !slots.Any(Exists);
        all.Modulate = Tab != QuickSelectorType.None && ProductionType == Tab && ProductionSlot == 0
            ? TerminalHud.ActiveColor : Colors.White;
        all.TooltipText = Tab == QuickSelectorType.Builders ? Loc.Text("groups.build-with-all-available-builders") : Loc.Text("groups.produce-in-all-buildings-of-this");
        bool canCreateGroup = Tab == QuickSelectorType.None && CanGroup();
        for (int index = 1; index <= SlotsPerPage; index++)
        {
            int number = _quickPage * SlotsPerPage + index;
            var button = Numbers[index];
            button.Text = number.ToString();
            if (Tab == QuickSelectorType.None)
            {
                int count = 0;
                bool selected = true;
                foreach (var member in Selection.GroupMembers(number))
                {
                    if (!_view.TryPose(member, out var actor) || !_view.Controlled(actor)) continue;
                    count++;
                    selected &= Selection.Contains(member);
                }
                button.Disabled = count == 0 && !canCreateGroup;
                button.Modulate = count > 0 && selected && count == Selection.Count ? TerminalHud.ActiveColor : Colors.White;
                button.TooltipText = count == 0 ? Loc.Text("groups.create-a-group-from-selection") : Loc.Format("groups.group-shortcut", number, count);
                if (number <= SlotsPerPage)
                    button.TooltipText += $" · {Hotkeys.Label($"create-group-{number}")} / {Hotkeys.Label($"select-group-{number}")}";
            }
            else
            {
                var id = QuickActor(number);
                button.Disabled = id == default;
                button.Modulate = id != default && (_quickProducer == id || Selection.Contains(id)) ? TerminalHud.ActiveColor : Colors.White;
                button.TooltipText = _view.TryPose(id, out var pose)
                    ? Loc.Text(_view.Catalog.Presentations[pose.UnitType].Name) + Loc.Text("groups.group-help") : "";
            }
        }
    }

    private void UseQuickCategory(QuickSelectorType type)
    {
        Tab = type;
        _quickPage = 0;
        if (type == QuickSelectorType.None) ShowQuickProduction(QuickSelectorType.None, 0, default);
        else
        {
            for (int number = 1; number <= Slots[type].Count; number++)
            {
                var actor = QuickActor(number);
                if (actor == default) continue;
                _quickPage = (number - 1) / SlotsPerPage;
                ShowQuickProduction(type, number, actor);
                break;
            }
        }
        Refresh();
    }

    private void UseQuickSlot(int number, bool shift, bool doubleClick)
    {
        if (Tab == QuickSelectorType.None)
        {
            if (number != 0) UseControlGroup(number, shift, doubleClick, create: true);
        }
        else
        {
            var id = QuickActor(number);
            EntityId[] ids = number == 0 ? Slots[Tab].Where(Exists).ToArray()
                : id == default ? [] : [id];
            if (ids.Length == 0) return;
            if (shift || doubleClick)
                SelectQuickActors(ids, shift, center: false, primary: shift ? id : default);
            else if (number != 0 && Selection.Contains(id))
            {
                ShowQuickProduction(Tab, number, id);
                _center(ids);
            }
            else ShowQuickProduction(Tab, number, id);
        }
        Refresh();
    }

    internal void UseControlGroup(int number, bool additive, bool doubleClick, bool create)
    {
        var ids = QuickGroup(number);
        if (ids.Length > 0)
            SelectQuickActors(ids, additive, !additive && (doubleClick || Selection.Ids.SequenceEqual(ids)));
        else if (create && CanGroup())
        {
            Selection.StoreGroup(number);
            ShowQuickProduction(QuickSelectorType.None, 0, default);
        }
    }

    private void SelectQuickActors(EntityId[] ids, bool additive, bool center, EntityId primary = default)
    {
        ClearProduction();
        _select(ids, additive, primary);
        if (center) _center(ids);
    }

    internal void ClearProduction(bool rebuild = true) => ShowQuickProduction(QuickSelectorType.None, 0, default, rebuild);

    private void ShowQuickProduction(QuickSelectorType type, int slot, EntityId producer, bool rebuild = true)
    {
        EntityId[] ids = type == QuickSelectorType.None ? []
            : slot == 0 ? Slots[type].Where(Exists).ToArray()
            : slot <= Slots[type].Count && Slots[type][slot - 1] == producer && Exists(producer) ? [producer] : [];
        if (ids.Length == 0) { type = QuickSelectorType.None; slot = 0; producer = default; }
        if (ProductionType == type && ProductionSlot == slot && Producers.SequenceEqual(ids)) return;
        ProductionType = type;
        ProductionSlot = slot;
        _quickProducer = producer;
        Producers = ids;
        _productionChanged(rebuild);
    }
}
