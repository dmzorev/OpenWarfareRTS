using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly List<EntityId> _readyDeployments = [];

    private int DeploymentType(AbilityDefinition action) => Array.FindIndex(_types, unit => unit.Id == action.DeployUnit);

    private bool TryIssueDeployment(int index, WorldCommand command, int ability, AbilityDefinition action)
    {
        int type = DeploymentType(action);
        var source = _entityHandles[index];
        if (type < 0 || !TypeOf(source).Movable || !StopAllowed(type, command.Position) ||
            !command.Queued && !_economy.CanAfford(source.Get<OwnershipState>().Owner, action.Cost)) return false;
        _orders.IssueOrder(index, new(UnitActionKind.Ability, command.Position, default, Ability: ability), command.Queued);
        return true;
    }

    private void UpdateDeployment(int index, UnitOrder order, AbilityDefinition action)
    {
        var source = _entityHandles[index];
        var id = source.Get<EntityIdentity>();
        ref var orders = ref source.Get<OrderState>();
        var position = source.Get<SpatialState>().Position;
        int type = DeploymentType(action);
        if (type >= 0 && StopAllowed(type, order.Position))
        {
            long distance = DistanceSquared(position, order.Position);
            var deployedBody = _types[type].Body;
            bool overlaps = ObjectGeometry.DistanceSquared(TypeOf(source), position, _types[type], order.Position,
                out _, out _) == 0;
            if (distance <= (long)action.Range * action.Range && !overlaps)
            {
                Halt(index);
                orders.OrderPhase = OrderPhase.Engaging;
                _readyDeployments.Add(id.Id);
                return;
            }

            if (source.Get<MotionState>().Moving) return;
            var approach = order.Position;
            if ((!overlaps || TryFindExitPlacement(id.Type, order.Position, action.Range, out approach,
                    avoid: ObjectGeometry.Box(deployedBody, order.Position))) &&
                SetTarget(index, approach, requireMove: true))
            {
                orders.OrderPhase = OrderPhase.Approaching;
                return;
            }
        }
        FinishDeployment(index, succeeded: false);
    }

    private void CompleteDeployments()
    {
        foreach (var id in _readyDeployments)
        {
            if (!_indices.TryGetValue(id, out int index)) continue;
            var source = _entityHandles[index];
            var order = source.Get<OrderState>().ActiveOrder;
            var action = TypeOf(source).Abilities[order.Ability];
            int type = DeploymentType(action);
            var owner = source.Get<OwnershipState>().Owner;
            EnsureMotionIndex();
            bool placed = StopAllowed(type, order.Position) &&
                (_motion ?? _combatIndex)?.ClearPlacement(order.Position, out _, _types[type].Body) != false &&
                _economy.Spend(owner, action.Cost);
            if (placed) AbilityExperience(source, action.Id);
            FinishDeployment(index, placed);
            if (placed) SpawnFromRule(type, GroundPosition(order.Position, order.Position.Elevation), owner);
        }
        _readyDeployments.Clear();
    }

    private void FinishDeployment(int index, bool succeeded)
    {
        var source = _entityHandles[index];
        ref var orders = ref source.Get<OrderState>();
        orders.HasOrder = false;
        orders.OrderPhase = OrderPhase.Idle;
        Halt(index);
        if (!succeeded) RejectAction(source.Get<EntityIdentity>().Id);
    }
}
