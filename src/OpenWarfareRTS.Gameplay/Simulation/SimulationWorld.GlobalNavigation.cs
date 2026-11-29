namespace OpenWarfareRTS.Core;

using OpenWarfareRTS.Core.Simulation;

public sealed partial class SimulationWorld
{
    private GlobalNavigationCache? _globalNavigation;

    /// <summary>Stable global graph cache. The loader can call PrewarmGlobalNavigation after map creation.</summary>
    public GlobalNavigationCache GlobalNavigation => _globalNavigation ??= new();

    /// <summary>Builds current profile/class graphs once; LRU handles later revisions and potential states.</summary>
    public int PrewarmGlobalNavigation()
    {
        ThrowIfDisposed();
        if (_navigation is null) return 0;
        int built = 0;
        foreach (var profile in _navigation.Profiles.Profiles)
            foreach (var size in Enum.GetValues<NavigationSizeClass>())
            {
                GlobalNavigation.Get(_navigation.Grid, profile, size, GlobalGraphOptions.None);
                built++;
            }
        return built;
    }
}

public sealed partial class SimulationWorld
{
    /// <summary>L2 handoff: turn a cached global waypoint chain into ordinary local Move orders.</summary>
    public bool IssueGlobalRoute(EntityId[] members, WorldPosition destination, bool queued = false)
    {
        ThrowIfDisposed();
        if (_navigation is null || members.Length == 0) return false;
        long cohort = checked(++_orderGroupSequence);
        var memberSet = members.Select(id => _indices[id]).ToArray();
        var profiles = memberSet.Select(index => TypeOf(_entityHandles[index]))
            .Where(type => type.Flight is null).Select(type => type.Locomotor).Distinct().ToArray();
        var slots = GroupDestinations.Slots(_navigation.Grid, destination, memberSet.Length, profiles);
        if (slots is null) return false;
        var assignment = new Dictionary<int, WorldPosition>();
        GroupDestinations.Assign(memberSet.Select(index => new GroupDestinations.Member(
            _entityHandles[index].Get<EntityIdentity>().Id, _entityHandles[index].Get<SpatialState>().Position, index)).ToArray(),
            slots, (index, point) => assignment[index] = point);
        var prepared = new List<(int Index, WorldPosition[] Points)>();
        foreach (var id in members)
        {
            if (!_indices.TryGetValue(id, out int index)) return false;
            var actor = _entityHandles[index];
            var type = TypeOf(actor);
            if (type.Flight is not null)
            {
                prepared.Add((index, [destination]));
                continue;
            }
            int startCell = _navigation.Grid.CellAt(actor.Get<SpatialState>().Position);
            int goalCell = _navigation.Grid.CellAt(destination);
            uint owner = actor.Get<OwnershipState>().Owner;
            var options = new GlobalGraphOptions(Owner: owner, PortalState: _transitTopology.ToString());
            var route = GlobalNavigation.Query(_navigation.Grid, type.Locomotor, NavigationSizeClass.Cell,
                startCell, goalCell, options, transitPortals: GlobalTransitLinks(owner, unitType: actor.Get<EntityIdentity>().Type));
            if (!route.Found) return false;
            var points = new List<WorldPosition>();
            foreach (var point in route.Waypoints)
            {
                if (point == actor.Get<SpatialState>().Position) continue;
                if (point != destination) points.Add(point);
            }
            points.Add(assignment.TryGetValue(index, out var slot) ? slot : destination);
            prepared.Add((index, points.ToArray()));
        }
        foreach (var (index, points) in prepared)
        {
            bool first = true;
            foreach (var point in points)
            {
                IssueOrder(index, new(UnitActionKind.Move, point, Group: true, Cohort: cohort), queued || !first);
                first = false;
            }
        }
        return true;
    }
}
