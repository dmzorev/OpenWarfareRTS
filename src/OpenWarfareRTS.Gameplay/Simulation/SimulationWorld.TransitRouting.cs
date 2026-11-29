using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly Dictionary<(RouteGeometry Graph, int Goal), long[]> _transitFields = [];
    private int _transitFieldCells;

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
        groundReachable = false;
        if (candidates.Count < 2) return default;
        var ground = TransitGroundCost(unitType, from, goal);
        groundReachable = ground != long.MaxValue;
        int count = candidates.Count;
        var costs = new long[count];
        var first = new Journey[count];
        var queue = new PriorityQueue<int, (long Cost, int Index)>();
        for (int i = 0; i < count; i++)
        {
            costs[i] = TransitGroundCost(unitType, from, candidates[i].Approach);
            if (costs[i] < ground) queue.Enqueue(i, (costs[i], i));
        }
        Journey result = default;
        int speed = TransitUnitSpeed(unitType);
        while (queue.TryDequeue(out int index, out var priority))
        {
            if (priority.Cost != costs[index]) continue;
            if (priority.Cost >= ground) break;
            var a = candidates[index];
            var route = first[index];
            if (route.Entry != default)
            {
                long walk = TransitGroundCost(unitType, a.Approach, goal, cacheAtOrigin: true);
                if (walk < ground - priority.Cost) { ground = priority.Cost + walk; result = route; }
            }
            for (int next = 0; next < count; next++)
            {
                if (next == index || costs[next] <= priority.Cost) continue;
                var b = candidates[next];
                if (SameTransitNetwork(a, b))
                {
                    long ticks = TravelTicks(a, b, speed);
                    Relax(next, ticks * TransitTimeScale, route.Entry == default
                        ? new(a.Id, b.Id, a.Approach, 0, ticks, _transitTopology, _navigation!.Grid.Revision) : route);
                }
                if (route.Entry != default) Relax(next, TransitGroundCost(unitType, a.Approach, b.Approach), route);
            }
            void Relax(int next, long cost, Journey step)
            {
                if (cost >= Math.Min(ground, costs[next]) - priority.Cost) return;
                costs[next] = priority.Cost + cost;
                first[next] = step;
                queue.Enqueue(next, (costs[next], next));
            }
        }
        return result;
    }

    private const long TransitTimeScale = 1024;

    private long TransitGroundCost(int type, WorldPosition from, WorldPosition to, bool cacheAtOrigin = false)
    {
        var planner = SelectRoutePlanner(type, from, to);
        if (IsUnderpassCell(to) && OnLowerSurface(to) != (planner == _underpassNavigation)) return long.MaxValue;
        var locator = planner.Resolver(type, _types[type].Locomotor);
        var grid = planner.Grid;
        var profile = locator.Profile;
        if (TerrainGeometry.Clear(grid, from, to, profile.Body, profile))
        {
            long direct = TerrainCost.Travel(grid, profile, from, to);
            return direct == long.MaxValue ? direct : direct * TransitTimeScale / SpeedPerTick;
        }
        var graph = locator.Geometry;
        int start = locator.NodeAt(from, StepCancellation), goal = locator.NodeAt(to, StepCancellation);
        if (start < 0 || goal < 0 || !locator.CanReach(from, to, StepCancellation)) return long.MaxValue;
        var key = (Graph: graph, Goal: cacheAtOrigin ? start : goal);
        int query = cacheAtOrigin ? goal : start;
        if (!_transitFields.TryGetValue(key, out var field))
        {
            int cells = graph.Nodes.CellCount;
            if (_transitFieldCells + cells > NavigationGrid.MaximumCells || _transitFields.Count >= 32)
            { _transitFields.Clear(); _transitFieldCells = 0; }
            field = new long[cells];
            WeightedNavigator.Build(graph, key.Goal, field, StepCancellation, travelTime: true);
            _transitFields.Add(key, field); _transitFieldCells += cells;
        }
        if (field[query] == long.MaxValue) return long.MaxValue;
        long intoGraph = TerrainCost.Travel(grid, profile, from, graph.Point(start));
        long outOfGraph = TerrainCost.Travel(grid, profile, graph.Point(goal), to);
        if (intoGraph == long.MaxValue || outOfGraph == long.MaxValue) return long.MaxValue;
        return (field[query] + intoGraph + outOfGraph) * TransitTimeScale / SpeedPerTick;
    }

    private bool SetTransitGroupTarget(WorldPosition goal, int[] members, UnitActionKind action, bool queued)
    {
        var profiles = new Dictionary<Locomotor, (DestinationResolver Resolver, int Component)>();
        bool usesTransit = false;
        foreach (int index in members)
        {
            var actor = _entityHandles[index];
            int type = actor.Get<EntityIdentity>().Type;
            var position = actor.Get<SpatialState>().Position;
            var resolver = SelectRoutePlanner(type, position, goal).Resolver(type, _types[type].Locomotor);
            if (!resolver.CanStop(goal)) return false;
            profiles[resolver.Profile] = (resolver, resolver.ComponentAt(goal, StepCancellation));
            if (!usesTransit)
            {
                uint owner = actor.Get<OwnershipState>().Owner;
                usesTransit = FindTransitRoute(type, owner, position, goal, includeClosed: false, out bool direct).Entry != default ||
                    !direct && _closedTransit.Count > 0 && FindTransitRoute(type, owner, position, goal, includeClosed: true, out _).Entry != default;
            }
        }
        if (!usesTransit) return false;
        bool Valid(WorldPosition point) => profiles.Values.All(p => p.Resolver.CanStop(point) &&
            p.Resolver.ComponentAt(point, StepCancellation) == p.Component);
        var grid = GroundGrid(goal);
        var slots = GroupDestinations.Slots(grid, goal, members.Length, profiles.Keys.ToArray(), Valid);
        if (slots is null) return false;
        var assignments = members.Select(i =>
        {
            var actor = _entityHandles[i];
            return new GroupDestinations.Member(actor.Get<EntityIdentity>().Id, actor.Get<SpatialState>().Position, i);
        }).ToArray();
        GroupDestinations.Assign(assignments, slots, (index, point) => IssueOrder(index, new(action, GroundPosition(point, goal.Elevation, grid)), queued));
        _groupSlots = slots;
        return true;
    }
}
