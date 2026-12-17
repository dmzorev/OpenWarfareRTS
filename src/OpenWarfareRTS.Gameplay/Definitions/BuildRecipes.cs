namespace OpenWarfareRTS.Core;

internal readonly record struct BuildRecipe(int UnitType, BuildDefinition Build);

// Queue production and on-site construction resolve the same product definitions.
internal sealed class BuildRecipes
{
    private readonly UnitDefinition[] _types;
    private readonly BuildRecipe[][] _recipes;

    private readonly Dictionary<TaskQueueDefinition, int> _carriers = new();
    internal int Carrier(TaskQueueDefinition queue) => _carriers[queue];

    private readonly BuildingVariants _buildings;

    internal BuildRecipes(UnitDefinition[] types, BuildingVariants? buildings = null)
    {
        _buildings = buildings ?? BuildingVariants.Empty;
        _types = types;
        _recipes = new BuildRecipe[types.Length][];
        for (int type = 0; type < types.Length; type++)
        {
            foreach (var queue in types[type].TaskQueues)
            {
                if (queue.DeliveryAircraft is null) continue;
                int carrier = Array.FindIndex(types, u => u.Id == queue.DeliveryAircraft);
                if (carrier < 0 || types[carrier].Flight is not { Mode: FlightMode.Hover, TurnRate: >= 6 } ||
                    types[carrier].TaskQueues.Count != 0 || types[type].Footprint is null)
                    throw new ArgumentException("Air delivery requires a stationary terminal and a hover aircraft with TurnRate >= 6: " + queue.DeliveryAircraft);
                _carriers[queue] = carrier;
            }
            var products = types[type].Products;
            var recipes = _recipes[type] = new BuildRecipe[products.Count];
            for (int product = 0; product < products.Count; product++)
            {
                var definition = products[product];
                int target = Array.FindIndex(types, unit => unit.Id == definition.Unit);
                if (target < 0 || types[target].Build is null)
                    throw new ArgumentException("Production requires a known buildable unit: " + definition.Unit);
                var build = definition.Override ?? types[target].Build!;
                if ((build.Kind == ProductionKind.PlaceBuilding) != (types[target].Footprint is not null) ||
                    definition.OnSite && (build.Kind != ProductionKind.PlaceBuilding || types[target].Destruction == DestructionPolicy.Invulnerable))
                    throw new ArgumentException("PlaceBuilding requires a footprint; Unit production cannot spawn footprints.");
                if (types[type].TaskQueues.Any(q => q.Id == definition.Queue && q.DeliveryAircraft != null) &&
                    (build.Kind == ProductionKind.PlaceBuilding || types[target].Flight != null))
                    throw new ArgumentException("Aircraft can only deliver ground units.");
                recipes[product] = new(target, build);
            }
        }
    }

    internal BuildRecipe this[int type, int product] => _recipes[type][product];

    internal BuildRecipe ForPlayer(uint player, int type, int product)
    {
        var recipe = this[type, product];
        return recipe with { UnitType = _buildings.Resolve(player, recipe.UnitType) };
    }

    internal int FindProduct(int type, string? id)
    {
        var products = _types[type].Products;
        for (int i = 0; i < products.Count; i++)
            if (products[i].Id == id) return i;
        return -1;
    }
}
