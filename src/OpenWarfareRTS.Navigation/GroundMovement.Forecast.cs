using System.Diagnostics;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

internal sealed partial class GroundMovement
{
    private readonly ref partial struct MovementTick
    {
        private void CaptureNavigationForecast(bool bulk)
        {
            // The observer borrows the paths only during this callback. Its prototype covers one ground layer.
            if (_lower is not null) { _state.NavigationForecastTicks = 0; return; }
            long started = Stopwatch.GetTimestamp();
            if (_state._forecastIntents.Length < Count) Array.Resize(ref _state._forecastIntents, _entityHandles.Length);
            int count = 0;
            var grid = _navigation.Grid;
            for (int order = 0; order < Count; order++)
            {
                int index = _movementOrder[order];
                var actor = _entityHandles[index];
                if (!_state._rules.IsOnMap(actor)) continue;
                var identity = actor.Get<EntityIdentity>();
                var type = _state._profiles[identity.Type];
                if (type.Body.Kind == BodyKind.None || type.Aircraft || !type.ForecastBody) continue;
                var position = actor.Get<SpatialState>().Position;
                var motion = actor.Get<MotionState>();
                var agent = actor.Get<NavigationAgentState>();
                var local = ReadOnlyMemory<WorldPosition>.Empty;
                var routePoints = ReadOnlyMemory<WorldPosition>.Empty;
                WorldPosition? waypoint = null;
                if (motion.Moving)
                {
                    if (agent.PathCursor < agent.PathLength)
                        local = agent.LocalPath.AsMemory(agent.PathCursor, agent.PathLength - agent.PathCursor);
                    if (bulk && agent.GroupMember) waypoint = motion.Target;
                    else if (agent.YieldFor.Value != 0)
                    {
                        if (Tick < agent.YieldDeadline) waypoint = agent.LocalTarget;
                        else local = default;
                    }
                    else if (agent.Route is { } route && route.Revision == grid.Revision)
                    {
                        int cursor = route.Cursor;
                        if (route.HasWaypoint)
                        {
                            if (route.Waypoint != position) waypoint = route.Waypoint;
                            cursor++;
                        }
                        routePoints = route.Points.AsMemory(Math.Min(cursor, route.Points.Length));
                    }
                }
                _state._forecastIntents[count++] = new(identity.Id, agent.GroupMember ? agent.OrderGroup : 0, position,
                    type.Body, motion.Moving, motion.MovementRemainder, PhysicalProfile(index), waypoint, local, routePoints);
            }

            _state.ObserveNavigationForecast!(Tick, grid, SpeedPerTick, _state._forecastIntents.AsSpan(0, count));
            _state._forecastIntents.AsSpan(0, count).Clear();
            _state.NavigationForecastTicks = Stopwatch.GetTimestamp() - started;
        }
    }
}
