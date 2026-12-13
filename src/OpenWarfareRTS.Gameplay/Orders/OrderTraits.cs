namespace OpenWarfareRTS.Core.Orders;

internal static class OrderTraits
{
    internal static bool IsAmbushDrone(UnitDefinition type) => type.Weapon?.ConsumesSource == true && type.GuardRadius is > 0 &&
        type.Flight is { Mode: FlightMode.Hover };

    internal static bool IsEscortRoute(UnitActionKind kind) =>
        kind is UnitActionKind.AttackMove or UnitActionKind.Defend or UnitActionKind.Follow or UnitActionKind.Patrol;
}
