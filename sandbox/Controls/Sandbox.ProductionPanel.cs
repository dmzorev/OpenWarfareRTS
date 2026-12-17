using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private sealed record ProductCard(ActionButtonBinding Binding, ProductionDefinition Recipe, Button Button);
    private readonly List<ProductCard> _productCards = [];

    private int SelectionProductionType() => _activeType >= 0 && HasProductionMenu(_activeType)
        ? _activeType : _panelTypes.FirstOrDefault(HasProductionMenu, _activeType);

    private bool HasProductionMenu(int type)
    {
        var presentation = _catalog!.Presentations[type];
        return presentation.Production.Any(button => !button.Hidden) || _catalog.Units[type].Upgrades.Any(upgrade =>
            !presentation.UpgradeButtons.Any(button => button.Id == upgrade.Id && button.Hidden));
    }

    private EntityId[] ProductionRecipients()
    {
        if (_quickProductionType != QuickSelectorType.None)
            return _quickProducers.Where(id => _selectionPoses.TryGetValue(id, out var pose) && pose.Presentation.Owner == QuickSelectorOwner &&
                !pose.Construction.Active).ToArray();
        int type = SelectionProductionType();
        if (type < 0) return [];
        return type == _activeType ? ActiveRecipients() : Controlled().Where(id => _selectionPoses[id].UnitType == type).ToArray();
    }

    private IEnumerable<int> ProductionTypes()
    {
        if (_quickProductionType != QuickSelectorType.None)
            return ProductionRecipients().Select(id => _selectionPoses[id].UnitType).Distinct();
        int type = SelectionProductionType();
        return type < 0 ? [] : [type];
    }

    private void FollowProductionSelection()
    {
        if (_followProductionSelection && _quickProductionType != QuickSelectorType.None &&
            SelectionProductionType() is >= 0 and var type && HasProductionMenu(type))
            _quick!.ClearProduction(rebuild: false);
    }

    private ProductionAccess _productionAccess;

    private bool OffersProduct(EntityId id, ProductionDefinition recipe)
    {
        return _selectionPoses.TryGetValue(id, out var actor) &&
            ProductionCard.Offers(_catalog!.Units[actor.UnitType], actor, recipe);
    }

    private string FactionProduct(string unit)
    {
        uint owner = CommandOwner;
        var seats = (_localMatch?.Recipe ?? _networkDocument?.Recipe)?.Seats;
        if (seats?.FirstOrDefault(s => s.PlayerId == owner) is { } seat)
            return _manifest.Settings.Lobby.Product(seat.Faction?.Id, unit);
        return _configuredOptions is { } options && owner > 0 && owner <= options.Seats.Length
            ? _manifest.Settings.Lobby.Product(options.Seats[owner - 1].FactionId, unit) : unit;
    }

    private void RebuildProductionPanel()
    {
        if (_customRow is null || _catalog is null) return;
        _panelDirty = true;
        var row = (Container?)_terminalBuildCards ?? _customRow;
        foreach (var button in _productCards.Select(card => card.Button).Concat(_upgradeButtons.Values))
        {
            if (button.GetParent() != row) continue;
            row.RemoveChild(button);
            button.QueueFree();
        }
        _productCards.Clear();
        _upgradeButtons.Clear();
        if (_tasksRow is not null) ClearChildren(_tasksRow);
        if (_taskScroll is not null) _taskScroll.Visible = false;
        _taskButtons.Clear();
        _queue?.Update([]);
        _taskSignature = "";

        foreach (var (binding, recipe) in ProductionCard.ForTypes(_catalog, ProductionTypes()))
        {
            string unit = FactionProduct(recipe.Unit);
            int target = _catalog.Units.ToList().FindIndex(type => type.Id == unit);
            var icon = binding.Icon is null ? UnitIcon(target) : GD.Load<Texture2D>(binding.Icon);
            var button = _terminal is null ? IconButton(Loc.Text(binding.Label), icon, 120) : CatalogueTile(Loc.Text(binding.Label), icon);
            BindProduct(button, (repeat, batch) => ActivateProduction(recipe, repeat, batch));
            if (_terminal is not null) AddHudBadge(button).Name = "ProductKey";
            _productCards.Add(new(binding, recipe, button));
            row.AddChild(button);
        }
        if (ProductionTypes().Any(type => _catalog.Units[type].Upgrades.Count != 0)) AddUpgradeButtons();
        if (_terminal is not null) FitTerminalProduction();
    }

    private string ProductionShortcut(ProductCard card)
    {
        string key = PanelShortcut(card.Binding);
        if (key.Length == 0 || _quickProductionType == QuickSelectorType.None && SelectionProductionType() == _activeType) return key;
        if (_quickOrderKeys.ContainsKey(key) ||
            _activeType >= 0 && (_catalog!.Presentations[_activeType].Actions?.Any(binding =>
                string.Equals(PanelShortcut(binding), key, StringComparison.OrdinalIgnoreCase)) == true)) return "";
        return _productCards.TakeWhile(other => other != card).Any(other =>
            string.Equals(PanelShortcut(other.Binding), key, StringComparison.OrdinalIgnoreCase)) ? "" : key;
    }

    private void ActivateProduction(ProductionDefinition recipe, bool right, bool shift)
    {
        var ids = ProductionRecipients().Where(id => OffersProduct(id, recipe)).ToArray();
        if (ids.Length == 0 || _session is null) return;
        _panelDirty = true;
        var ready = right ? null : ReadyProduct(recipe);
        if (_quickProductionType == QuickSelectorType.None || !right && (recipe.OnSite || ready is not null))
            ResetActionTargeting();
        if (recipe.OnSite)
        {
            if (right) return;
            string unit = FactionProduct(recipe.Unit);
            int target = _catalog!.Units.ToList().FindIndex(u => u.Id == unit);
            _sitePlacement = (recipe.Id, target);
            _notice = "orders.choose-a-building-site-hold-shift";
            return;
        }
        if (ready is { } task)
        {
            _productionPlacement = task;
            _placeableId = _catalog!.Units[task.UnitType].Id;
            _placing = true;
        }
        else _session.Submit(CommandKind.EnqueueTask, recipients: new(ids), action: recipe.Id, amount: shift ? 5 : 1, repeat: right);
        _notice = "";
        UpdateRtsCursor();
    }

    private TaskPose? ReadyProduct(ProductionDefinition recipe)
    {
        if (recipe.OnSite) return null;
        var ids = ProductionRecipients();
        for (int i = 0; i < _displayTaskCount; i++)
        {
            var task = _displayTasks[i];
            if (!task.Ready || !ids.Contains(task.Producer) || _catalog!.Units[task.UnitType].Footprint is null) continue;
            var type = _catalog.Units[_selectionPoses[task.Producer].UnitType];
            if (ProductionCard.Key(type.Products[task.Product]) == ProductionCard.Key(recipe)) return task;
        }
        return null;
    }

    private void UpdateProductCards(EntityId[] ids, int rate)
    {
        foreach (var card in _productCards)
        {
            var (binding, recipe, button) = card;
            string unit = FactionProduct(recipe.Unit);
            var target = _catalog!.Units.First(u => u.Id == unit);
            string label = Loc.Text(unit != recipe.Unit && target.Footprint == null
                ? _catalog.Presentations[_catalog.Units.IndexOf(target)].Name : binding.Label);
            var build = recipe.Override ?? target.Build!;
            bool ready = ReadyProduct(recipe) is not null;
            string key = Hotkeys.Label(ProductionShortcut(card));
            if (_terminal is not null) button.GetNode<Label>("ProductKey").Text = key;
            string hotkey = key.Length == 0 ? "" : $" [{key}]";
            string status = ready ? " ✓" : "";
            string work = Loc.Format("orders.duration", build.Ticks / (double)rate);
            button.Text = _terminal is not null ? $"{label}{status}\n{build.Cost:N0}" : $"{label}{hotkey}{status} · {work}";
            button.TooltipText = Loc.Format("orders.production-cost", label, hotkey, build.Cost, work) + (recipe.OnSite
                ? Loc.Text("orders.place-help")
                : Loc.Text("orders.production-help"));
            button.Disabled = !ids.Any(id => OffersProduct(id, recipe));
            if (_productionAccess.MissingBuilding(_catalog.Units.IndexOf(target)) is { } building)
            {
                button.Disabled = true;
                button.TooltipText += (Loc.English ? "\nRequires " : "\nНужно здание ") + Loc.Text(_catalog.Presentations[building].Name);
            }
            bool armed = _sitePlacement?.Action == recipe.Id ||
                _productionPlacement is { } task && ids.Contains(task.Producer) &&
                ProductionCard.Key(_catalog.Units[_selectionPoses[task.Producer].UnitType].Products[task.Product]) == ProductionCard.Key(recipe);
            button.Modulate = armed ? ActiveButtonColor : Colors.White;
        }
    }

    private Button ProductionButton(string id) => _productCards.First(card => card.Recipe.Id == id).Button;
}
