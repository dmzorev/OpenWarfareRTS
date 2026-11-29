using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private GlobalNavigationCache? _globalNavigation;

    /// <summary>Stable global graph cache. The loader can call PrewarmGlobalNavigation after map creation.</summary>
    public GlobalNavigationCache GlobalNavigation => _globalNavigation ??= new();

    /// <summary>Builds current profile/class graphs once; LRU handles later revisions and potential states.</summary>
    public int PrewarmGlobalNavigation()
    {
        ThrowIfDisposed();
        return _navigation is null ? 0 : GlobalNavigation.Prewarm(_navigation.Grid, _navigation.Profiles.Profiles);
    }

    /// <summary>Issues local Move orders for the global waypoint chain.</summary>
    public bool IssueGlobalRoute(EntityId[] members, WorldPosition destination, bool queued = false)
    {
        ThrowIfDisposed();
        if (_navigation is null || members.Length == 0) return false;
        var group = new GlobalNavigationCache.GroupMember[members.Length];
        for (int i = 0; i < members.Length; i++)
        {
            if (!_indices.TryGetValue(members[i], out int index)) return false;
            var actor = _entityHandles[index];
            var type = TypeOf(actor);
            group[i] = new(GroupMember(index), actor.Get<OwnershipState>().Owner, type.Flight is null ? type.Locomotor : null);
        }
        long cohort = checked(++_orderGroupSequence);
        var plan = GlobalNavigation.PlanGroup(_navigation.Grid, destination, group, _transitTopology.ToString(),
            (owner, unitType) => GlobalTransitLinks(owner, unitType));
        if (plan is null) return false;
        foreach (var (index, points) in plan)
        {
            bool ground = !IsAircraft(_entityHandles[index]);
            for (int i = 0; i < points.Length; i++)
                IssueOrder(index, new(UnitActionKind.Move, points[i], Group: ground, Cohort: cohort), queued || i != 0);
        }
        return true;
    }
}
