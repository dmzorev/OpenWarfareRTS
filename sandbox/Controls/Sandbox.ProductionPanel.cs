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

    private bool OffersProduct(EntityId id, ProductionDefinition recipe)
    {
        return _selectionPoses.TryGetValue(id, out var actor) &&
            ProductionCard.Offers(_catalog!.Units[actor.UnitType], actor, recipe);
    }

    private string FactionProduct(string unit)
    {
        uint owner = CommandOwner;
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
            var button = _terminal is null ? IconButton(binding.Label, icon, 120) : CatalogueTile(binding.Label, icon);
            BindProduct(button, (repeat, batch) => ActivateProduction(recipe, repeat, batch));
            _productCards.Add(new(binding, recipe, button));
            row.AddChild(button);
        }
        if (ProductionTypes().Any(type => _catalog.Units[type].Upgrades.Count != 0)) AddUpgradeButtons();
        if (_terminal is not null) FitTerminalProduction();
    }

    private string ProductionHotkey(ProductCard card)
    {
        string key = PanelHotkey(card.Binding);
        if (key.Length == 0 || _quickProductionType == QuickSelectorType.None && SelectionProductionType() == _activeType) return key;
        if (_quickOrderKeys.Keys.Any(code => MatchesHotkey(key, code)) ||
            _activeType >= 0 && (_catalog!.Presentations[_activeType].Actions?.Any(binding =>
                string.Equals(PanelHotkey(binding), key, StringComparison.OrdinalIgnoreCase)) == true)) return "";
        return _productCards.TakeWhile(other => other != card).Any(other =>
            string.Equals(PanelHotkey(other.Binding), key, StringComparison.OrdinalIgnoreCase)) ? "" : key;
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
            _notice = "Выберите место строительства. Shift сохраняет режим и добавляет приказ в очередь.";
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
            var build = recipe.Override ?? target.Build!;
            bool ready = ReadyProduct(recipe) is not null;
            string key = ProductionHotkey(card);
            string hotkey = key.Length == 0 ? "" : $" [{key}]";
            string status = ready ? " ✓" : "";
            string work = $"{build.Ticks / (double)rate:0.#} с";
            button.Text = _terminal is not null ? $"{binding.Label}{status}\n{build.Cost:N0}" : $"{binding.Label}{hotkey}{status} · {work}";
            button.TooltipText = $"{binding.Label}{hotkey} · {build.Cost:N0} кр. · {work}\n" + (recipe.OnSite
                ? "ЛКМ → разместить проект. Shift — продолжить размещение. [ / ] — повернуть."
                : "Shift — 5; ПКМ — повтор; готовое здание: ЛКМ → разместить.");
            button.Disabled = !ids.Any(id => OffersProduct(id, recipe));
            bool armed = _sitePlacement?.Action == recipe.Id ||
                _productionPlacement is { } task && ids.Contains(task.Producer) &&
                ProductionCard.Key(_catalog.Units[_selectionPoses[task.Producer].UnitType].Products[task.Product]) == ProductionCard.Key(recipe);
            button.Modulate = armed ? ActiveButtonColor : Colors.White;
        }
    }

    private Button ProductionButton(string id) => _productCards.First(card => card.Recipe.Id == id).Button;
}
