using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private readonly Dictionary<ProductionCard, Button> _productButtons = [];
    private readonly Dictionary<long, (VBoxContainer Row, Label Status, ProgressBar Progress, Button Cancel)> _taskRows = [];
    private VBoxContainer _recipeList = null!, _buildingList = null!, _taskList = null!;
    private ScrollContainer _taskScroll = null!;
    private TaskPose[] _selectedTasks = [];
    private long _productionTick = -1, _productionSelectionRevision = -1, _productionCredits;
    private BuildingOrder? _displayedPlacement;

    private void CreateProductionPanel(VBoxContainer panel, VBoxContainer construction)
    {
        construction.AddChild(TerminalStyle.Heading("СТРОИТЕЛЬСТВО"));
        _buildingList = new VBoxContainer { Name = "BuildingRecipes" };
        construction.AddChild(_buildingList);
        _productionTitle = TerminalStyle.Heading("ПРОИЗВОДСТВО");
        panel.AddChild(_productionTitle);
        _recipeList = new VBoxContainer { Name = "Recipes" };
        panel.AddChild(_recipeList);
        _upgradeList = new VBoxContainer { Name = "Upgrades", Visible = false };
        panel.AddChild(_upgradeList);
        _rally = new Button { Text = "Точка сбора · M", FocusMode = Control.FocusModeEnum.None };
        _rally.Pressed += () => ArmOrder(UnitActionKind.Move);
        panel.AddChild(_rally);
        _queueText = new Label();
        panel.AddChild(_queueText);
        _taskScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            CustomMinimumSize = new(0, 112)
        };
        _taskList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _taskScroll.AddChild(_taskList);
        panel.AddChild(_taskScroll);
    }

    private IEnumerable<ActorView> SelectedProductionActors() => _selection.Snapshot()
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

    private bool SubmitRally(WorldPosition point)
    {
        if (!HasRallyProducer()) return false;
        var ids = SelectedProductionActors().Where(IsRallyProducer).Select(actor => actor.Pose.Id).ToArray();
        if (ids.Length == 0) return false;
        SubmitCommand(CommandKind.SetRally, point, recipients: new(ids));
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
            _selectedTasks = tasks.ToArray();
            UpdateTaskRows();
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
            button.Text = ready ? $"{card.Binding.Label} · разместить" :
                required is not null ? $"{card.Binding.Label} · закрыто" : $"{card.Binding.Label} · {price}";
            button.TooltipText = required is not null ? $"Требуется {required}" : ready
                ? "ЛКМ — разместить готовое здание. [ / ] — поворот."
                : recipe.OnSite
                ? "Выбрать площадку. [ / ] — поворот. Shift — поставить проект в очередь."
                : "ЛКМ — один заказ. Shift — до пяти. ПКМ — заказ с повтором.";
            button.Disabled = armed || !(ready || recipients.Any(actor => CanOrderProduct(actor, recipe)));
        }

        bool rally = HasRallyProducer();
        _constructionPanel.Visible = _buildingList.GetChildCount() != 0;
        _production.Visible = _recipeList.GetChildCount() != 0 || _upgradeCards.Count != 0 || _selectedTasks.Length != 0 || rally;
        _productionTitle.Text = _recipeList.GetChildCount() != 0 ? "ПРОИЗВОДСТВО" :
            _upgradeCards.Count != 0 ? "ОЧЕРЕДЬ И УЛУЧШЕНИЯ" : "ОЧЕРЕДЬ";
        _rally.Visible = rally;
        _queueText.Visible = rally || _selectedTasks.Length != 0;
        _queueText.Text = _selectedTasks.Length == 0 ? "Очередь пуста" : $"В очереди {_selectedTasks.Length}";
        _taskScroll.Visible = _selectedTasks.Length != 0;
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
            var button = new Button { FocusMode = Control.FocusModeEnum.None, Alignment = HorizontalAlignment.Left };
            if (card.Binding.Icon is { } icon) button.Icon = GD.Load<Texture2D>(icon);
            button.GuiInput += input =>
            {
                if (button.Disabled || input is not InputEventMouseButton { Pressed: true } click ||
                    click.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
                ActivateProduct(card.Recipe, click);
                button.AcceptEvent();
            };
            var list = RecipeBuild(card.Recipe).Kind == ProductionKind.PlaceBuilding ? _buildingList : _recipeList;
            list.AddChild(button);
            _productButtons.Add(card, button);
        }
    }

    private void UpdateTaskRows()
    {
        var active = _selectedTasks.Select(task => task.Id).ToHashSet();
        foreach (var id in _taskRows.Keys.Where(id => !active.Contains(id)).ToArray())
        {
            var row = _taskRows[id].Row;
            _taskList.RemoveChild(row);
            row.QueueFree();
            _taskRows.Remove(id);
        }

        for (int i = 0; i < _selectedTasks.Length; i++)
        {
            var task = _selectedTasks[i];
            if (!_taskRows.TryGetValue(task.Id, out var item))
            {
                var row = new VBoxContainer();
                var line = new HBoxContainer();
                var status = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                var cancel = new Button { Text = "×", FocusMode = Control.FocusModeEnum.None, TooltipText = "Отменить заказ" };
                cancel.Pressed += () => CancelProductionTask(task.Id);
                line.AddChild(status);
                line.AddChild(cancel);
                row.AddChild(line);
                var progress = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new(0, 4) };
                row.AddChild(progress);
                _taskList.AddChild(row);
                _taskRows.Add(task.Id, item = (row, status, progress, cancel));
            }
            if (item.Row.GetIndex() != i) _taskList.MoveChild(item.Row, i);
            string name = _baseCatalog.Presentations[task.UnitType].Name;
            bool building = _baseCatalog.Units[task.UnitType].Build?.Kind == ProductionKind.PlaceBuilding;
            double progressPercent = 100.0 * task.Progress / task.Duration;
            string state = task.Ready ? building ? "к размещению" : "ожидает выхода" : $"{progressPercent:0}%";
            if (_actors[task.Producer].Pose.Upgrade.Active) state += " · пауза";
            item.Status.Text = $"{name} · {state}" + (task.Repeat ? " · ∞" : "");
            item.Progress.Value = progressPercent;
        }
    }

    private void CancelProductionTask(long id)
    {
        var task = _selectedTasks.FirstOrDefault(task => task.Id == id);
        if (task.Id == 0 || !OwnsActor(task.Producer) || !_selection.Contains(task.Producer)) return;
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
            if (task.Ready && _selection.Contains(task.Producer) && OwnsActor(task.Producer) &&
                _actors[task.Producer] is { Pose.Upgrade.Active: false } producer &&
                ProductionCard.Key(_baseCatalog.Units[producer.Type].Products[task.Product]) == ProductionCard.Key(recipe))
                return task;
        return null;
    }

    private void ActivateProduct(ProductionDefinition recipe, InputEventMouseButton click)
    {
        bool repeat = click.ButtonIndex == MouseButton.Right;
        if (recipe.OnSite && repeat) return;
        var task = repeat ? null : ReadyProduct(recipe);
        var ids = ProductRecipients(recipe).Where(actor => CanOrderProduct(actor, recipe)).Select(actor => actor.Pose.Id).ToArray();
        if (recipe.OnSite || task.HasValue)
        {
            if (task.HasValue || ids.Length != 0) BeginPlacement(recipe, task);
            return;
        }
        if (ids.Length == 0) return;
        SubmitCommand(CommandKind.EnqueueTask, recipients: new(ids), action: recipe.Id, amount: click.ShiftPressed ? 5 : 1, repeat: repeat);
    }
}
