using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

internal readonly record struct MovementProfile(Locomotor Locomotor, BodyShape Body, bool Aircraft, bool ForecastBody)
{
    internal int BodyExtent => Math.Max(Body.HalfWidth, Body.HalfHeight);
}

internal interface IGroundMovementRules
{
    bool HasReservations { get; }
    bool IsOnMap(Entity actor);
    bool OnLowerSurface(WorldPosition point);
    bool UsesLowerRoute(Entity actor);
    bool CanYield(Entity requester, Entity blocker);
    bool SameOwner(Entity first, Entity second);
    bool SiteStopClear(WorldPosition point, BodyShape body);
    void RouteRejected(Entity actor, WorldPosition target);
    void GroupGoalChanged(Entity actor, WorldPosition goal);
}

/// <summary>Plans and advances ground movement over the simulation's existing ECS components.</summary>
internal sealed partial class GroundMovement(MovementProfile[] profiles, IGroundMovementRules rules,
    Func<WorldPosition, WorldPosition, BodyShape, bool>? siteMovementClear)
{
    private const int LocalSearchBudget = 64;
    private readonly MovementProfile[] _profiles = profiles;
    private readonly IGroundMovementRules _rules = rules;
    private readonly Func<WorldPosition, WorldPosition, BodyShape, bool>? _siteMovementClear = siteMovementClear;
    private readonly LocalMotionSearch _localSearch = new();
    private int[] _navigationGoals = [];
    private RouteRequest[] _weightedRequests = [];
    private Dictionary<RouteRequest, (int Index, int Start)>? _corridorCandidates;
    private Dictionary<(int Profile, WorldPosition Target), int>? _corridorActiveTargets;
    private bool _bulkAllowed;
    private WorldPosition[] _groupSlots = [];
    private bool[] _handled = [], _cohort = [];
    private EntityId[] _cohortIds = [];
    private NavigationForecastIntent[] _forecastIntents = [];

    internal ReadOnlySpan<WorldPosition> GroupSlots => _groupSlots;
    internal void InvalidateGroupTranslation() => _bulkAllowed = false;
    internal double GroupRouteBuildMilliseconds { get; private set; }
    internal bool GroupTranslating { get; private set; }
    internal int NavigationWaitingCount { get; private set; }
    internal int NavigationLocalSearches { get; private set; }
    internal int NavigationYields { get; private set; }
    internal int NavigationGoalExchanges { get; private set; }
    internal int NavigationQueueWaitingCount { get; private set; }
    internal long NavigationMovementTicks { get; private set; }
    internal long NavigationForecastTicks { get; private set; }
    internal Action<LocalNavigationEvent>? ObserveLocalNavigation { get; set; }
    internal NavigationForecastObserver? ObserveNavigationForecast { get; set; }

    internal void Step(TerrainRoutePlanner planner, TerrainRoutePlanner? lower, MotionIndex index,
        Entity[] actors, ReadOnlySpan<int> movementOrder, Dictionary<EntityId, int> membership,
        long tick, int speed, CancellationToken token) =>
        new MovementTick(this, planner, lower, index, actors, movementOrder, membership, tick, speed).Step(token);

    internal void SnapshotGroup(RuntimeArchive archive) => archive.Fields(this, "_bulkAllowed", "_groupSlots");

    internal static void RegisterSnapshotLayouts(RuntimeArchive archive)
    {
        archive.Layout<NavigationAgentState>("TerrainStranded", "GroupMember", "GoalCell", "OrderGroup", "WaitTicks",
            "PathLength", "PathCursor", "YieldFor", "YieldDeadline", "LastProgressTick", "LocalTarget", "Route", "LocalPath");
        archive.Layout<NavigationRoute>("Points", "Revision", "Cursor", "Waypoint", "HasWaypoint", "CostPrefix");
    }

    internal static void SnapshotAgent(RuntimeArchive archive, Entity entity) => archive.Component<NavigationAgentState>(entity);

    internal static void WriteAgentState(BinaryWriter writer, Entity entity)
    {
        ref var agent = ref entity.Get<NavigationAgentState>();
        writer.Write(agent.GoalCell); writer.Write(agent.GroupMember); writer.Write(agent.WaitTicks);
        writer.Write(agent.YieldFor.Value); writer.Write(agent.YieldDeadline);
        writer.Write(agent.LastProgressTick);
        writer.Write(agent.LocalTarget.X); writer.Write(agent.LocalTarget.Y);
        writer.Write(agent.PathLength - agent.PathCursor);
        foreach (var point in agent.LocalPath.AsSpan()[agent.PathCursor..agent.PathLength])
        { writer.Write(point.X); writer.Write(point.Y); }
    }

    internal static void SetTarget(Entity entity, WorldPosition target, int? goalCell)
    {
        ref var motion = ref entity.Get<MotionState>();
        ref var agent = ref entity.Get<NavigationAgentState>();
        ResetPath(ref agent);
        agent.OrderGroup = 0; motion.MovementRemainder = 0; agent.LocalTarget = default;
        motion.Target = target;
        if (goalCell is { } cell) agent.GoalCell = cell;
        motion.Moving = entity.Get<SpatialState>().Position != target;
    }

    internal static void Halt(Entity entity)
    {
        ref var motion = ref entity.Get<MotionState>();
        motion.Moving = false;
        motion.Target = entity.Get<SpatialState>().Position;
        ResetPath(ref entity.Get<NavigationAgentState>());
    }

    private static void ResetPath(ref NavigationAgentState agent)
    {
        agent.GroupMember = false;
        agent.WaitTicks = 0;
        ClearLocalDetour(ref agent);
        agent.Route = null;
    }

    internal static void ClearLocalDetour(ref NavigationAgentState agent)
    {
        agent.PathLength = agent.PathCursor = 0;
        agent.YieldFor = default; agent.YieldDeadline = 0;
    }

    internal static WorldPosition GroundPosition(WorldPosition point, int fallback, NavigationGrid? grid) =>
        point with { Elevation = grid?.HasSurface == true ? grid.SurfaceElevationAt(point) : fallback };

    private readonly ref partial struct MovementTick(GroundMovement movement, TerrainRoutePlanner navigation,
        TerrainRoutePlanner? lower, MotionIndex motion, Entity[] actors, ReadOnlySpan<int> movementOrder,
        Dictionary<EntityId, int> membership, long tick, int speed)
    {
        private readonly GroundMovement _state = movement;
        private readonly TerrainRoutePlanner _navigation = navigation;
        private readonly TerrainRoutePlanner? _lower = lower;
        private readonly MotionIndex _motion = motion;
        private readonly Entity[] _entityHandles = actors;
        private readonly ReadOnlySpan<int> _movementOrder = movementOrder;
        private readonly Dictionary<EntityId, int> _indices = membership;
        private long Tick => tick;
        private int SpeedPerTick => speed;
        private int Count => _movementOrder.Length;

        private TerrainRoutePlanner RoutePlanner(Entity actor) =>
            _lower is { } below && _state._rules.UsesLowerRoute(actor) ? below : _navigation;

        private Span<WorldPosition> Path(int index) => _entityHandles[index].Get<NavigationAgentState>().LocalPath.AsSpan();

        private Locomotor? PhysicalProfile(int index) => _navigation.UsesWeightedRoutes
            ? _state._profiles[_entityHandles[index].Get<EntityIdentity>().Type].Locomotor : null;

        private bool ClearTerrain(int index, WorldPosition from, WorldPosition to)
        {
            var actor = _entityHandles[index];
            return ClearTerrain(_state._profiles[actor.Get<EntityIdentity>().Type], from, to, RoutePlanner(actor).Grid);
        }

        private bool ClearTerrain(MovementProfile profile, WorldPosition from, WorldPosition to, NavigationGrid grid) =>
            TerrainGeometry.Clear(grid, from, to, profile.Body, _navigation.UsesWeightedRoutes ? profile.Locomotor : null) &&
            _state._siteMovementClear?.Invoke(from, to, profile.Body) != false;

        private bool StopAllowed(int unitType, WorldPosition point)
        {
            var profile = _state._profiles[unitType];
            return profile.Aircraft || _state._rules.SiteStopClear(point, profile.Body) &&
                TerrainGeometry.CanStop(_lower is { } below && _state._rules.OnLowerSurface(point) ? below.Grid : _navigation.Grid,
                    point, profile.Body, profile.Locomotor);
        }

        private WorldPosition StepTowards(WorldPosition position, WorldPosition target) =>
            MovementMath.StepTowards(position, target, SpeedPerTick);

        private WorldPosition TerrainStep(WorldPosition position, ref MotionState motion, Locomotor locomotor,
            WorldPosition target, NavigationGrid grid)
        {
            if (!_navigation.UsesWeightedRoutes) return StepTowards(position, target);
            int speed = SpeedBudget(SpeedPerTick, locomotor.At(grid, position).Speed, ref motion.MovementRemainder);
            var result = speed == 0 ? position : MovementMath.StepTowards(position, target, speed);
            return grid.HasSurface ? result with { Elevation = grid.SurfaceElevationAt(result) } : result;
        }
    }

    private static int SpeedBudget(int speed, int factor, ref int remainder)
    {
        int budget = speed * factor + remainder;
        remainder = budget % 1024;
        return budget / 1024;
    }

    internal void StepDirect(ref SpatialState spatial, ref MotionState motion, int unitType, int speed, bool spatialMovement)
    {
        if (!motion.Moving) return;
        var profile = _profiles[unitType];
        int factor = profile.Locomotor.Rules[0].Speed;
        if (factor != 1024) speed = SpeedBudget(speed, factor, ref motion.MovementRemainder);
        var from = spatial.Position;
        var next = speed <= 0 ? from : spatialMovement ? SpatialStep(from, motion.Target, speed) : StepTowards(from, motion.Target, speed);
        if (_siteMovementClear?.Invoke(from, next, profile.Body) != false) spatial.Position = next;
        motion.Moving = spatial.Position != motion.Target;
    }
}
