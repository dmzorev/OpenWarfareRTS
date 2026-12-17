using Frent;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public readonly record struct MovementProfile(Locomotor Locomotor, bool Aircraft)
{
    internal BodyShape Body => Locomotor.Body;
}

public enum RegularTraffic : byte { None, Patrol, EmptyTruck, LoadedTruck }
public readonly record struct ServiceLine(uint Owner, EntityId Mine, EntityId Depot);
public readonly record struct RegularLeg(WorldPosition First, WorldPosition Second, bool Reverse, uint Owner);

public interface IGroundMovementRules
{
    RegularTraffic Traffic(Entity actor) => RegularTraffic.None;
    ServiceLine Line(Entity truck) => default;
    RegularLeg? ScheduledLeg(Entity actor) => null;
    bool CanCoordinate(Entity requester, Entity other) => SameOwner(requester, other);
    bool CanPark(Entity requester, Entity blocker) => false;
    bool HasReservations { get; }
    WorldPosition AdvanceSpatial(WorldPosition from, WorldPosition target, int speed) =>
        MovementMath.SpatialStep(from, target, speed);
    int SpatialSpeedFactor(WorldPosition position) => 1024;
    bool IsOnMap(Entity actor);
    bool UsesLowerRoute(Entity actor);
    bool CanYield(Entity requester, Entity blocker);
    bool SameOwner(Entity first, Entity second);
    bool SiteStopClear(WorldPosition point, BodyShape body);
    FacingDirection DriveFacing(Entity actor, FacingDirection? next = null) =>
        throw new NotSupportedException("The host must provide a body facing for Drive.");
    bool AllowsPassThroughGoal(Entity actor) => false;
    void RouteRejected(Entity actor, WorldPosition target);
    void GroupGoalChanged(Entity actor, WorldPosition goal);
    WorldPosition? GroupAnchor(Entity actor) => null;
    // Reject superseding orders while allowing an idle cohort member to reclaim a slot.
    long? GroupMoveStarted(Entity actor) => null;
}

