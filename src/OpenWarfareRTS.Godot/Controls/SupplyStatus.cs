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
        bool unloading = view.Catalog.Units[station.UnitType].Supply?.Role == SupplyRole.Depot;
        return actor.Order.Phase switch
        {
            OrderPhase.Approaching => unloading ? "Едет к центру снабжения" : "Едет к шахте",
            OrderPhase.Engaging when actor.Supply.Station == target => unloading ? "Выгружает руду" : "Загружает руду",
            _ => unloading ? "Ожидает разгрузки" : "Ожидает погрузки"
        };
    }
}
