using System.Diagnostics;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private readonly ref partial struct MovementTick
    {
        private void TryBulkStep()
        {
            if (!_state._bulkAllowed || _state._rules.HasReservations) return;
            var grid = _navigation.Grid;
            int dx = 0, dy = 0, members = 0;
            Array.Clear(_state._cohort, 0, Count);
            for (int order = 0; order < Count; order++)
            {
                int i = _movementOrder[order]; var entity = _entityHandles[i];
                ref var entitySpatial = ref entity.Get<SpatialState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                ref var entityMotion = ref entity.Get<MotionState>();
                if (!entityNavigation.GroupMember) continue;
                if (entityNavigation.YieldFor.Value != 0 || _state._profiles[entity.Get<EntityIdentity>().Type].Locomotor.Drive.HasValue)
                { _state._bulkAllowed = false; return; }
                int x = entityMotion.Target.X - entitySpatial.Position.X, y = entityMotion.Target.Y - entitySpatial.Position.Y;
                if (members++ == 0) { dx = x; dy = y; }
                else if (x != dx || y != dy) { _state._bulkAllowed = false; return; }
                _state._cohort[i] = true; _state._cohortIds[members - 1] = entity.Get<EntityIdentity>().Id;
            }
            if (members == 0 || dx == 0 && dy == 0) { _state._bulkAllowed = false; return; }
            _motion.SetCohort(_state._cohortIds.AsSpan(0, members));
            // This is a temporary common velocity, not a maintained formation or a route-cell reservation.
            for (int order = 0; order < Count; order++)
            {
                int i = _movementOrder[order]; if (!_state._cohort[i]) continue;
                var entity = _entityHandles[i];
                ref var entitySpatial = ref entity.Get<SpatialState>();
                ref var entityMotion = ref entity.Get<MotionState>();
                var next = StepTowards(entitySpatial.Position, entityMotion.Target);
                if (_state.HasBridgePassages)
                {
                    var type = _state._profiles[entity.Get<EntityIdentity>().Type];
                    foreach (var gate in _state._bridgePassages.Values)
                        if (gate.IsOpen && gate.MouthEntry(entitySpatial.Position, next, type.Body) != 0)
                        { _state._bulkAllowed = false; return; }
                }
                if (!TerrainGeometry.Clear(grid, entitySpatial.Position, next, MotionIndex.BodyRadius) ||
                    !_motion.ClearMove(entity.Get<EntityIdentity>().Id, next, out _, ignoreCohort: true)) { _state._bulkAllowed = false; return; }
            }
            if (_state.ObserveNavigationForecast is not null) CaptureNavigationForecast(bulk: true);
            _state.GroupTranslating = true;
            for (int i = 0; i < Count; i++) if (_state._cohort[i])
            {
                var entity = _entityHandles[i];
                ref var entityMotion = ref entity.Get<MotionState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                ref var spatial = ref entity.Get<SpatialState>();
                spatial.Position = StepTowards(spatial.Position, entityMotion.Target);
                entityNavigation.LastProgressTick = Tick;
                entityMotion.Moving = spatial.Position != entityMotion.Target; entityNavigation.WaitTicks = 0;
                _motion.SetEnd(entity.Get<EntityIdentity>().Id, spatial.Position); _state._handled[i] = true;
            }
        }

        private void PrepareGroupRoutes(CancellationToken token)
        {
            if (_state._bulkAllowed) return;
            var grid = _navigation.Grid;
            bool needed = false;
            for (int i = 0; i < Count; i++)
            {
                ref var agent = ref _entityHandles[i].Get<NavigationAgentState>();
                if (agent.GroupMember && _entityHandles[i].Get<MotionState>().Moving &&
                    (agent.Route is not { } route || route.Revision != grid.Revision)) { needed = true; break; }
            }
            if (!needed) return;
            long started = Stopwatch.GetTimestamp();
            for (int order = 0; order < Count; order++)
            {
                token.ThrowIfCancellationRequested();
                int i = _movementOrder[order]; var entity = _entityHandles[i];
                ref var entitySpatial = ref entity.Get<SpatialState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                ref var entityMotion = ref entity.Get<MotionState>();
                if (!entityNavigation.GroupMember || !entityMotion.Moving || entityNavigation.Route is { } existing && existing.Revision == grid.Revision) continue;
                if (!TerrainGeometry.Clear(grid, entityMotion.Target, entityMotion.Target, MotionIndex.BodyRadius)) { RejectRoute(entity); continue; }
                if (TerrainGeometry.Clear(grid, entitySpatial.Position, entityMotion.Target, MotionIndex.BodyRadius))
                    entityNavigation.Route = new([entityMotion.Target], grid.Revision);
                else
                {
                    int start = grid.CellAt(entitySpatial.Position);
                    WorldPosition[]? route;
                    if (_state._rules.GroupAnchor(entity) is { } anchor)
                    {
                        int type = entity.Get<EntityIdentity>().Type;
                        if (!_navigation.TryAnchoredRoute(type, _state._profiles[type].Locomotor, anchor, start,
                            entityNavigation.GoalCell, entityMotion.Target, build: true, out route, token)) continue;
                    }
                    else route = _navigation.GroupRoute(start, entityNavigation.GoalCell, entityMotion.Target, token);
                    if (route is null) RejectRoute(entity);
                    else entityNavigation.Route = new(route, grid.Revision);
                }
            }
            _state.GroupRouteBuildMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        private bool TryExchangeGoals(int requesterIndex, int blockerIndex)
        {
            const int exchangeDelay = 16;
            var requester = _entityHandles[requesterIndex];
            ref var requesterSpatial = ref requester.Get<SpatialState>();
            ref var requesterNavigation = ref requester.Get<NavigationAgentState>();
            ref var requesterMotion = ref requester.Get<MotionState>();
            var blocker = _entityHandles[blockerIndex];
            ref var blockerSpatial = ref blocker.Get<SpatialState>();
            ref var blockerNavigation = ref blocker.Get<NavigationAgentState>();
            ref var blockerMotion = ref blocker.Get<MotionState>();
            if (!requesterNavigation.GroupMember || !blockerNavigation.GroupMember || !_state._rules.SameOwner(requester, blocker) ||
                requesterNavigation.OrderGroup != blockerNavigation.OrderGroup || blockerNavigation.YieldFor.Value != 0 ||
                requesterNavigation.WaitTicks < exchangeDelay) return false;
            if (_lower is not null && RoutePlanner(requester) != RoutePlanner(blocker)) return false;
            long oldCost = DistanceSquared(requesterSpatial.Position, requesterMotion.Target) + DistanceSquared(blockerSpatial.Position, blockerMotion.Target);
            long newCost = DistanceSquared(requesterSpatial.Position, blockerMotion.Target) + DistanceSquared(blockerSpatial.Position, requesterMotion.Target);
            if (newCost >= oldCost || !StopAllowed(requester, blockerMotion.Target) || !ClearTerrain(requesterIndex, requesterSpatial.Position, blockerMotion.Target) ||
                !StopAllowed(blocker, requesterMotion.Target) || !ClearTerrain(blockerIndex, blockerSpatial.Position, requesterMotion.Target)) return false;
            // A cheaper swap can pull a parked vehicle into a third member's stalled approach.
            // Give the normal detour and yield logic one progress window before moving that slot.
            if (_state.Recovery != RecoveryMode.ImmediateExchange && !blockerMotion.Moving &&
                requesterNavigation.WaitTicks < exchangeDelay + ProgressWindowTicks &&
                _state._profiles[blocker.Get<EntityIdentity>().Type].Locomotor.Drive is { PivotTurnRate: > 0 })
            {
                var exit = MovementMath.StepTowards(blockerSpatial.Position, requesterMotion.Target, MotionIndex.BodyRadius);
                if (!_motion.ClearMove(blocker.Get<EntityIdentity>().Id, exit, out var third) &&
                    third != requester.Get<EntityIdentity>().Id && _indices.TryGetValue(third, out int ahead))
                {
                    var other = _entityHandles[ahead];
                    ref var agent = ref other.Get<NavigationAgentState>();
                    if (agent.GroupMember && agent.OrderGroup == requesterNavigation.OrderGroup && agent.WaitTicks > 0 &&
                        Tick - agent.LastProgressTick <= ProgressWindowTicks && other.Get<MotionState>().Moving &&
                        _state._rules.SameOwner(requester, other)) return false;
                }
            }
            ExchangeGroupGoals(requesterIndex, blockerIndex);
            return true;
        }

        private void ExchangeGroupGoals(int requesterIndex, int blockerIndex)
        {
            var requester = _entityHandles[requesterIndex];
            var requesterSpatial = requester.Get<SpatialState>();
            ref var requesterNavigation = ref requester.Get<NavigationAgentState>();
            ref var requesterMotion = ref requester.Get<MotionState>();
            var blocker = _entityHandles[blockerIndex];
            var blockerSpatial = blocker.Get<SpatialState>();
            ref var blockerNavigation = ref blocker.Get<NavigationAgentState>();
            ref var blockerMotion = ref blocker.Get<MotionState>();
            var oldTarget = requesterMotion.Target;
            requesterMotion.Target = GroundPosition(blockerMotion.Target, requesterSpatial.Position.Elevation, RoutePlanner(requester).Grid);
            blockerMotion.Target = GroundPosition(oldTarget, blockerSpatial.Position.Elevation, RoutePlanner(blocker).Grid);
            (requesterNavigation.GoalCell, blockerNavigation.GoalCell) = (blockerNavigation.GoalCell, requesterNavigation.GoalCell);
            _state._rules.GroupGoalChanged(requester, requesterMotion.Target);
            _state._rules.GroupGoalChanged(blocker, blockerMotion.Target);
            requesterNavigation.WaitTicks = blockerNavigation.WaitTicks = 0;
            requesterNavigation.PathLength = requesterNavigation.PathCursor = blockerNavigation.PathLength = blockerNavigation.PathCursor = 0;
            requesterMotion.Moving = requesterSpatial.Position != requesterMotion.Target; blockerMotion.Moving = blockerSpatial.Position != blockerMotion.Target;
            requesterNavigation.Route = null; blockerNavigation.Route = null;
            _state.NavigationGoalExchanges++;
        }
    }
}
