using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal static class SupplyStatus
{
    internal static string Describe(IOrderView view, EntityPose actor)
    {
        if (!actor.Supply.Automatic) return Loc.Text("supply.auto-harvest-off");
        if (actor.Order.Kind != UnitActionKind.Ability) return Loc.Text("supply.auto-harvest-paused");
        if (actor.Guide is not { Target: var target } || !view.TryPose(target, out var station))
            return Loc.Text("supply.auto-harvest");
        if (view.Catalog.Units[actor.UnitType].DroneEscort?.Role == DroneEscortRole.Supply)
            return actor.Supply.Station != default ? Loc.Text("supply.drones-working") : Loc.Text("supply.looking-for-a-position");
        var supply = view.Catalog.Units[station.UnitType].Supply;
        bool unloading = supply?.Role == SupplyRole.Depot;
        if (supply?.Lane != null)
            return actor.Supply.Amount == 0 ? Loc.Text("supply.leaving-refinery")
                : actor.Order.Phase == OrderPhase.Waiting ? Loc.Text("supply.waiting-to-unload") : Loc.Text("supply.heading-to-refinery");
        if (actor.Order.Phase == OrderPhase.Approaching && supply?.Container?.LifetimeTicks > 0)
            return Loc.Text("supply.heading-to-container");
        if (actor.Order.Phase == OrderPhase.Waiting && supply?.Container is { } spec &&
            station.Supply.Container.Production < spec.ProductionTicks)
            return Loc.Text("supply.waiting-for-container");
        return actor.Order.Phase switch
        {
            OrderPhase.Approaching => unloading ? Loc.Text("supply.heading-to-supply-center") : Loc.Text("supply.heading-to-mine"),
            OrderPhase.Engaging when actor.Supply.Station == target => unloading ? Loc.Text("supply.unloading-ore") : Loc.Text("supply.loading-ore"),
            _ => unloading ? Loc.Text("supply.waiting-to-unload") : Loc.Text("supply.waiting-to-load")
        };
    }
}
