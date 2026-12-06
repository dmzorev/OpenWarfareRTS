using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private readonly ref partial struct MovementTick
    {
        private bool InAlleyCohort(Entity actor, AlleyRecovery alley)
        {
            var agent = actor.Get<NavigationAgentState>();
            if (alley.Cohort == 0 || !agent.GroupMember || agent.OrderGroup != alley.Cohort ||
                actor.Get<MotionState>().Target.X < alley.Alley.MaxX) return false;
            var profile = _state._profiles[actor.Get<EntityIdentity>().Type];
            return !profile.Aircraft && profile.Body.Kind != BodyKind.None && _state._rules.IsOnMap(actor);
        }

        private void PrepareAlley(AlleyRecovery alley, CancellationToken token)
        {
            int requester = -1;
            foreach (int i in _movementOrder)
            {
                var actor = _entityHandles[i];
                var motion = actor.Get<MotionState>();
                var agent = actor.Get<NavigationAgentState>();
                if (!motion.Moving || !agent.GroupMember || agent.OrderGroup == 0 ||
                    motion.Target.X < alley.Alley.MaxX || alley.Cohort != 0 && agent.OrderGroup != alley.Cohort) continue;
                var position = actor.Get<SpatialState>().Position;
                var profile = _state._profiles[actor.Get<EntityIdentity>().Type];
                if (profile.Aircraft || profile.Body.Kind == BodyKind.None || !_state._rules.IsOnMap(actor) ||
                    alley.Cohort == 0 && position.X + profile.Body.HalfWidth < alley.Alley.MinX - 4 * alley.CellSize ||
                    position.X - profile.Body.HalfWidth >= alley.Alley.MaxX + 2 * alley.CellSize) continue;
                requester = i;
                break;
            }

            if (requester < 0)
            {
                if (alley.Phase != AlleyRecovery.Stage.Idle) EndAlley(alley);
                return;
            }
            if (alley.Phase == AlleyRecovery.Stage.Detour) return;
            if (alley.Phase == AlleyRecovery.Stage.Yielding)
            {
                if (Tick >= alley.Deadline)
                {
                    ReleaseAlleyYielders(alley);
                    alley.Phase = AlleyRecovery.Stage.Watching;
                    alley.RetryAt = Tick + AlleyRecovery.BlockedTicks;
                    alley.Holding = true;
                    return;
                }
                alley.Holding = HasAlleyBlocker(alley, idleOnly: false);
                foreach (uint id in alley.Yielders)
                    if (_indices.TryGetValue(new(id), out int index) && IsAlleyYielding(index, alley) &&
                        _entityHandles[index].Get<SpatialState>().Position != _entityHandles[index].Get<NavigationAgentState>().LocalTarget)
                        alley.Holding = true;
                return;
            }
            if (!HasAlleyBlocker(alley, idleOnly: alley.Phase == AlleyRecovery.Stage.Idle))
            {
                alley.Reset();
                return;
            }

            var leader = _entityHandles[requester];
            if (alley.Phase == AlleyRecovery.Stage.Idle)
            {
                var entrance = alley.Mouth(alley.Alley, east: false);
                var exit = alley.Mouth(alley.Alley, east: true);
                if (!ClearTerrain(requester, entrance, exit)) return;
                alley.Cohort = leader.Get<NavigationAgentState>().OrderGroup;
                alley.Phase = AlleyRecovery.Stage.Watching;
                alley.RetryAt = Tick + AlleyRecovery.BlockedTicks;
            }
            alley.Holding = true;
            if (Tick < alley.RetryAt) return;
            alley.RetryAt = Tick + AlleyRecovery.BlockedTicks;
            if (alley.Bypass.HasValue && CanDetourAlley(alley, token))
            {
                alley.Phase = AlleyRecovery.Stage.Detour;
                alley.Holding = false;
                foreach (int i in _movementOrder)
                    if (InAlleyCohort(_entityHandles[i], alley)) ResetAlleyPath(i);
                return;
            }
            TryClearAlley(alley, requester, token);
        }

        private bool HasAlleyBlocker(AlleyRecovery alley, bool idleOnly)
        {
            foreach (int i in _movementOrder)
            {
                var actor = _entityHandles[i];
                if (InAlleyCohort(actor, alley) || idleOnly && actor.Get<MotionState>().Moving) continue;
                var profile = _state._profiles[actor.Get<EntityIdentity>().Type];
                if (!profile.Aircraft && profile.Body.Kind != BodyKind.None && _state._rules.IsOnMap(actor) &&
                    alley.Overlaps(actor.Get<SpatialState>().Position, profile.Body)) return true;
            }
            return false;
        }

        private bool CanDetourAlley(AlleyRecovery alley, CancellationToken token)
        {
            var west = alley.Mouth(alley.Bypass!.Value, east: false);
            var east = alley.Mouth(alley.Bypass.Value, east: true);
            foreach (int i in _movementOrder)
            {
                token.ThrowIfCancellationRequested();
                var actor = _entityHandles[i];
                if (!InAlleyCohort(actor, alley) || !actor.Get<MotionState>().Moving) continue;
                if (!TryAlleyDetour(i, alley, out _) || !ClearTerrain(i, west, east) ||
                    !ClearTerrain(i, east, actor.Get<MotionState>().Target) ||
                    !_motion.ClearSegment(_motion.Resolve(actor.Get<EntityIdentity>().Id), west, east)) return false;
            }
            return true;
        }

        private bool TryAlleyDetour(int index, AlleyRecovery alley, out WorldPosition waypoint)
        {
            var actor = _entityHandles[index];
            var position = actor.Get<SpatialState>().Position;
            var body = _state._profiles[actor.Get<EntityIdentity>().Type].Body;
            var bypass = alley.Bypass!.Value;
            waypoint = actor.Get<MotionState>().Target;
            if (position.X - body.HalfWidth >= alley.Alley.MaxX)
                return ClearTerrain(index, position, waypoint);
            waypoint = alley.Mouth(bypass, east: true);
            if (ClearTerrain(index, position, waypoint)) return true;
            waypoint = alley.Mouth(bypass, east: false);
            if (ClearTerrain(index, position, waypoint)) return true;
            // A cohort already inside the blocked alley can turn back along the original line.
            var retreat = alley.Mouth(alley.Alley, east: false);
            if (!ClearTerrain(index, position, retreat) || !ClearTerrain(index, retreat, waypoint)) return false;
            waypoint = retreat;
            return true;
        }

        private void TryClearAlley(AlleyRecovery alley, int requester, CancellationToken token)
        {
            var leader = _entityHandles[requester];
            uint requesterId = leader.Get<EntityIdentity>().Id.Value;
            var blockers = new List<(int Index, int X, uint Id)>();
            int spacing = alley.CellSize;
            foreach (int i in _movementOrder)
            {
                var actor = _entityHandles[i];
                if (InAlleyCohort(actor, alley)) continue;
                var identity = actor.Get<EntityIdentity>();
                var profile = _state._profiles[identity.Type];
                var position = actor.Get<SpatialState>().Position;
                if (profile.Aircraft || profile.Body.Kind == BodyKind.None || !_state._rules.IsOnMap(actor) ||
                    !alley.Overlaps(position, profile.Body)) continue;
                if (actor.Get<MotionState>().Moving || !_state._rules.CanYield(leader, actor)) return;
                blockers.Add((i, position.X, identity.Id.Value));
                spacing = Math.Max(spacing, 2 * profile.Body.HalfHeight);
            }
            if (blockers.Count == 0) return;
            blockers.Sort(static (a, b) => a.X != b.X ? b.X.CompareTo(a.X) : a.Id.CompareTo(b.Id));
            var exit = alley.Mouth(alley.Alley, east: true);
            var parking = new WorldPosition[blockers.Count];
            // Fill the farther bays first, leaving each following guard a clear turn into the yard.
            for (int side = -1; side <= 1; side += 2)
            {
                bool clear = true;
                for (int j = 0; j < blockers.Count; j++)
                {
                    token.ThrowIfCancellationRequested();
                    int index = blockers[j].Index;
                    var guard = _entityHandles[index];
                    var identity = guard.Get<EntityIdentity>();
                    var body = _state._profiles[identity.Type].Body;
                    var point = exit with { Y = exit.Y + side * (2 * alley.CellSize + (blockers.Count - j) * spacing) };
                    if (!StopAllowed(identity.Type, point) || !ClearTerrain(index, guard.Get<SpatialState>().Position, exit) ||
                        !ClearTerrain(index, exit, point) || !_motion.ClearPlacement(point, out _, body, identity.Id))
                    { clear = false; break; }
                    parking[j] = point;
                }
                if (!clear) continue;

                alley.Phase = AlleyRecovery.Stage.Yielding;
                alley.Requester = requesterId;
                alley.Deadline = Tick + AlleyRecovery.YieldTicks;
                alley.Yielders = blockers.Select(blocker => blocker.Id).Order().ToArray();
                for (int j = 0; j < blockers.Count; j++)
                {
                    var (index, _, id) = blockers[j];
                    var guard = _entityHandles[index];
                    ResetAlleyPath(index);
                    ref var agent = ref guard.Get<NavigationAgentState>();
                    agent.YieldFor = new(requesterId);
                    agent.YieldDeadline = alley.Deadline;
                    agent.LocalTarget = parking[j];
                    agent.PathLength = 1;
                    Path(index)[0] = exit;
                    guard.Get<MotionState>().Moving = true;
                    _state.NavigationYields++;
                    _state.ObserveLocalNavigation?.Invoke(new(LocalNavigationEventKind.YieldStarted, new(requesterId), new(id), false));
                }
                return;
            }
        }

        private bool IsAlleyYielding(int index, AlleyRecovery alley)
        {
            var agent = _entityHandles[index].Get<NavigationAgentState>();
            return agent.YieldFor.Value == alley.Requester && agent.YieldDeadline == alley.Deadline;
        }

        private void ReleaseAlleyYielders(AlleyRecovery alley)
        {
            foreach (uint id in alley.Yielders)
            {
                if (!_indices.TryGetValue(new(id), out int index) || !IsAlleyYielding(index, alley)) continue;
                var guard = _entityHandles[index];
                ref var agent = ref guard.Get<NavigationAgentState>();
                agent.YieldFor = default;
                agent.YieldDeadline = 0;
                agent.LocalTarget = default;
                ResetAlleyPath(index);
                ref var motion = ref guard.Get<MotionState>();
                motion.Moving = guard.Get<SpatialState>().Position != motion.Target;
            }
            alley.Yielders = [];
            alley.Requester = 0;
            alley.Deadline = 0;
        }

        private void EndAlley(AlleyRecovery alley)
        {
            ReleaseAlleyYielders(alley);
            if (alley.Phase == AlleyRecovery.Stage.Detour)
                foreach (int i in _movementOrder)
                    if (InAlleyCohort(_entityHandles[i], alley)) ResetAlleyPath(i);
            alley.Reset();
        }

        private void ResetAlleyPath(int index)
        {
            ref var agent = ref _entityHandles[index].Get<NavigationAgentState>();
            agent.WaitTicks = agent.PathCursor = agent.PathLength = 0;
            agent.Route = null;
        }
    }
}
