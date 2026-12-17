using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal interface IOrderGroups
{
    int Width { get; }
    int Depth { get; }
    bool HasAircraft { get; }
    bool HasNavigation { get; }
    bool OrbitalFormation { get; }
    void StopTransit(WorldCommand command);
    bool TryRally(Entity actor, WorldPosition point);
    void SetGroupTarget(WorldPosition goal, int[] members, UnitActionKind kind, bool queued);
}

/// <summary>Translate authorized commands into actor orders, keeping rally and formation assignment separate.</summary>
internal sealed class OrderCommands(OrderSystem orders, IOrderGroups groups)
{
    internal bool TryApply(WorldCommand command)
    {
        switch (command.Kind)
        {
            case CommandKind.SetStance:
                orders.ApplyStance(command);
                return true;
            case CommandKind.AttackContact:
                ApplyContactAttack(command);
                return true;
            case CommandKind.ForceFire:
                var position = command.TargetEntity == default ? command.Position : default;
                foreach (int index in orders.Recipients(command))
                    orders.IssueOrder(index, new(UnitActionKind.ForceFire, position, command.TargetEntity), command.Queued);
                return true;
        }

        UnitActionKind? kind = command.Kind switch
        {
            CommandKind.Move or CommandKind.MoveSelected or CommandKind.MoveGroup => UnitActionKind.Move,
            CommandKind.AttackMove => UnitActionKind.AttackMove,
            CommandKind.AttackTarget => UnitActionKind.Attack,
            CommandKind.RepairTarget => UnitActionKind.Repair,
            CommandKind.CaptureTarget => UnitActionKind.Capture,
            CommandKind.Land => UnitActionKind.Land,
            CommandKind.ReturnToBase => UnitActionKind.ReturnToBase,
            CommandKind.Stop => UnitActionKind.Stop,
            CommandKind.HoldPosition => UnitActionKind.HoldPosition,
            CommandKind.Defend => UnitActionKind.Defend,
            CommandKind.Follow => UnitActionKind.Follow,
            CommandKind.Patrol => UnitActionKind.Patrol,
            _ => null
        };
        if (kind is not { } action) return false;
        Assign(command, action);
        return true;
    }

    private void Assign(WorldCommand command, UnitActionKind action)
    {
        if (action == UnitActionKind.Stop) groups.StopTransit(command);
        var members = orders.Recipients(command);
        if (action == UnitActionKind.Move)
            members = Array.FindAll(members, index => !groups.TryRally(orders.Actors[index], command.Position));
        if (members.Length == 0) return;
        if (command.ContactId != 0)
        {
            foreach (int i in members)
                if (command.Issuer == 0 || command.Issuer == orders.Actors[i].Get<OwnershipState>().Owner)
                    orders.IssueOrder(i, new(action, default) { ContactId = command.ContactId }, command.Queued);
            return;
        }
        if (groups.HasAircraft)
        {
            var flying = members.Where(i => orders.Actors[i].Has<FlightState>()).ToArray();
            bool formation = action is UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol;
            AirMovement.AssignGroup(command.Position, flying, formation, groups.Width, groups.Depth,
                (index, target) =>
                {
                    var order = new UnitOrder(action, target, command.TargetEntity);
                    if (target != command.Position && !orders.Escorts.EscortOrderAllowed(index, order))
                        order = order with { Position = command.Position };
                    orders.IssueOrder(index, order, command.Queued);
                });
            members = members.Where(i => !orders.Actors[i].Has<FlightState>()).ToArray();
        }
        if (members.Length == 0) return;
        if (groups.OrbitalFormation && members.Length > 1 &&
            action is UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol)
        {
            AssignFleet(command.Position, members, action, command.Queued);
            return;
        }
        if (groups.HasNavigation && (command.Kind is CommandKind.MoveGroup or CommandKind.MoveSelected ||
            action is UnitActionKind.AttackMove or UnitActionKind.Patrol && members.Length > 1))
        {
            groups.SetGroupTarget(command.Position, members, action, command.Queued);
            return;
        }
        bool global = command.Kind == CommandKind.Move && orders.Movement.UsesGlobalMoveRoutes;
        foreach (int member in members)
            orders.IssueOrder(member, new(action, command.Position, command.TargetEntity) { GlobalRoute = global }, command.Queued);
    }

    // Direct spatial movement has no grid planner. Keep the whole rectangle in
    // bounds, then fill it in stable recipient order, centering the last row.
    private void AssignFleet(WorldPosition goal, int[] members, UnitActionKind kind, bool queued)
    {
        int columns = 1 + (int)IntegerMath.SquareRoot((ulong)(members.Length - 1));
        int rows = (members.Length + columns - 1) / columns;
        int radius = 0;
        foreach (int member in members)
        {
            var body = orders.Actors.TypeOf(orders.Actors[member]).Body;
            radius = Math.Max(radius, Math.Max(body.HalfWidth, body.HalfHeight));
        }
        int span = Math.Min(groups.Width, groups.Depth);
        radius = Math.Min(radius, span / 2);
        int spacing = Math.Min(2 * radius + WorldPosition.UnitsPerCell, (span - 2 * radius) / (columns - 1));
        int halfX = (columns - 1) * spacing / 2, halfY = (rows - 1) * spacing / 2;
        int x = Math.Clamp(goal.X, radius + halfX, groups.Width - radius - halfX);
        int y = Math.Clamp(goal.Y, radius + halfY, groups.Depth - radius - halfY);
        for (int i = 0; i < members.Length; i++)
        {
            int row = i / columns, count = Math.Min(columns, members.Length - row * columns);
            var position = new WorldPosition(x + (2 * (i % columns) - count + 1) * spacing / 2,
                y + row * spacing - halfY, goal.Elevation);
            orders.IssueOrder(members[i], new(kind, position), queued);
        }
    }

    private void ApplyContactAttack(WorldCommand command)
    {
        foreach (int i in orders.Recipients(command))
        {
            var actor = orders.Actors[i];
            uint owner = actor.Get<OwnershipState>().Owner;
            uint viewer = command.Owner != 0 ? command.Owner : command.Issuer != 0 ? command.Issuer : owner;
            if (viewer != owner || !orders.Weapons.TryGetContact(viewer, command.ContactId, out var contact))
            {
                orders.Actors.Emit(new(orders.Actors.Tick, WorldEventKind.CommandDenied, actor.Get<EntityIdentity>().Id, Owner: viewer));
                continue;
            }
            if (!orders.Weapons.HasContactWeapon(i, contact))
            {
                orders.Actors.Emit(new(orders.Actors.Tick, WorldEventKind.InvalidOrder, actor.Get<EntityIdentity>().Id));
                continue;
            }
            orders.IssueOrder(i, new(UnitActionKind.AttackContact, contact.Position) { ContactId = contact.OrderId }, command.Queued);
        }
    }
}