/// <summary>Plans and advances ground movement over the simulation's existing ECS components.</summary>
public sealed partial class GroundMovement(MovementProfile[] profiles, IGroundMovementRules rules,
    Func<WorldPosition, WorldPosition, BodyShape, bool>? siteMovementClear)
{
    private const int LocalSearchBudget = 64;
    private readonly MovementProfile[] _profiles = profiles.ToArray();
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

    public int GroupSlotCount => _groupSlots.Length;
    public void InvalidateGroupTranslation() => _bulkAllowed = false;
    public double GroupRouteBuildMilliseconds { get; private set; }
    public bool GroupTranslating { get; private set; }
    public int NavigationWaitingCount { get; private set; }
    public int NavigationLocalSearches => _localSearch.Searches;
    public int NavigationYields { get; private set; }
    public int NavigationGoalExchanges { get; private set; }
    public int NavigationQueueWaitingCount { get; private set; }
    internal long NavigationMovementTicks { get; private set; }
    internal long NavigationForecastTicks { get; private set; }
    internal int NavigationReusedLocalFailures => _localSearch.ReusedFailures;
    internal Action<LocalNavigationEvent>? ObserveLocalNavigation { get; set; }
    internal NavigationForecastObserver? ObserveNavigationForecast { get; set; }
    internal PassageAdmission? PassageGate { get; set; }
    internal AlleyRecovery? BaseAlley { get; set; }

    /// <summary>Advances a tick using the world's live handles, previously indexed bodies and canonical movement order.</summary>
    public void Step(NavigationMap map, NavigationMap? lower, MotionIndex index,
        Entity[] actors, ReadOnlySpan<int> movementOrder, Dictionary<EntityId, int> membership,
        long tick, int speed, CancellationToken token) =>
        new MovementTick(this, map.Planner, lower?.Planner, index, actors, movementOrder, membership, tick, speed).Step(token);

    public void WriteGroupSlots(BinaryWriter writer)
    {
        writer.Write(_groupSlots.Length);
        foreach (var point in _groupSlots) { writer.Write(point.X); writer.Write(point.Y); }
        PassageGate?.WriteState(writer);
        BaseAlley?.WriteState(writer);
    }

    public void SnapshotGroup(RuntimeArchive archive)
    {
        archive.Layout<WorldPosition>("X", "Y", "Elevation");
        archive.Fields(this, "_bulkAllowed", "_groupSlots");
        PassageGate?.Snapshot(archive);
        BaseAlley?.Snapshot(archive);
    }

    private static void EnsureSnapshotLayouts(RuntimeArchive archive, bool globalRoutes)
    {
        if (archive.HasLayout<NavigationAgentState>()) return;
        archive.Layout<EntityId>("Value");
        archive.Layout<WorldPosition>("X", "Y", "Elevation");
        archive.Layout<NavigationAgentState>("TerrainStranded", "GroupMember", "GoalCell", "OrderGroup", "WaitTicks",
            "PathLength", "PathCursor", "YieldFor", "YieldDeadline", "LastProgressTick", "LocalTarget", "Route", "LocalPath");
        string[] route = ["Points", "Revision", "Cursor", "Waypoint", "HasWaypoint", "CostPrefix"];
        if (globalRoutes) archive.Layout<NavigationRoute>([.. route, "Crossings"]);
        else archive.LayoutOmitting<NavigationRoute>(["Crossings"], route);
    }

    public static void SnapshotAgent(RuntimeArchive archive, Entity entity, bool globalRoutes = false)
    {
        EnsureSnapshotLayouts(archive, globalRoutes);
        archive.Component<NavigationAgentState>(entity);
        if (archive.Reading && entity.Has<NavigationAgentState>() &&
            entity.Get<NavigationAgentState>().Route is { Crossings: { } crossings } route)
        {
            int previous = -1;
            foreach (int index in crossings)
            {
                if (index <= previous || index >= route.Points.Length) throw new InvalidDataException("Invalid route crossing.");
                previous = index;
            }
            if (route.Cursor < 0 || route.Cursor >= route.Points.Length)
                throw new InvalidDataException("Invalid global route cursor.");
        }
    }

    public static void WriteAgentState(BinaryWriter writer, Entity entity)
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

    public static bool HasGlobalRoute(Entity actor, NavigationMap map)
    {
        ref var agent = ref actor.Get<NavigationAgentState>();
        return agent.YieldFor.Value != 0 || agent.Route is { Crossings: not null } route && route.Revision == map.Grid.Revision;
    }

    public static void FollowGlobalRoute(Entity actor, NavigationMap map, GlobalWalkingRoute plan)
    {
        if (!ReferenceEquals(map.Grid, plan.Grid)) throw new ArgumentException("Route belongs to a different grid.", nameof(plan));
        int remainder = actor.Get<MotionState>().MovementRemainder;
        SetTarget(actor, plan.Points[^1], map);
        actor.Get<MotionState>().MovementRemainder = remainder;
        actor.Get<NavigationAgentState>().Route = new(plan.Points, map.Grid.Revision) { Crossings = plan.Crossings };
    }

    public static void SetTarget(Entity entity, WorldPosition target, NavigationMap? map)
    {
        ref var motion = ref entity.Get<MotionState>();
        ref var agent = ref entity.Get<NavigationAgentState>();
        ResetPath(ref agent);
        agent.OrderGroup = 0; motion.MovementRemainder = 0; agent.LocalTarget = default;
        if (motion.Target != target) { motion.DriveBackoff = 0; motion.Maneuver = default; }
        motion.Target = target;
        if (map is not null) agent.GoalCell = map.Grid.CellAt(target);
        motion.Moving = entity.Get<SpatialState>().Position != target;
        if (!motion.Moving) motion.DriveSpeed = 0;
    }

    /// <summary>Attaches navigation state to a newly placed actor during a structural ECS phase.</summary>
    public static void InitializeActor(Entity entity, NavigationMap? map)
    {
        var position = entity.Get<SpatialState>().Position;
        entity.Add(new NavigationAgentState(map?.Grid.CellAt(position) ?? -1, map is not null));
    }

    public static bool IsStranded(Entity actor) => actor.Get<NavigationAgentState>().TerrainStranded;

    public static void SetStranded(Entity actor, bool stranded) => actor.Get<NavigationAgentState>().TerrainStranded = stranded;

    public static bool HasWaited(Entity actor, int ticks) => actor.Get<NavigationAgentState>().WaitTicks >= ticks;

    public static long LastProgressTick(Entity actor) => actor.Get<NavigationAgentState>().LastProgressTick;

    public static void AssignCohort(Entity actor, bool group, long cohort)
    {
        ref var agent = ref actor.Get<NavigationAgentState>();
        agent.GroupMember = group;
        agent.OrderGroup = cohort;
    }

    public static void WriteCohortState(BinaryWriter writer, Entity actor) =>
        writer.Write(actor.Get<NavigationAgentState>().OrderGroup);

    public static void ClearLocalDetour(Entity actor) => ClearLocalDetour(ref actor.Get<NavigationAgentState>());

    public static void SetAirTarget(Entity actor, WorldPosition requested, BodyShape body, int width, int depth)
    {
        var position = actor.Get<SpatialState>().Position;
        ref var motion = ref actor.Get<MotionState>();
        motion.Target = new(Math.Clamp(requested.X, body.HalfWidth, width - body.HalfWidth),
            Math.Clamp(requested.Y, body.HalfHeight, depth - body.HalfHeight), position.Elevation);
        motion.Moving = requested.X != position.X || requested.Y != position.Y;
        ref var agent = ref actor.Get<NavigationAgentState>();
        agent.GroupMember = false;
        agent.TerrainStranded = false;
    }

    public static void Halt(Entity entity)
    {
        ref var motion = ref entity.Get<MotionState>();
        motion.Moving = false;
        motion.DriveSpeed = 0;
        motion.DriveBackoff = 0;
        motion.Maneuver = default;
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

    private static void ClearLocalDetour(ref NavigationAgentState agent)
    {
        agent.PathLength = agent.PathCursor = 0;
        agent.YieldFor = default; agent.YieldDeadline = 0;
    }

    public static WorldPosition GroundPosition(WorldPosition point, int fallback, NavigationGrid? grid) =>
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
            TerrainGeometry.Clear(grid, from, to, profile.Body,
                _navigation.UsesWeightedRoutes || profile.Locomotor.Drive.HasValue ? profile.Locomotor : null) &&
            _state._siteMovementClear?.Invoke(from, to, profile.Body) != false;

        private bool StopAllowed(Entity actor, WorldPosition point) =>
            StopAllowed(actor.Get<EntityIdentity>().Type, point, RoutePlanner(actor).Grid);

        private bool StopAllowed(int unitType, WorldPosition point, NavigationGrid grid)
        {
            var profile = _state._profiles[unitType];
            return profile.Aircraft || _state._rules.SiteStopClear(point, profile.Body) &&
                TerrainGeometry.CanStop(grid, point, profile.Body, profile.Locomotor);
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

    /// <summary>Advances direct movement in a world that does not use a navigation map.</summary>
    public void StepDirect(World? storage, int speed, bool spatialMovement,
        int width = WorldPosition.MaximumExtent, int depth = WorldPosition.MaximumExtent)
    {
        if (storage is null) return;
        lock (FrentStorageAccess.Gate)
            foreach (var (entity, spatial, motion, identity) in storage.Query<SpatialState, MotionState, EntityIdentity>().WithEntities())
                StepDirect(entity, ref spatial.Value, ref motion.Value, identity.Value.Type, speed, spatialMovement, width, depth);
    }

    private void StepDirect(Entity entity, ref SpatialState spatial, ref MotionState motion, int unitType,
        int speed, bool spatialMovement, int width, int depth)
    {
        if (!motion.Moving) { motion.DriveSpeed = 0; return; }
        var profile = _profiles[unitType];
        int factor = profile.Locomotor.Rules[0].Speed;
        if (profile.Locomotor.Drive is { } drive)
        {
            var facing = _rules.DriveFacing(entity);
            var step = AdvanceDrive(drive, spatial.Position, motion.Target, facing, motion.DriveSpeed, factor, true);
            if ((uint)step.Position.X > (uint)width || (uint)step.Position.Y > (uint)depth ||
                _siteMovementClear?.Invoke(spatial.Position, step.Position, profile.Body) == false)
            { motion.DriveSpeed = 0; return; }
            if (step.Facing != facing) _rules.DriveFacing(entity, step.Facing);
            spatial.Position = step.Position;
            motion.DriveSpeed = step.Speed;
            motion.Moving = spatial.Position != motion.Target;
            return;
        }
        if (spatialMovement && factor > 0)
            factor = Math.Max(1, (int)((long)factor * _rules.SpatialSpeedFactor(spatial.Position) / 1024));
        if (factor != 1024) speed = SpeedBudget(speed, factor, ref motion.MovementRemainder);
        var from = spatial.Position;
        var next = speed <= 0 ? from : spatialMovement ? _rules.AdvanceSpatial(from, motion.Target, speed) : StepTowards(from, motion.Target, speed);
        if (_siteMovementClear?.Invoke(from, next, profile.Body) != false) spatial.Position = next;
        motion.Moving = spatial.Position != motion.Target;
    }
}
