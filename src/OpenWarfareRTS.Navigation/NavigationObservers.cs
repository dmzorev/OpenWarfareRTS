using OpenWarfareRTS.Core.Navigation;


namespace OpenWarfareRTS.Core;

internal enum LocalNavigationEventKind { WaypointWait, TerrainBlocked, BodyBlocked, YieldStarted }

internal readonly record struct LocalNavigationEvent(LocalNavigationEventKind Kind, EntityId Actor,
    EntityId Other = default, bool OtherMoving = false);

internal readonly record struct NavigationForecastIntent(EntityId Id, long Cohort, WorldPosition Position, BodyShape Body,
    bool Moving, int Remainder, Locomotor? Profile, WorldPosition? Waypoint,
    ReadOnlyMemory<WorldPosition> LocalPath, ReadOnlyMemory<WorldPosition> Route);

internal delegate void NavigationForecastObserver(long tick, NavigationGrid grid, int speed,
    ReadOnlySpan<NavigationForecastIntent> intents);
