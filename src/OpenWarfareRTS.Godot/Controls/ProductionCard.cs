using System;
using System.Collections.Generic;
using System.Linq;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal readonly record struct ProductionCard(ActionButtonBinding Binding, ProductionDefinition Recipe)
{
    internal static IEnumerable<ProductionCard> ForTypes(UnitCatalog catalog, IEnumerable<int> types) =>
        types.SelectMany(type => catalog.Presentations[type].Production.Where(binding => !binding.Hidden)
            .Select(binding => new ProductionCard(binding, catalog.Units[type].Products.First(p => p.Id == binding.Id))))
            .OrderBy(item => item.Binding.Order).ThenBy(item => item.Binding.Id, StringComparer.Ordinal)
            .DistinctBy(item => Key(item.Recipe));

    internal static (string Id, string Unit, bool OnSite) Key(ProductionDefinition recipe) =>
        (recipe.Id, recipe.Unit, recipe.OnSite);

    internal static bool Offers(UnitDefinition type, EntityPose actor, ProductionDefinition recipe) =>
        !actor.Construction.Active && type.Products.Any(product => Key(product) == Key(recipe)) &&
        type.ProductEnabled(recipe.Id, actor.Upgrade.Completed);

    internal static bool IsRallyProducer(UnitDefinition type) => !type.Movable && type.TaskQueues.Count > 0;

    internal static WorldCommand CancelTask(UnitDefinition producer, TaskPose task, EntitySet recipients) =>
        new(0, 0, 0, CommandKind.CancelTasks, Action: producer.Products[task.Product].Id,
            Queue: producer.TaskQueues[task.Queue].Id, Recipients: recipients, Repeat: task.Repeat, TaskId: task.Id);
}
