using System.Diagnostics;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

internal readonly record struct NavigationForecastIntent(EntityId Id, long Cohort, WorldPosition Position, BodyShape Body,
    bool Moving, int Remainder, Locomotor? Profile, WorldPosition? Waypoint,
    ReadOnlyMemory<WorldPosition> LocalPath, ReadOnlyMemory<WorldPosition> Route);

internal delegate void NavigationForecastObserver(long tick, NavigationGrid grid, int speed,
    ReadOnlySpan<NavigationForecastIntent> intents);

public sealed partial class SimulationWorld
{
    internal NavigationForecastObserver? ObserveNavigationForecast { get; set; }
    internal long NavigationForecastTicks { get; private set; }
    private NavigationForecastIntent[] _forecastIntents = [];

    private void CaptureNavigationForecast(bool bulk)
    {
        // The observer borrows the paths only during this callback. Its prototype covers one ground layer.
        if (_underpassNavigation is not null) { NavigationForecastTicks = 0; return; }
        long started = Stopwatch.GetTimestamp();
        if (_forecastIntents.Length < Count) Array.Resize(ref _forecastIntents, _entityHandles.Length);
        int count = 0;
        var grid = _navigation!.Grid;
        for (int order = 0; order < Count; order++)
        {
            int index = _movementOrder[order];
            var actor = _entityHandles[index];
            if (!IsOnMap(actor) || IsAircraft(actor)) continue;
            var identity = actor.Get<EntityIdentity>();
            var type = _types[identity.Type];
            if (type.Body.Kind == BodyKind.None || !type.Movable && type.Footprint is not null) continue;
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
            _forecastIntents[count++] = new(identity.Id, agent.GroupMember ? agent.OrderGroup : 0, position,
                type.Body, motion.Moving, motion.MovementRemainder, PhysicalProfile(index), waypoint, local, routePoints);
        }

        ObserveNavigationForecast!(Tick, grid, SpeedPerTick, _forecastIntents.AsSpan(0, count));
        _forecastIntents.AsSpan(0, count).Clear();
        NavigationForecastTicks = Stopwatch.GetTimestamp() - started;
    }
}
