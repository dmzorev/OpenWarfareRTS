using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal static class OrderHash
{
    internal static void Write(BinaryWriter writer, Frent.Entity entity)
    {
        ref var entityOrders = ref entity.Get<OrderState>();
        GroundMovement.WriteCohortState(writer, entity); writer.Write(entityOrders.HasOrder); Write(entityOrders.ActiveOrder); writer.Write((int)entityOrders.OrderPhase); writer.Write(entityOrders.OrderStarted);
        writer.Write(entityOrders.CombatTarget.Value);
        writer.Write(entityOrders.SuspendedOrder.HasValue);
        if (entityOrders.SuspendedOrder is { } suspended) Write(suspended);
        if (entity.Get<EntityDefinition>().Armament?.Abilities.Any(a => a.Kind == AbilityKind.Build) == true)
            writer.Write(entityOrders.AutoBuild);
        writer.Write(entityOrders.PendingOrders?.Count ?? 0);
        if (entityOrders.PendingOrders is not null) foreach (var order in entityOrders.PendingOrders) Write(order);
        if (HasStanceState(entityOrders))
        {
            writer.Write(-43);
            writer.Write((int)entityOrders.Stance);
            WritePoint(entityOrders.DefenseOrigin);
            WritePoint(entityOrders.LastAnchor);
            WriteMemory(entityOrders.Attackers);
            WriteMemory(entityOrders.ProtectedAttackers);
        }
        void Write(UnitOrder order)
        {
            writer.Write((int)order.Kind); writer.Write(order.Position.X); writer.Write(order.Position.Y); writer.Write(order.Position.Elevation); writer.Write(order.Target.Value); writer.Write(order.Group); writer.Write(order.Cohort); writer.Write(order.Ability);
            if (order.GroupAnchor is { } anchor)
            { writer.Write(-42); writer.Write(anchor.X); writer.Write(anchor.Y); writer.Write(anchor.Elevation); }
            if (order.Kind == UnitActionKind.AttackContact || order.ContactId != 0) writer.Write(order.ContactId);
            if (order.Kind == UnitActionKind.Enter) writer.Write(order.BoardingRevision);
            if (order.GlobalRoute) writer.Write(-41);
            if (order.Kind != UnitActionKind.Patrol) return;
            writer.Write(order.PatrolPoint);
            writer.Write(order.PatrolRoute?.Count ?? 0);
            if (order.PatrolRoute is { } route)
                foreach (var point in route)
                { writer.Write(point.X); writer.Write(point.Y); writer.Write(point.Elevation); }
        }
        void WritePoint(WorldPosition? point)
        {
            writer.Write(point.HasValue);
            if (point is not { } p) return;
            writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Elevation);
        }
        void WriteMemory(Dictionary<EntityId, AttackerMemory>? memory)
        {
            writer.Write(memory?.Count ?? 0);
            if (memory is not null) foreach (var (id, entry) in memory.OrderBy(pair => pair.Key.Value))
            { writer.Write(id.Value); writer.Write(entry.LastHit); writer.Write(entry.LastContact); }
        }
    }

    internal static bool HasStanceState(in OrderState orders) => orders.Stance != default || orders.DefenseOrigin.HasValue ||
        orders.LastAnchor.HasValue || orders.Attackers is not null || orders.ProtectedAttackers is not null;
}
