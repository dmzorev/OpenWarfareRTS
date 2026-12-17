using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    // Headless experiments only. The host chooses the same mode on both sides of a snapshot.
    internal enum RecoveryMode { Normal, ImmediateExchange, Retreat, Refill, Fine, Chain, LocalChain, RepeatChain, RowChain }

    // The benchmark renews the schedule each tick. A single cancellation
    // revokes all simultaneous moves, including helpers waiting for a turn.
    internal sealed record ReservedStep(EntityId Actor, WorldPosition Goal, WorldPosition Waypoint,
        ReservationScope Scope, ReservedStep? Next = null)
    {
        internal ReservedStep? For(EntityId id)
        {
            for (var step = this; step is not null; step = step.Next)
                if (step.Actor == id) return step;
            return null;
        }

        internal bool MustWait(EntityId id, WorldPosition next, BodyShape body, bool clear, EntityId blockedBy, long tick)
        {
            if (For(id) is null)
                return clear ? Scope.Blocks(next, body) : Scope.Goals.ContainsKey(blockedBy);
            if (!clear) throw new InvalidOperationException($"Reserved step for {id} blocked at tick {tick} by {blockedBy}.");
            return false;
        }
    }

    internal readonly record struct ReservedSegment(WorldPosition From, WorldPosition To, BodyShape Body);

    internal enum CancellationCause { OrderChanged, CrossTraffic }
    internal sealed record ReservationCancellation(CancellationCause Cause, EntityId Actor, long Tick);

    internal sealed class ReservationScope(Dictionary<EntityId, WorldPosition> goals, ReservedSegment[] corridors, long cohort)
    {
        internal readonly Dictionary<EntityId, WorldPosition> Goals = goals;
        internal readonly long Cohort = cohort;
        internal ReservationCancellation? Cancellation { get; private set; }

        internal bool Cancel(CancellationCause cause, EntityId actor, long tick)
        {
            Cancellation ??= new(cause, actor, tick);
            return false;
        }

        // Normal swept collision checks still apply to this tick. Protect the
        // space needed on future ticks from being occupied at the end of it.
        internal bool Blocks(WorldPosition position, BodyShape body)
        {
            foreach (var segment in corridors)
                if (BodyGeometry.Overlap(segment.From, segment.To, segment.Body, position, position, body))
                    return true;
            return false;
        }
    }
    internal ReservedStep? Reservation { get; set; }

    // Segment endpoints alone do not account for integer rounding during acceleration.
    internal static bool PreviewReservedStep(NavigationGrid grid, MotionIndex index, EntityId id,
        Locomotor profile, WorldPosition from, WorldPosition to, bool final, ref Presentation.FacingDirection facing, out int ticks, List<WorldPosition>? samples = null)
    {
        int speed = 0;
        var body = index.Resolve(id);
        for (ticks = 1; ticks <= 128; ticks++)
        {
            var step = AdvanceDrive(profile.Drive!.Value, from, to, facing, speed, profile.At(grid, from).Speed, final);
            var next = step.Position with { Elevation = grid.SurfaceElevationAt(step.Position) };
            if (next != from && (!index.ClearSegment(body, from, next) ||
                !TerrainGeometry.Clear(grid, from, next, profile.Body, profile))) return false;
            samples?.Add(next);
            facing = step.Facing;
            if (next == to) return true;
            from = next;
            speed = step.Speed;
        }
        return false;
    }

    internal RecoveryMode Recovery { get; set; }
    internal int Retreats { get; private set; }
    internal int Refills { get; private set; }
    private List<EntityId>? _nearSlots;

    private readonly ref partial struct MovementTick
    {
        private const int StalledTicks = 128;
        private const int SlotReach = 2 * WorldPosition.UnitsPerCell;

        private bool TryPrepareReservation(ReservedStep step)
        {
            // Commands and route preparation have already run. Validate the whole
            // schedule before touching a single handled flag, path or drive.
            var scope = step.Scope;
            if (scope.Cancellation is not null) return false;
            if (!_indices.TryGetValue(step.Actor, out int actorIndex))
                return scope.Cancel(CancellationCause.OrderChanged, step.Actor, Tick);
            var actor = _entityHandles[actorIndex];
            foreach (var (id, goal) in scope.Goals)
            {
                if (!_indices.TryGetValue(id, out int index))
                    return scope.Cancel(CancellationCause.OrderChanged, id, Tick);
                var member = _entityHandles[index];
                ref var agent = ref member.Get<NavigationAgentState>();
                if (!agent.GroupMember || agent.OrderGroup != scope.Cohort || member.Get<MotionState>().Target != goal ||
                    !_state._rules.SameOwner(actor, member) || !_state._rules.CanYield(actor, member))
                    return scope.Cancel(CancellationCause.OrderChanged, id, Tick);
            }

            for (int order = 0; order < Count; order++)
            {
                var member = _entityHandles[_movementOrder[order]];
                // The convoy's own queue may wait outside the aisle. Independent
                // traffic must be allowed to cross, including a new arrival.
                ref var other = ref member.Get<NavigationAgentState>();
                if (other.GroupMember && other.OrderGroup == scope.Cohort) continue;
                var identity = member.Get<EntityIdentity>();
                var body = _state._profiles[identity.Type].Body;
                var position = member.Get<SpatialState>().Position;
                if (scope.Blocks(position, body))
                    return scope.Cancel(CancellationCause.CrossTraffic, identity.Id, Tick);
                ref var motion = ref member.Get<MotionState>();
                if (!motion.Moving) continue;
                var waypoint = other.PathCursor < other.PathLength ? other.LocalPath![other.PathCursor] :
                    other.Route is { HasWaypoint: true } route ? route.Waypoint : motion.Target;
                var approach = MovementMath.StepTowards(position, waypoint, WorldPosition.UnitsPerCell / 2);
                if (scope.Blocks(approach, body))
                    return scope.Cancel(CancellationCause.CrossTraffic, identity.Id, Tick);
            }

            foreach (var id in scope.Goals.Keys) _state._handled[_indices[id]] = true;
            for (var move = step; move is not null; move = move.Next)
            {
                if (!scope.Goals.ContainsKey(move.Actor))
                    throw new InvalidOperationException("Reserved actor outside its group.");
                PrepareReservedMove(move);
            }
            return true;
        }

        private void PrepareReservedMove(ReservedStep step)
        {
            int index = _indices[step.Actor];
            var actor = _entityHandles[index];
            ref var agent = ref actor.Get<NavigationAgentState>();
            ref var motion = ref actor.Get<MotionState>();
            if (_lower is not null || _state.HasBridgePassages || _state.PassageGate is not null || _state.BaseAlley is not null ||
                _state.GroupTranslating || !agent.GroupMember || motion.Target != step.Goal ||
                !StopAllowed(actor, step.Waypoint) ||
                _state._profiles[actor.Get<EntityIdentity>().Type].Locomotor.Drive is not { PivotTurnRate: > 0 })
                throw new InvalidOperationException("Reserved movement requires an eligible vehicle in an isolated group.");
            _state._handled[index] = false;
            agent.YieldFor = default;
            agent.YieldDeadline = 0;
            agent.PathLength = agent.PathCursor = 0;
            agent.Route = null;
            motion.Maneuver = default;
            motion.Moving = true;
        }

        private int LocalSample(Entity actor) =>
            _state.Recovery == RecoveryMode.Fine && actor.Get<NavigationAgentState>().WaitTicks >= StalledTicks &&
            DistanceSquared(actor.Get<SpatialState>().Position, actor.Get<MotionState>().Target) <= (long)SlotReach * SlotReach
                ? MotionIndex.BodyRadius / 2 : MotionIndex.BodyRadius;

        private bool TryRecover(int index, int obstacle)
        {
            var actor = _entityHandles[index];
            ref var agent = ref actor.Get<NavigationAgentState>();
            if (!agent.GroupMember || agent.WaitTicks < StalledTicks || agent.YieldFor != default ||
                _lower is not null || _state.HasBridgePassages || _state.PassageGate is not null || _state.BaseAlley is not null)
                return false;

            if (TryRetreat(index, obstacle))
            {
                _state.Retreats++;
                return true;
            }

            if (_state.Recovery == RecoveryMode.Retreat || !TryRefill(index)) return false;
            _state.Refills++;
            return true;
        }

        // A trapped member can take another stalled member's reachable slot even when
        // the total distance increases. Keep occupied slots and ongoing yields intact.
        private bool TryRefill(int index)
        {
            var actor = _entityHandles[index];
            var position = actor.Get<SpatialState>().Position;
            var target = actor.Get<MotionState>().Target;
            const int radius = 6 * WorldPosition.UnitsPerCell;
            if (DistanceSquared(position, target) > (long)(radius + SlotReach) * (radius + SlotReach)) return false;
            var id = actor.Get<EntityIdentity>().Id;
            var token = _motion.Resolve(id);
            long group = actor.Get<NavigationAgentState>().OrderGroup;
            var candidates = _state._nearSlots ??= [];
            _motion.Query(position, position, radius, candidates);
            int best = -1;
            long score = (long)SlotReach * SlotReach;
            foreach (var key in candidates)
            {
                if (key == id || !_indices.TryGetValue(key, out int i)) continue;
                var other = _entityHandles[i];
                ref var agent = ref other.Get<NavigationAgentState>();
                if (!agent.GroupMember || group != agent.OrderGroup || agent.WaitTicks < StalledTicks ||
                    agent.YieldFor != default || !other.Get<MotionState>().Moving) continue;
                var origin = other.Get<SpatialState>().Position;
                var slot = other.Get<MotionState>().Target;
                long cost = DistanceSquared(position, slot);
                if (cost > score || cost == score && best >= 0 && key.Value >= _entityHandles[best].Get<EntityIdentity>().Id.Value ||
                    DistanceSquared(position, origin) > (long)radius * radius || !_state._rules.CanYield(actor, other) ||
                    !_motion.ClearSegment(token, position, slot) || !StopAllowed(actor, slot) || !StopAllowed(other, target) ||
                    !ClearTerrain(index, position, slot) || !ClearTerrain(i, origin, target)) continue;
                best = i;
                score = cost;
            }
            if (best < 0) return false;
            ExchangeGroupGoals(index, best);
            return true;
        }

        // Test a half-cell of reciprocal obstruction. The neighbour's body can be omitted
        // only in this hypothetical probe. Every actual move still checks both bodies.
        private bool TryRetreat(int index, int obstacle)
        {
            var actor = _entityHandles[index];
            var other = _entityHandles[obstacle];
            ref var blocker = ref other.Get<NavigationAgentState>();
            if (!blocker.GroupMember || actor.Get<NavigationAgentState>().OrderGroup != blocker.OrderGroup ||
                blocker.WaitTicks < StalledTicks || !other.Get<MotionState>().Moving) return false;
            var requester = actor.Get<EntityIdentity>();
            var neighbour = other.Get<EntityIdentity>();
            var start = actor.Get<SpatialState>().Position;
            var origin = other.Get<SpatialState>().Position;
            const int reach = WorldPosition.UnitsPerCell / 2;
            var toward = MovementMath.StepTowards(start, actor.Get<MotionState>().Target, reach);
            var towardOther = MovementMath.StepTowards(origin, other.Get<MotionState>().Target, reach);
            var first = _state._profiles[requester.Type];
            var second = _state._profiles[neighbour.Type];
            if (first.Locomotor.Drive is not { PivotTurnRate: > 0 } || second.Locomotor.Drive is not { PivotTurnRate: > 0 } ||
                !BodyGeometry.Overlap(origin, towardOther, second.Body, start, start, first.Body) ||
                !BodyGeometry.Overlap(start, toward, first.Body, origin, origin, second.Body) ||
                !ClearTerrain(index, start, toward) || !_motion.ClearSegment(_motion.Resolve(requester.Id), start, toward, neighbour.Id))
                return false;

            var token = _motion.Resolve(neighbour.Id);
            var grid = RoutePlanner(other).Grid;
            ReadOnlySpan<(int X, int Y)> directions = [(0, -1), (-1, 0), (1, 0), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)];
            const int increment = WorldPosition.UnitsPerCell / 8;
            for (int d = increment; d <= WorldPosition.UnitsPerCell; d += increment)
                foreach (var (x, y) in directions)
                {
                    var pocket = origin with { X = origin.X + x * d, Y = origin.Y + y * d };
                    if ((uint)pocket.X >= grid.Width * grid.CellSize || (uint)pocket.Y >= grid.Height * grid.CellSize) continue;
                    pocket = GroundPosition(pocket, origin.Elevation, grid);
                    if (BodyGeometry.Overlap(start, toward, first.Body, pocket, pocket, second.Body) ||
                        !ClearTerrain(obstacle, origin, pocket) || !StopAllowed(other, pocket) ||
                        !_motion.ClearSegment(token, origin, pocket)) continue;
                    Path(obstacle)[0] = pocket;
                    return StartYield(requester, obstacle, 1);
                }
            return false;
        }
    }
}
