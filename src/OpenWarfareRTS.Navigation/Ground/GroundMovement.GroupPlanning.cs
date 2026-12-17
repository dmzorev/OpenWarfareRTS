using System.Diagnostics;
using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    public sealed class GroupPlan
    {
        public WorldPosition Anchor { get; }
        internal WorldPosition[] Slots { get; }
        internal NavigationGroupMember[] Members { get; }
        internal bool Deferred { get; }

        internal GroupPlan(WorldPosition anchor, WorldPosition[] slots, NavigationGroupMember[] members, bool deferred)
        {
            Anchor = anchor;
            Slots = slots;
            Members = members;
            Deferred = deferred;
        }
    }

    // Headless experiment for equal-speed vehicles approaching a compact goal in rows.
    internal bool AssignByRow { get; set; }
    internal long GroupSlotSearchTicks { get; private set; }

    public IEnumerable<GroupPlan?> PlanGroup(NavigationMap map, WorldPosition requested, NavigationGroupMember[] members,
        bool deferred, bool multipleLayers, int width, int depth, CancellationToken token = default) =>
        members.Length == 0 ? [] : PlanGroup(map.Planner, requested, members.ToArray(), deferred, multipleLayers, token);

    private IEnumerable<GroupPlan?> PlanGroup(TerrainRoutePlanner planner, WorldPosition requested,
        NavigationGroupMember[] members, bool deferred, bool multipleLayers, CancellationToken token)
    {
        var grid = planner.Grid;
        var components = new Dictionary<Locomotor, (DestinationResolver Resolver, int Component)>();
        foreach (var member in members)
        {
            var profile = _profiles[member.UnitType].Locomotor;
            var resolver = planner.Resolver(member.UnitType, profile);
            int component = resolver.ComponentAt(member.Position, token);
            if (component == 0 || components.TryGetValue(profile, out var prior) && prior.Component != component)
            {
                foreach (var plan in Split()) yield return plan;
                yield break;
            }
            components[profile] = (resolver, component);
        }
        bool Valid(WorldPosition point)
        {
            foreach (var (resolver, component) in components.Values)
                if (!resolver.CanStop(point) || !resolver.InComponent(point, component, token)) return false;
            return true;
        }
        var anchor = Valid(requested) ? requested : DestinationResolver.Nearest(grid, requested, Valid, token);
        if (anchor is not { } destination)
        {
            foreach (var plan in Split()) yield return plan;
            yield break;
        }
        long started = planner.ObserveWeightedRoute is null ? 0 : Stopwatch.GetTimestamp();
        var slots = GroupDestinations.Slots(grid, destination, members.Length, components.Keys.ToArray(), Valid);
        if (started != 0) GroupSlotSearchTicks += Stopwatch.GetTimestamp() - started;
        yield return slots is null ? null : new(destination, slots, members, deferred);

        IEnumerable<GroupPlan?> Split()
        {
            var parts = members.GroupBy(member =>
            {
                var profile = _profiles[member.UnitType].Locomotor;
                var resolver = planner.Resolver(member.UnitType, profile);
                int node = multipleLayers ? resolver.NodeAt(member.Position, token) : grid.CellAt(member.Position);
                return (profile.Id, Component: resolver.ComponentForPartition(node, token));
            }).OrderBy(g => g.Key.Id, StringComparer.Ordinal).ThenBy(g => g.Key.Component).Select(g => g.ToArray()).ToArray();
            if (parts.Length == 1) { yield return null; yield break; }
            foreach (var part in parts)
                foreach (var plan in PlanGroup(planner, requested, part, deferred, multipleLayers, token))
                    yield return plan;
        }
    }

    /// <summary>Assigns the plan's destinations in deterministic order and records the active group.</summary>
    public void AssignGroup(NavigationMap map, GroupPlan plan, Action<int, WorldPosition> assign)
    {
        if (!plan.Deferred) BeginGroup(map.Planner, plan);
        if (!map.Planner.UsesWeightedRoutes || !TryAssignByArrival(plan, assign))
            GroupDestinations.Assign(plan.Members, plan.Slots, assign);
        if (!plan.Deferred) RememberGroup(plan);
    }

    private bool TryAssignByArrival(GroupPlan plan, Action<int, WorldPosition> assign)
    {
        var firstBody = _profiles[plan.Members[0].UnitType].Body;
        if (!plan.Members.Any(member => _profiles[member.UnitType].Body != firstBody)) return false;
        var speeds = plan.Members.Select(member => member.UnitType).Distinct()
            .ToDictionary(type => type, type => _profiles[type].Locomotor.Rules.Max(rule => rule.Speed));
        bool rows = speeds.Values.Min() == speeds.Values.Max();
        if (rows && (!AssignByRow || !plan.Members.All(member =>
            _profiles[member.UnitType].Locomotor.Drive is { PivotTurnRate: > 0 }))) return false;

        long dx = (long)plan.Anchor.X * plan.Members.Length - plan.Members.Sum(member => (long)member.Position.X);
        long dy = (long)plan.Anchor.Y * plan.Members.Length - plan.Members.Sum(member => (long)member.Position.Y);
        bool alongX = Math.Abs(dx) >= Math.Abs(dy);
        int direction = (alongX ? dx : dy) >= 0 ? 1 : -1;
        int Depth(WorldPosition point) => direction * (alongX ? point.X : point.Y);
        if (plan.Members.Max(member => Depth(member.Position)) >= plan.Slots.Min(Depth)) return false;

        // Faster arrivals fill deeper positions while the compact area's entrance is still clear.
        var slots = plan.Slots.OrderByDescending(Depth).ToArray();
        int offset = 0;
        foreach (var group in plan.Members.GroupBy(ArrivalRank).OrderBy(group => group.Key))
        {
            var members = group.ToArray();
            if (members.Length == 1) assign(members[0].Index, slots[offset]);
            else GroupDestinations.Assign(members, slots.AsSpan(offset, members.Length).ToArray(), assign);
            offset += members.Length;
        }
        return true;

        long ArrivalRank(NavigationGroupMember member)
        {
            if (rows) return -Depth(member.Position);
            long speed = speeds[member.UnitType];
            return DistanceSquared(member.Position, plan.Anchor) / (speed * speed);
        }
    }

    private void BeginGroup(TerrainRoutePlanner planner, GroupPlan plan)
    {
        _bulkAllowed = !planner.UsesWeightedRoutes;
        int root = planner.Grid.CellAt(plan.Slots.OrderBy(point => DistanceSquared(point, plan.Anchor))
            .ThenBy(point => point.Y).ThenBy(point => point.X).First());
        planner.ResetGroup(root);
    }

    private void RememberGroup(GroupPlan plan)
    {
        Array.Sort(plan.Slots, (a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        _groupSlots = plan.Slots;
    }

    public bool TryAssignTransitGroup(NavigationGrid grid, WorldPosition goal, NavigationGroupMember[] members,
        Func<NavigationGroupMember, NavigationMap> mapAtGoal, Predicate<NavigationGroupMember> usesTransit,
        Action<int, WorldPosition> assign, CancellationToken token)
    {
        var profiles = new Dictionary<Locomotor, (DestinationResolver Resolver, int Component)>();
        bool needsTransit = false;
        foreach (var member in members)
        {
            var resolver = mapAtGoal(member).Planner.Resolver(member.UnitType, _profiles[member.UnitType].Locomotor);
            if (!resolver.CanStop(goal)) return false;
            profiles[resolver.Profile] = (resolver, resolver.ComponentAt(goal, token));
            needsTransit = needsTransit || usesTransit(member);
        }
        if (!needsTransit) return false;

        bool Valid(WorldPosition point) => profiles.Values.All(p => p.Resolver.CanStop(point) &&
            p.Resolver.ComponentAt(point, token) == p.Component);
        var slots = GroupDestinations.Slots(grid, goal, members.Length, profiles.Keys.ToArray(), Valid);
        if (slots is null) return false;
        GroupDestinations.Assign(members.ToArray(), slots, assign);
        _groupSlots = slots;
        return true;
    }

    /// <summary>Checks an early turn using a direct segment or an already prepared tree for the next leg.</summary>
    public WorldPosition[]? TryPrepareGroupContinuation(Entity entity, NavigationMap map, WorldPosition target,
        WorldPosition anchor, CancellationToken token)
    {
        ref var agent = ref entity.Get<NavigationAgentState>();
        var motion = entity.Get<MotionState>();
        var position = entity.Get<SpatialState>().Position;
        var grid = map.Grid;
        if (!agent.GroupMember || agent.YieldFor != default || agent.PathLength != 0 ||
            motion.Maneuver.Active || motion.DriveBackoff != 0) return null;
        if (agent.Route is { } current && (!current.HasWaypoint || current.Revision != grid.Revision ||
            current.Waypoint != motion.Target || current.Cursor != current.Points.Length - 1)) return null;
        long radius = Math.Min(grid.CellSize / 2, WorldPosition.UnitsPerCell / 2);
        if (DistanceSquared(position, motion.Target) > radius * radius ||
            DistanceSquared(motion.Target, target) <= radius * radius) return null;

        int unitType = entity.Get<EntityIdentity>().Type;
        var profile = _profiles[unitType];
        if (agent.Route is null && !Clear(position, motion.Target) ||
            !TerrainGeometry.CanStop(grid, target, profile.Body, profile.Locomotor) ||
            !_rules.SiteStopClear(target, profile.Body)) return null;

        var planner = map.Planner;
        if (Clear(position, target))
        {
            long squared = DistanceSquared(position, target);
            long length = (long)IntegerMath.SquareRoot((ulong)squared);
            if (length * length < squared) length++;
            if (!planner.UsesWeightedRoutes ||
                TerrainCost.Segment(grid, profile.Locomotor, position, target) <= length * profile.Locomotor.MinimumCost * 2)
                return [target];
        }

        var resolver = planner.Resolver(unitType, profile.Locomotor);
        int start = planner.UsesWeightedRoutes ? resolver.NodeAt(position, token) : grid.CellAt(position);
        int goal = planner.UsesWeightedRoutes ? resolver.NodeAt(target, token) : grid.CellAt(target);
        if (start < 0 || goal < 0 || !planner.TryAnchoredRoute(unitType, profile.Locomotor, anchor, start, goal,
            target, build: false, out var points, token) || points is null || !Clear(position, points[0])) return null;
        return points;

        bool Clear(WorldPosition from, WorldPosition to) =>
            TerrainGeometry.Clear(grid, from, to, profile.Body, profile.Locomotor) &&
            _siteMovementClear?.Invoke(from, to, profile.Body) != false;
    }

    public static void FollowGroupContinuation(Entity entity, NavigationMap map, WorldPosition[] points, long cohort)
    {
        int remainder = entity.Get<MotionState>().MovementRemainder;
        SetTarget(entity, points[^1], map);
        entity.Get<MotionState>().MovementRemainder = remainder;
        AssignCohort(entity, true, cohort);
        entity.Get<NavigationAgentState>().Route = new(points, map.Grid.Revision);
    }

    public void WriteGroupState(BinaryWriter writer, NavigationMap map, ReadOnlySpan<Entity> actors)
    {
        writer.Write(MotionIndex.BodyRadius); writer.Write(_bulkAllowed);
        map.WriteGroupState(writer);
        foreach (var entity in actors.ToArray().OrderBy(e => e.Get<EntityIdentity>().Id.Value))
        {
            if (entity.Get<NavigationAgentState>().Route is { } route)
            {
                writer.Write(route.Revision); writer.Write(route.Points.Length - route.Cursor);
                foreach (var point in route.Points.AsSpan(route.Cursor)) { writer.Write(point.X); writer.Write(point.Y); }
                writer.Write(route.HasWaypoint); writer.Write(route.Waypoint.X); writer.Write(route.Waypoint.Y);
                if (route.Crossings is { } crossings)
                {
                    writer.Write(-41); writer.Write(crossings.Length);
                    foreach (int index in crossings) writer.Write(index);
                }
            }
            else writer.Write(-1);
        }
    }
}
