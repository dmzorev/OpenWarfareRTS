using OpenWarfareRTS.Core.Simulation;


namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly TransitRouting _transitRouting = new();

    private Journey FindTransitRoute(int unitType, uint owner, WorldPosition from, WorldPosition goal, bool includeClosed, out bool groundReachable)
    {
        var candidates = new List<TransitEndpoint>();
        foreach (uint value in _transitEndpoints)
        {
            StepCancellation.ThrowIfCancellationRequested();
            EntityId id = new(value);
            if (!TransitEndpointOpen(id) && !(includeClosed && _closedTransit.ContainsKey(id))) continue;
            var end = ReadTransitEndpoint(id);
            if (TransitAccess(end, owner) && TryTransitApproach(unitType, end, out var approach))
                candidates.Add(end with { Approach = approach });
        }
        int speed = TransitUnitSpeed(unitType);
        var passage = TransitRouting.Find(from, goal, candidates.Select(candidate => candidate.Approach).ToArray(),
            (start, end, reverse) => TransitGroundCost(unitType, start, end, reverse),
            (entry, exit) => SameTransitNetwork(candidates[entry], candidates[exit])
                ? TravelTicks(candidates[entry], candidates[exit], speed) : null, out groundReachable);
        return passage.Duration == 0 ? default : new(candidates[passage.Entry].Id, candidates[passage.Exit].Id,
            candidates[passage.Entry].Approach, 0, passage.Duration, _transitTopology, _navigation!.Grid.Revision);
    }

    private long TransitGroundCost(int type, WorldPosition from, WorldPosition to, bool cacheAtOrigin)
    {
        var planner = SelectRoutePlanner(type, from, to);
        if (IsUnderpassCell(to) && OnLowerSurface(to) != (planner == _underpassNavigation)) return long.MaxValue;
        return _transitRouting.GroundCost(planner, type, _types[type].Locomotor, SpeedPerTick, from, to, cacheAtOrigin, StepCancellation);
    }

    private bool SetTransitGroupTarget(WorldPosition goal, int[] members, UnitActionKind action, bool queued)
    {
        var group = members.Select(GroupMember).ToArray();
        var grid = GroundGrid(goal);
        return _groundMovement.TryAssignTransitGroup(grid, goal, group, MapAtGoal, UsesTransit,
            (index, point) => _orders.IssueOrder(index, new(action, GroundPosition(point, goal.Elevation, grid))
                { GlobalRoute = action == UnitActionKind.Move && UsesGlobalMoveRoutes }, queued),
            StepCancellation);

        NavigationMap MapAtGoal(NavigationGroupMember member) => SelectRoutePlanner(member.UnitType, member.Position, goal);

        bool UsesTransit(NavigationGroupMember member)
        {
            uint owner = _entityHandles[member.Index].Get<OwnershipState>().Owner;
            return FindTransitRoute(member.UnitType, owner, member.Position, goal, includeClosed: false, out bool direct).Entry != default ||
                !direct && _closedTransit.Count > 0 && FindTransitRoute(member.UnitType, owner, member.Position, goal, includeClosed: true, out _).Entry != default;
        }
    }
}
