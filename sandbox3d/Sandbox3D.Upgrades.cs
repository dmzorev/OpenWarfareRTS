using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private readonly record struct UpgradeTile(VBoxContainer Column, Button Start, ProgressBar Progress, Button Cancel);
    private readonly Dictionary<UpgradeCard, UpgradeTile> _upgradeCards = [];
    private VBoxContainer _upgradeList = null!;

    private void UpdateUpgradeHud(ActorView[] actors)
    {
        var cards = UpgradeCard.ForTypes(_baseCatalog, actors.Select(actor => actor.Type).Distinct())
            .Where(card => card.Binding?.Hidden != true && !card.Definition.Support)
            .OrderBy(card => card.Binding?.Order ?? 0).ThenBy(card => card.Definition.Id, StringComparer.Ordinal).ToArray();
        if (!cards.SequenceEqual(_upgradeCards.Keys))
        {
            foreach (var tile in _upgradeCards.Values)
            {
                _upgradeList.RemoveChild(tile.Column);
                tile.Column.QueueFree();
            }
            _upgradeCards.Clear();
            foreach (var card in cards) _upgradeCards.Add(card, CreateUpgradeTile(card));
        }
        _upgradeList.Visible = _upgradeCards.Count > 0;

        foreach (var (card, tile) in _upgradeCards)
        {
            string id = card.Definition.Id, label = UpgradeName(card);
            var targets = UpgradeTargets(actors, id).ToArray();
            var running = PendingUpgrade(targets, id);
            bool pending = running.Id != default;
            bool installed = targets.All(target => UpgradeCard.Installed(_baseCatalog.Units[target.Pose.UnitType], target.Pose.Upgrade, id));
            int minimum = targets.Min(target => target.Recipe.Cost);
            int maximum = targets.Max(target => target.Recipe.Cost);
            string price = minimum == maximum ? minimum.ToString() : $"{minimum}–{maximum}";
            double progress = UpgradeCard.Progress(running.Upgrade);
            tile.Start.Text = pending ? $"{label} · {(int)progress}%" : installed ? $"{label} · готово" : $"{label} · {price}";
            tile.Start.Disabled = pending || !targets.Any(CanStartUpgrade);
            tile.Progress.Visible = pending;
            tile.Progress.Value = progress;
            tile.Cancel.Visible = pending;
        }
    }

    private UpgradeTile CreateUpgradeTile(UpgradeCard card)
    {
        var column = new VBoxContainer();
        var row = new HBoxContainer();
        var start = new Button { FocusMode = Control.FocusModeEnum.None, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        if (card.Binding?.Icon is { } icon) start.Icon = GD.Load<Texture2D>(icon);
        var cancel = new Button { Text = "×", FocusMode = Control.FocusModeEnum.None, TooltipText = "Отменить улучшение" };
        var progress = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new(0, 4) };
        string id = card.Definition.Id;
        start.Pressed += () => StartUpgrade(id);
        cancel.Pressed += () => CancelUpgrade(id);
        row.AddChild(start);
        row.AddChild(cancel);
        column.AddChild(row);
        column.AddChild(progress);
        _upgradeList.AddChild(column);
        return new(column, start, progress, cancel);
    }

    private static string UpgradeName(UpgradeCard card) =>
        card.Binding is { Label.Length: > 0 } binding ? binding.Label : card.Definition.Id;

    private IEnumerable<(EntityPose Pose, UpgradeDefinition Recipe)> UpgradeTargets(IEnumerable<ActorView> actors, string id)
    {
        foreach (var actor in actors)
            if (_baseCatalog.Units[actor.Type].Upgrades.FirstOrDefault(candidate => candidate.Id == id && !candidate.Support) is { } recipe)
                yield return (actor.Pose, recipe);
    }

    private bool CanStartUpgrade((EntityPose Pose, UpgradeDefinition Recipe) target) =>
        _productionCredits >= target.Recipe.Cost &&
        UpgradeCard.CanStart(_baseCatalog.Units[target.Pose.UnitType], target.Pose, target.Recipe, _player);

    private EntityPose PendingUpgrade(IEnumerable<(EntityPose Pose, UpgradeDefinition Recipe)> targets, string id) =>
        targets.Select(target => target.Pose).FirstOrDefault(pose => pose.Upgrade.Project == id && UpgradeCard.CanCancel(pose, _player));

    private void StartUpgrade(string id)
    {
        var targets = UpgradeTargets(SelectedProductionActors(), id).ToArray();
        if (PendingUpgrade(targets, id).Id != default) return;
        var (pose, recipe) = targets.FirstOrDefault(CanStartUpgrade);
        if (pose.Id == default) return;
        SubmitCommand(UpgradeCard.StartCommand(pose.Id, pose.Id, recipe.Id, _player));
        _baseNotice = "";
    }

    private void CancelUpgrade(string id)
    {
        var target = PendingUpgrade(UpgradeTargets(SelectedProductionActors(), id), id);
        if (target.Id != default) SubmitCommand(UpgradeCard.CancelCommand(target.Id, target.Upgrade.Payer));
    }

    private string? RequiredUpgrade(ProductionDefinition recipe)
    {
        foreach (var actor in SelectedProductionActors())
        {
            var type = _baseCatalog.Units[actor.Type];
            if (!type.Products.Any(product => ProductionCard.Key(product) == ProductionCard.Key(recipe))) continue;
            foreach (var card in UpgradeCard.ForTypes(_baseCatalog, [actor.Type]))
                if (card.Definition.Products.Contains(recipe.Id))
                    return card.Binding?.Hidden == true ? "улучшение производителя" : UpgradeName(card);
        }
        return null;
    }
}
