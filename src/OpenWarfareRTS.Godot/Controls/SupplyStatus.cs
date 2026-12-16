using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal static class SupplyStatus
{
    internal static string Describe(IOrderView view, EntityPose actor)
    {
        if (!actor.Supply.Automatic) return "Автодобыча выключена";
        if (actor.Order.Kind != UnitActionKind.Ability) return "Автодобыча приостановлена";
        if (actor.Guide is not { Target: var target } || !view.TryPose(target, out var station))
            return "Автодобыча";
        if (view.Catalog.Units[actor.UnitType].DroneEscort?.Role == DroneEscortRole.Supply)
            return actor.Supply.Station != default ? "Дроны работают" : "Поиск позиции";
        var supply = view.Catalog.Units[station.UnitType].Supply;
        bool unloading = supply?.Role == SupplyRole.Depot;
        if (actor.Order.Phase == OrderPhase.Approaching && supply?.Container?.LifetimeTicks > 0)
            return "Едет к контейнеру";
        if (actor.Order.Phase == OrderPhase.Waiting && supply?.Container is { } spec &&
            station.Supply.Container.Production < spec.ProductionTicks)
            return "Ожидает контейнер";
        return actor.Order.Phase switch
        {
            OrderPhase.Approaching => unloading ? "Едет к центру снабжения" : "Едет к шахте",
            OrderPhase.Engaging when actor.Supply.Station == target => unloading ? "Выгружает руду" : "Загружает руду",
            _ => unloading ? "Ожидает разгрузки" : "Ожидает погрузки"
        };
    }
}
