using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private readonly Dictionary<ProductionCard, Button> _productButtons = [];
    private TerminalQueue _queue = null!;
    private TaskPose[] _selectedTasks = [];
    private long _productionTick = -1, _productionSelectionRevision = -1, _productionCredits;
    private BuildingOrder? _displayedPlacement;

    private void CreateProductionPanel()
    {
        _rally = HudTiles.CatalogueTile("Точка сбора", _tiles.Glyph("action-rally"));
        _rally.TooltipText = "Точка сбора · M";
        _rally.Pressed += () => ArmOrder(UnitActionKind.Move);
        _hud.BuildCards.AddChild(_rally);
        _queue = new TerminalQueue(_hud, type => _baseCatalog.Presentations[type].Name, ProductIcon,
            type => _baseCatalog.Units[type].Footprint is not null, id => _actors[id].Pose.Upgrade.Active,
            tasks => { foreach (var task in tasks) CancelProductionTask(task.Id); });
    }

    // One static preview per requested product type, shared by the catalogue and queue.
    private readonly Dictionary<int, UnitPortrait> _productIcons = [];

    private Texture2D ProductIcon(int type)
    {
        if (!_productIcons.TryGetValue(type, out var portrait))
        {
            portrait = new UnitPortrait(PaintModel);
            _hud.Root.AddChild(portrait.View);
            _productIcons.Add(type, portrait);
        }
        portrait.Show(_models[type].Scene, TerminalStyle.TeamColor(_player));
        portrait.View.Hide();
        return portrait.View.Texture;
    }

    private bool BrowsingProducer(EntityId id) =>
        _quick.Producers.Length == 0 ? _selection.Contains(id) : _quick.Producers.Contains(id);

    private IEnumerable<ActorView> SelectedProductionActors(bool useCatalogue = true) =>
        (useCatalogue && _quick.Producers.Length > 0 ? _quick.Producers : _selection.Snapshot())
        .Where(OwnsActor).Select(id => _actors[id])
        .Where(actor => !actor.Pose.Construction.Active && actor.Pose.Carrier == default);

    private IEnumerable<ActorView> ProductRecipients(ProductionDefinition recipe) => SelectedProductionActors()
        .Where(actor => ProductionCard.Offers(_baseCatalog.Units[actor.Type], actor.Pose, recipe));

    private bool HasRallyProducer()
    {
        if (_baseMatch is null) return false;
        foreach (var id in _selection.Ids)
            if (OwnsActor(id) && IsRallyProducer(_actors[id])) return true;
        return false;
    }

    private bool IsRallyProducer(ActorView actor) =>
        !actor.Pose.Construction.Active && ProductionCard.IsRallyProducer(_baseCatalog.Units[actor.Type]);

    private bool SubmitRally(WorldPosition point, EntityId target)
    {
        if (!HasRallyProducer()) return false;
        var ids = SelectedProductionActors(useCatalogue: false).Where(IsRallyProducer).Select(actor => actor.Pose.Id).ToArray();
        if (ids.Length == 0) return false;
        var carrier = _actors.TryGetValue(target, out var host) && !host.Pose.Construction.Active &&
            _baseCatalog.Units[host.Type].TransportFor(host.Pose.Upgrade.Completed) is { UsesPickupOrder: false } &&
            (host.Owner == _player || host.Owner == 0 && host.IsBuilding) ? target : default;
        SubmitCommand(CommandKind.SetRally, point, recipients: new(ids), targetEntity: carrier);
        _overlay.Orders.Reveal();
        _baseNotice = "Точка сбора отряда задана";
        return true;
    }

    private void UpdateProductionHud(FrameExchange.FrameLease frame, long credits)
    {
        if (_productionTick == frame.Tick && _productionSelectionRevision == _selection.Revision &&
            _displayedPlacement == _placement) return;
        _productionCredits = credits;
        if (_productionTick != frame.Tick || _productionSelectionRevision != _selection.Revision)
        {
            _productionTick = frame.Tick;
            _productionSelectionRevision = _selection.Revision;
            var actors = SelectedProductionActors().ToArray();
            var ids = actors.Where(actor => _baseCatalog.Units[actor.Type].TaskQueues.Count > 0)
                .Select(actor => actor.Pose.Id).ToHashSet();
            var cards = ProductionCard.ForTypes(_baseCatalog, actors.Select(actor => actor.Type).Distinct()).ToArray();
            if (!cards.SequenceEqual(_productButtons.Keys)) RebuildProductButtons(cards);
            UpdateUpgradeHud(actors);

            var tasks = new List<TaskPose>();
            if (ids.Count != 0)
                foreach (var task in frame.Tasks)
                    if (ids.Contains(task.Producer)) tasks.Add(task);
            _selectedTasks = tasks.OrderBy(task => task.Id).ToArray();
            _queue.Update(_selectedTasks);
        }
        if (_placement?.Task is { } selectedTask && !_selectedTasks.Any(task => task.Id == selectedTask.Id && task.Ready))
        {
            CancelPlacement();
            UpdateStatus();
        }
        _displayedPlacement = _placement;

        foreach (var (card, button) in _productButtons)
        {
            var recipe = card.Recipe;
            bool ready = ReadyProduct(recipe) is not null;
            bool armed = _placement is { } site && ProductionCard.Key(site.Recipe) == ProductionCard.Key(recipe);
            var recipients = ProductRecipients(recipe).ToArray();
            var costs = recipients.Select(actor => RecipeBuild(RecipeFor(actor, recipe)).Cost).Distinct().Order().ToArray();
            string? required = recipients.Length == 0 ? RequiredUpgrade(recipe) : null;
            string price = costs.Length == 0 ? RecipeBuild(recipe).Cost.ToString() :
                costs.Length == 1 ? costs[0].ToString() : $"{costs[0]}–{costs[^1]}";
            string label = recipe.OnSite ? _baseCatalog.Presentations[FindType(recipe.Unit)].Name : card.Binding.Label;
            button.Text = $"{label}\n{(ready ? "✓" : required is not null ? "закрыто" : price)}";
            button.Modulate = armed ? TerminalHud.ActiveColor : Colors.White;
            button.TooltipText = required is not null ? $"Требуется {required}" : ready
                ? "ЛКМ — разместить. Потяните ЛКМ или нажмите [ / ] для поворота."
                : recipe.OnSite
                ? "Выбрать площадку. Потяните ЛКМ или нажмите [ / ] для поворота. Shift — в очередь."
                : "ЛКМ — один заказ. Shift — до пяти. ПКМ — заказ с повтором.";
            button.TooltipText = card.Binding.Label + "\n" + button.TooltipText;
            button.Disabled = armed || !(ready || recipients.Any(actor => CanOrderProduct(actor, recipe)));
        }

        _rally.Visible = HasRallyProducer();
        _hud.BuildTitle.Text = _quick.Title ?? (_productButtons.Keys.Any(card => RecipeBuild(card.Recipe).Kind == ProductionKind.PlaceBuilding)
            ? "СТРОИТЕЛЬСТВО И УЛУЧШЕНИЯ" : "ПРОИЗВОДСТВО И УЛУЧШЕНИЯ");
        _hud.FitProduction();
    }

    private void RebuildProductButtons(ProductionCard[] cards)
    {
        foreach (var button in _productButtons.Values)
        {
            button.GetParent().RemoveChild(button);
            button.QueueFree();
        }
        _productButtons.Clear();
        foreach (var card in cards)
        {
            var icon = card.Binding.Icon is { } path ? GD.Load<Texture2D>(path) : ProductIcon(FindType(card.Recipe.Unit));
            var button = HudTiles.CatalogueTile(card.Binding.Label, icon);
            HudTiles.BindProduct(button, (repeat, batch) => ActivateProduct(card.Recipe, repeat, batch));
            _hud.BuildCards.AddChild(button);
            _productButtons.Add(card, button);
        }
    }

    private void CancelProductionTask(long id)
    {
        var task = _selectedTasks.FirstOrDefault(task => task.Id == id);
        if (task.Id == 0 || !OwnsActor(task.Producer) || !BrowsingProducer(task.Producer)) return;
        SubmitCommand(ProductionCard.CancelTask(_baseCatalog.Units[_actors[task.Producer].Type], task, new([task.Producer])));
        if (_placement?.Task?.Id == id) CancelPlacement();
        UpdateStatus();
    }

    private BuildDefinition RecipeBuild(ProductionDefinition recipe) =>
        recipe.Override ?? _baseCatalog.Units[FindType(recipe.Unit)].Build!;

    private ProductionDefinition RecipeFor(ActorView producer, ProductionDefinition recipe) =>
        _baseCatalog.Units[producer.Type].Products.First(product => ProductionCard.Key(product) == ProductionCard.Key(recipe));

    private bool CanOrderProduct(ActorView producer, ProductionDefinition recipe)
    {
        recipe = RecipeFor(producer, recipe);
        if (recipe.OnSite) return _productionCredits >= RecipeBuild(recipe).Cost;
        var queues = _baseCatalog.Units[producer.Type].TaskQueues;
        int index = 0;
        while (queues[index].Id != recipe.Queue) index++;
        var queue = queues[index];
        return _selectedTasks.Count(task => task.Producer == producer.Pose.Id && task.Queue == index) < queue.Capacity &&
            (queue.Payment != PaymentPolicy.Upfront || _productionCredits >= RecipeBuild(recipe).Cost);
    }

    private TaskPose? ReadyProduct(ProductionDefinition recipe)
    {
        if (recipe.OnSite || RecipeBuild(recipe).Kind != ProductionKind.PlaceBuilding) return null;
        foreach (var task in _selectedTasks)
            if (task.Ready && BrowsingProducer(task.Producer) && OwnsActor(task.Producer) &&
                _actors[task.Producer] is { Pose.Upgrade.Active: false } producer &&
                ProductionCard.Key(_baseCatalog.Units[producer.Type].Products[task.Product]) == ProductionCard.Key(recipe))
                return task;
        return null;
    }

    private void ActivateProduct(ProductionDefinition recipe, bool repeat, bool batch)
    {
        if (recipe.OnSite && repeat) return;
        var task = repeat ? null : ReadyProduct(recipe);
        var ids = ProductRecipients(recipe).Where(actor => CanOrderProduct(actor, recipe)).Select(actor => actor.Pose.Id).ToArray();
        if (recipe.OnSite || task.HasValue)
        {
            if (task.HasValue || ids.Length != 0) BeginPlacement(recipe, task);
            return;
        }
        if (ids.Length == 0) return;
        SubmitCommand(CommandKind.EnqueueTask, recipients: new(ids), action: recipe.Id, amount: batch ? 5 : 1, repeat: repeat);
    }
}
