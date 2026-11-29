using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    public bool GroupTranslating => _groundMovement.GroupTranslating;
    public int GroupRouteBuilds => _navigation?.GroupBuilds ?? 0;
    public int GroupRouteVisitedCells => _navigation?.GroupVisitedCells ?? 0;
    public double GroupRouteBuildMilliseconds => _groundMovement.GroupRouteBuildMilliseconds;
    internal long GroupSlotSearchTicks => _groundMovement.GroupSlotSearchTicks;
    public int GroupSlotCount => _groundMovement.GroupSlots.Length;

    private void SetGroupTarget(WorldPosition position, int[] members, UnitActionKind action = UnitActionKind.Move, bool queued = false,
        TerrainRoutePlanner? planner = null)
    {
        bool Eligible(int i) => _types[_entityHandles[i].Get<EntityIdentity>().Type].Movable && !UpgradeImmobilizes(_entityHandles[i]) && !IsTransformationLocked(_entityHandles[i]) && (action != UnitActionKind.AttackMove || OrderWeapon(i) is not null);
        foreach (int i in members) if (!Eligible(i)) EmitEvent(new(Tick, WorldEventKind.InvalidOrder, _entityHandles[i].Get<EntityIdentity>().Id));
        members = members.Where(Eligible).ToArray();
        if (members.Length == 0) return;
        if (planner is null && _transitEndpoints.Count >= 2 && SetTransitGroupTarget(position, members, action, queued)) return;
        if (_underpassNavigation is not null && planner is null)
        {
            foreach (var part in members.GroupBy(i =>
            {
                var actor = _entityHandles[i];
                return SelectRoutePlanner(actor.Get<EntityIdentity>().Type, actor.Get<SpatialState>().Position, position);
            }))
            {
                if (IsUnderpassCell(position) && OnLowerSurface(position) != (part.Key == _underpassNavigation))
                {
                    foreach (int index in part)
                        EmitEvent(new(Tick, WorldEventKind.NoRoute, _entityHandles[index].Get<EntityIdentity>().Id, position));
                    continue;
                }
                SetGroupTarget(position, part.ToArray(), action, queued, part.Key);
            }
            return;
        }
        planner ??= _navigation!;
        bool deferred = queued && members.Any(i => _entityHandles[i].Get<OrderState>().HasOrder);
        var actors = members.Select(GroupMember).ToArray();
        foreach (var plan in _groundMovement.PlanGroup(planner, position, actors, deferred,
            _underpassNavigation is not null, Width, Depth, StepCancellation))
        {
            if (plan is null)
            {
                EmitEvent(new(Tick, WorldEventKind.NoRoute, default, position));
                continue;
            }
            if (plan.Anchor != position) EmitEvent(new(Tick, WorldEventKind.DestinationAdjusted, default, plan.Anchor));
            if (!deferred) _groundMovement.BeginGroup(planner, plan);
            long cohort = checked(++_orderGroupSequence);
            plan.Assign((index, destination) =>
            {
                var goal = !deferred && _underpassNavigation is not null ? GroundPosition(destination, position.Elevation, planner.Grid) : destination;
                IssueOrder(index, new(action, goal, Group: true, Cohort: cohort), queued);
            });
            if (!deferred) _groundMovement.RememberGroup(plan);
        }
    }

    private GroupDestinations.Member GroupMember(int index)
    {
        var actor = _entityHandles[index];
        var identity = actor.Get<EntityIdentity>();
        return new(identity.Id, actor.Get<SpatialState>().Position, index, identity.Type);
    }
}
