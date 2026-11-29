using System.Diagnostics;
using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

internal sealed partial class GroundMovement
{
    internal sealed record GroupPlan(WorldPosition Anchor, WorldPosition[] Slots, GroupDestinations.Member[] Members)
    {
        internal void Assign(Action<int, WorldPosition> assign) => GroupDestinations.Assign(Members, Slots, assign);
    }

    internal long GroupSlotSearchTicks { get; private set; }

    internal IEnumerable<GroupPlan?> PlanGroup(TerrainRoutePlanner planner, WorldPosition requested,
        GroupDestinations.Member[] members, bool deferred, bool multipleLayers, int width, int depth, CancellationToken token)
    {
        if (deferred)
        {
            yield return new(requested, GroupDestinations.QueuedSlots(requested, members.Length,
                members.Max(member => _profiles[member.UnitType].BodyExtent), width, depth, multipleLayers), members);
            yield break;
        }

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
        bool Valid(WorldPosition point) => components.Values.All(c => c.Resolver.CanStop(point) &&
            c.Resolver.InComponent(point, c.Component, token));
        var anchor = Valid(requested) ? requested : DestinationResolver.Nearest(grid, requested, Valid, token);
        if (anchor is not { } destination)
        {
            foreach (var plan in Split()) yield return plan;
            yield break;
        }
        long started = planner.ObserveWeightedRoute is null ? 0 : Stopwatch.GetTimestamp();
        var slots = GroupDestinations.Slots(grid, destination, members.Length, components.Keys.ToArray(), Valid);
        if (started != 0) GroupSlotSearchTicks += Stopwatch.GetTimestamp() - started;
        yield return slots is null ? null : new(destination, slots, members);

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
                foreach (var plan in PlanGroup(planner, requested, part, deferred: false, multipleLayers, width, depth, token))
                    yield return plan;
        }
    }

    internal void BeginGroup(TerrainRoutePlanner planner, GroupPlan plan)
    {
        _bulkAllowed = !planner.UsesWeightedRoutes;
        int root = planner.Grid.CellAt(plan.Slots.OrderBy(point => DistanceSquared(point, plan.Anchor))
            .ThenBy(point => point.Y).ThenBy(point => point.X).First());
        planner.ResetGroup(root);
    }

    internal void RememberGroup(GroupPlan plan)
    {
        Array.Sort(plan.Slots, (a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        _groupSlots = plan.Slots;
    }

    internal bool TryAssignTransitGroup(NavigationGrid grid, WorldPosition goal, GroupDestinations.Member[] members,
        Func<GroupDestinations.Member, DestinationResolver> resolverAtGoal, Predicate<GroupDestinations.Member> usesTransit,
        Action<int, WorldPosition> assign, CancellationToken token)
    {
        var profiles = new Dictionary<Locomotor, (DestinationResolver Resolver, int Component)>();
        bool needsTransit = false;
        foreach (var member in members)
        {
            var resolver = resolverAtGoal(member);
            if (!resolver.CanStop(goal)) return false;
            profiles[resolver.Profile] = (resolver, resolver.ComponentAt(goal, token));
            needsTransit = needsTransit || usesTransit(member);
        }
        if (!needsTransit) return false;

        bool Valid(WorldPosition point) => profiles.Values.All(p => p.Resolver.CanStop(point) &&
            p.Resolver.ComponentAt(point, token) == p.Component);
        var slots = GroupDestinations.Slots(grid, goal, members.Length, profiles.Keys.ToArray(), Valid);
        if (slots is null) return false;
        GroupDestinations.Assign(members, slots, assign);
        _groupSlots = slots;
        return true;
    }

    internal void WriteGroupState(BinaryWriter writer, TerrainRoutePlanner planner, ReadOnlySpan<Entity> actors)
    {
        writer.Write(MotionIndex.BodyRadius); writer.Write(_bulkAllowed);
        planner.WriteGroupState(writer);
        foreach (var entity in actors.ToArray().OrderBy(e => e.Get<EntityIdentity>().Id.Value))
        {
            if (entity.Get<NavigationAgentState>().Route is { } route)
            {
                writer.Write(route.Revision); writer.Write(route.Points.Length - route.Cursor);
                foreach (var point in route.Points.AsSpan(route.Cursor)) { writer.Write(point.X); writer.Write(point.Y); }
                writer.Write(route.HasWaypoint); writer.Write(route.Waypoint.X); writer.Write(route.Waypoint.Y);
            }
            else writer.Write(-1);
        }
    }
}
