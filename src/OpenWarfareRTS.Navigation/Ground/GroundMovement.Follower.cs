using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private readonly ref partial struct MovementTick
    {
        private const int ProgressWindowTicks = 8;

        internal void Step(CancellationToken token)
        {
            if (_state._navigationGoals.Length < Count) Array.Resize(ref _state._navigationGoals, _entityHandles.Length);
            if (_state._handled.Length < _entityHandles.Length)
            { Array.Resize(ref _state._handled, _entityHandles.Length); Array.Resize(ref _state._cohort, _entityHandles.Length); Array.Resize(ref _state._cohortIds, _entityHandles.Length); }
            Array.Clear(_state._handled, 0, Count);
            _state.NavigationWaitingCount = _state.NavigationYields = _state.NavigationGoalExchanges = _state.NavigationQueueWaitingCount = 0;
            _state._localSearch.BeginTick(_navigation.Grid, _lower?.Grid);
            _navigation.ResetGroupMetrics();
            _state.GroupRouteBuildMilliseconds = 0; _state.GroupTranslating = false;
            var markedPassage = _lower is null ? _state.PassageGate : null;
            bool useBridges = markedPassage is null && _state.HasBridgePassages;
            var alley = _lower is null && !_navigation.UsesWeightedRoutes ? _state.BaseAlley : null;
            if (alley is not null) PrepareAlley(alley, token);
            if (markedPassage is null && alley is not { Phase: not AlleyRecovery.Stage.Idle }) TryBulkStep();
            else
            {
                _state._bulkAllowed = false;
                if (markedPassage is not null) PreparePassage(markedPassage);
            }
            _state._scheduled.Clear();
            if (markedPassage is null) PrepareRegularRoutes(token);
            if (_navigation.UsesWeightedRoutes) PrepareWeightedRoutes(_navigation, token);
            else { PrepareGroupRoutes(token); PreparePointRoutes(token); }
            if (_lower is { } lower)
            {
                lower.ResetGroupMetrics();
                PrepareWeightedRoutes(lower, token);
            }
            PrepareExits(token);
            ReserveRightOfWay();
            if (useBridges) PrepareBridgePassages(token);
            var reservation = _state.Reservation;
            if (reservation is not null)
            {
                _state.Reservation = null;
                if (!TryPrepareReservation(reservation)) reservation = null;
            }
            if (!_state.GroupTranslating && _state.ObserveNavigationForecast is not null) CaptureNavigationForecast(bulk: false);
            long movementStarted = _navigation.ObserveWeightedRoute is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            int driveSearches = 0, queueProbes = 0;
            int startTurnBudget = StartTurnPreviewsPerTick;
            int previewSteps = StartTurnPreviewsPerTick * StartTurnPreviewTicks;
            for (int order = 0; order < Count; order++)
            {
                token.ThrowIfCancellationRequested();
                int index = _movementOrder[(order + (int)(Tick % Count)) % Count];
                var entity = _entityHandles[index];
                ref var entitySpatial = ref entity.Get<SpatialState>();
                ref var entityMotion = ref entity.Get<MotionState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                int previousDriveSpeed = entityMotion.DriveSpeed;
                if (previousDriveSpeed != 0) entityMotion.DriveSpeed = 0;
                int backoff = entityMotion.DriveBackoff;
                if (backoff != 0) entityMotion.DriveBackoff = 0;
                var maneuver = entityMotion.Maneuver;
                if (!entityMotion.Moving || _state._handled[index])
                {
                    if (maneuver.Active) entityMotion.Maneuver = default;
                    continue;
                }
                if (_state._scheduled.Count > 0 && _state._trafficHold[index])
                {
                    entityMotion.Maneuver = default;
                    _state.RegularTrafficHolds++;
                    _state.NavigationWaitingCount++;
                    continue;
                }
                var grid = RoutePlanner(entity).Grid;
                var entityIdentity = entity.Get<EntityIdentity>();
                var type = _state._profiles[entityIdentity.Type];
                var bridgeIntent = useBridges ? _state._bridgeIntent[index] : default;
                var passageGate = markedPassage ?? bridgeIntent.Gate;
                bool bridgeStep = useBridges && !type.Aircraft && type.Body.Kind != BodyKind.None && RoutePlanner(entity) != _lower;
                if (maneuver.Active && (passageGate is not null || entityNavigation.YieldFor != default))
                    maneuver = entityMotion.Maneuver = default;
                var drive = type.Locomotor.Drive;
                bool startTurn = drive is { StartTurnRadius: > 0 } &&
                    (previousDriveSpeed == 0 || maneuver.Active || drive.Value.ArcOnCourseChange && previousDriveSpeed > 0) &&
                    passageGate is null && entityNavigation.YieldFor == default && entityNavigation.PathLength == 0 &&
                    entityNavigation.WaitTicks == 0 && alley is null or { Phase: AlleyRecovery.Stage.Idle };
                // Check once per new segment. A cancelled arc cannot restart while the same waypoint is active.
                bool starting = startTurn && entityNavigation.Route is { } segment &&
                    (!segment.HasWaypoint && segment.Cursor == 0 ||
                     drive is { ArcOnCourseChange: true } && segment.HasWaypoint && segment.Waypoint == entitySpatial.Position);
                // A start turn follows the current route. Only an accepted step renews it for the next tick.
                DriveLeg arc = default;
                if (maneuver.Active && drive is { StartTurnRadius: > 0 })
                {
                    if (startTurn && previousDriveSpeed > 0 && entityNavigation.Route is { HasWaypoint: true }) arc = maneuver.Current;
                    maneuver = entityMotion.Maneuver = default;
                }
                WorldPosition waypoint;
                if (reservation?.For(entityIdentity.Id) is { } reserved) waypoint = reserved.Waypoint;
                else if (maneuver.Active) waypoint = entityMotion.Target;
                else if (entityNavigation.YieldFor.Value != 0)
                {
                    if (Tick >= entityNavigation.YieldDeadline)
                    {
                        entityNavigation.YieldFor = default; entityNavigation.YieldDeadline = 0;
                        entityNavigation.PathLength = entityNavigation.PathCursor = 0; entityNavigation.Route = null;
                        entityMotion.Moving = entitySpatial.Position != entityMotion.Target;
                        continue;
                    }
                    if (entitySpatial.Position == entityNavigation.LocalTarget)
                    {
                        if (alley is { Phase: AlleyRecovery.Stage.Yielding } && entityNavigation.YieldDeadline == alley.Deadline &&
                            Array.BinarySearch(alley.Yielders, entityIdentity.Id.Value) >= 0)
                        { _state.NavigationWaitingCount++; continue; }
                        if (_indices.TryGetValue(entityNavigation.YieldFor, out int requester))
                        {
                            var other = _entityHandles[requester];
                            var otherPosition = other.Get<SpatialState>().Position;
                            var otherMotion = other.Get<MotionState>();
                            // Let a stalled pair past the outlet retry their routes before the yield deadline.
                            bool stalledAtExit = passageGate is not null &&
                                Tick - other.Get<NavigationAgentState>().LastProgressTick > ProgressWindowTicks &&
                                passageGate.BeyondSameExit(entitySpatial.Position, entityMotion.Target, otherPosition, otherMotion.Target);
                            // Leave room for a passing vehicle. Groups keep their compact slot spacing.
                            long releaseDistance = 1536;
                            if (!other.Get<NavigationAgentState>().GroupMember)
                            {
                                var requesterBody = _state._profiles[other.Get<EntityIdentity>().Type].Body;
                                int clearance = Math.Max(type.Body.HalfWidth, type.Body.HalfHeight) +
                                    Math.Max(requesterBody.HalfWidth, requesterBody.HalfHeight);
                                releaseDistance = Math.Max(releaseDistance, clearance + WorldPosition.UnitsPerCell);
                            }
                            if (otherMotion.Moving && !stalledAtExit &&
                                DistanceSquared(entitySpatial.Position, otherPosition) < releaseDistance * releaseDistance)
                            { _state.NavigationWaitingCount++; continue; }
                        }
                        entityNavigation.YieldFor = default; entityNavigation.YieldDeadline = 0; entityNavigation.Route = null;
                        entityMotion.Moving = entitySpatial.Position != entityMotion.Target;
                        continue;
                    }
                    waypoint = entityNavigation.PathCursor < entityNavigation.PathLength ? Path(index)[entityNavigation.PathCursor] : entityNavigation.LocalTarget;
                }
                else
                {
                    if (entitySpatial.Position == entityMotion.Target) { entityMotion.Moving = false; entityNavigation.WaitTicks = 0; continue; }
                    bool detouring = alley is { Phase: AlleyRecovery.Stage.Detour } && InAlleyCohort(entity, alley);
                    WorldPosition via = default;
                    bool bypass = !detouring && _state._exitCount > 0 && reservation is null && entityNavigation.GroupMember &&
                        !type.Aircraft && !drive.HasValue && entityNavigation.PathCursor == entityNavigation.PathLength &&
                        entityNavigation.Route is { Crossings: null } &&
                        TryDepotBypass(index, entitySpatial.Position, entityMotion.Target, out via);
                    if (!(detouring ? TryAlleyDetour(index, alley!, out waypoint) : TryWaypoint(index, out waypoint, bypass)))
                    {
                        _state.ObserveLocalNavigation?.Invoke(new(LocalNavigationEventKind.WaypointWait, entityIdentity.Id));
                        _state.NavigationWaitingCount++;
                        continue;
                    }
                    if (bypass)
                    {
                        waypoint = via;
                        entityNavigation.Route!.HasWaypoint = false;
                        _state.DepotBypassSteps++;
                    }
                    else if (entityNavigation.PathCursor < entityNavigation.PathLength) waypoint = Path(index)[entityNavigation.PathCursor];
                }
                if (passageGate is { ClearsApproaches: true } && entityNavigation.YieldFor.Value == 0 &&
                    !type.Aircraft && type.Body.Kind != BodyKind.None &&
                    passageGate.TryApproachWaypoint(entitySpatial.Position, entityMotion.Target, type.Body, out var approach) &&
                    ClearTerrain(index, entitySpatial.Position, approach))
                {
                    waypoint = approach;
                    if (waypoint == entitySpatial.Position)
                    {
                        _state.NavigationWaitingCount++;
                        continue;
                    }
                    entityNavigation.PathCursor = entityNavigation.PathLength = 0;
                    if (entityNavigation.Route is { } routeBeforeApproach) routeBeforeApproach.HasWaypoint = false;
                }
                // Finish draining the deck before a changed order sends a body back into its own stream.
                if (bridgeStep && passageGate is not null && entityNavigation.YieldFor == default &&
                    passageGate.TryDrainReversingBody(entitySpatial.Position, entityMotion.Target, type.Body, out var departure) &&
                    ClearTerrain(index, entitySpatial.Position, departure))
                {
                    waypoint = departure;
                    entityNavigation.PathCursor = entityNavigation.PathLength = 0;
                    if (entityNavigation.Route is { } routeBeforeDeparture) routeBeforeDeparture.HasWaypoint = false;
                }
                waypoint = GroundPosition(waypoint, entitySpatial.Position.Elevation, grid);
                int remainder = entityMotion.MovementRemainder;
                DriveStep driveStep = default;
                bool? driveTerrain = null;
                WorldPosition next;
                if (drive is { } settings)
                {
                    var facing = _state._rules.DriveFacing(entity);
                    int terrainSpeed = type.Locomotor.At(grid, entitySpatial.Position).Speed;
                    if (arc.Distance > 0)
                        driveStep = StartTurnStep(settings, entitySpatial.Position, facing, previousDriveSpeed, terrainSpeed, arc);
                    else if (maneuver.Active)
                        driveStep = AdvanceDriveLeg(settings, entitySpatial.Position, facing, previousDriveSpeed, terrainSpeed, maneuver.Current);
                    else
                    {
                        driveStep = AdvanceDrive(settings, entitySpatial.Position, waypoint, facing, previousDriveSpeed, terrainSpeed,
                            entityNavigation.YieldFor == default && waypoint == entityMotion.Target, backoff);
                        if (starting && driveStep.Position == entitySpatial.Position && driveStep.Facing != facing &&
                            startTurnBudget > 0 && previewSteps > 0 && entityNavigation.Route is { HasWaypoint: true })
                        {
                            startTurnBudget--;
                            arc = PreviewStartTurn(type, settings, grid, _motion.Resolve(entityIdentity.Id),
                                entitySpatial.Position, waypoint, facing, previousDriveSpeed, ref previewSteps);
                            if (arc.Distance > 0)
                                driveStep = StartTurnStep(settings, entitySpatial.Position, facing, previousDriveSpeed, terrainSpeed, arc);
                        }
                    }
                    if (driveStep.Position == entitySpatial.Position)
                    {
                        if (maneuver.Active) entityMotion.Maneuver = default;
                        if (driveStep.Facing != facing)
                        {
                            // The fixed circle or box occupies the same space throughout a pivot.
                            _state._rules.DriveFacing(entity, driveStep.Facing);
                            entityNavigation.LastProgressTick = Tick;
                            entityNavigation.WaitTicks = 0;
                        }
                        continue;
                    }
                    driveTerrain = TryDriveTerrain(type, entitySpatial.Position, driveStep, grid, out next) &&
                        (!maneuver.Active || maneuver.Current.Distance != driveStep.Speed || TerrainGeometry.CanStop(grid, next, type.Body, type.Locomotor));
                    // shortcut: a small slip along a free waypoint tangent avoids stalling against a wall before curvature-aware routing.
                    if (settings.PivotTurnRate == 0 && !maneuver.Active && driveTerrain == false && FollowDriveTangent(settings, entitySpatial.Position, waypoint, facing, driveStep.Speed) is { } tangent &&
                        TryDriveTerrain(type, entitySpatial.Position, tangent, grid, out var tangentEnd))
                    {
                        next = tangentEnd; driveStep = tangent; driveTerrain = true;
                    }
                    if (settings.PivotTurnRate == 0 && !maneuver.Active && driveTerrain == false && backoff == 0 && previousDriveSpeed == 0 && passageGate is null &&
                        entityNavigation.YieldFor == default && entityNavigation.WaitTicks >= 4 && settings.ReverseSpeed > 0)
                    {
                        var exit = ClearTerrain(type, entitySpatial.Position, entityMotion.Target, grid) ? entityMotion.Target : waypoint;
                        bool turnAround = DriveExitBehind(entitySpatial.Position, exit, facing);
                        bool searched = turnAround && driveSearches < DriveManeuverSearchesPerTick && (Tick + entityIdentity.Id.Value) % 4 == 0;
                        if (searched)
                        {
                            driveSearches++;
                            maneuver = FindDriveManeuver(type, settings, grid, _motion.Resolve(entityIdentity.Id),
                                entitySpatial.Position, exit, facing, token);
                            if (maneuver.Active)
                            {
                                driveStep = AdvanceDriveLeg(settings, entitySpatial.Position, facing, 0, terrainSpeed, maneuver.Current);
                                driveTerrain = TryDriveTerrain(type, entitySpatial.Position, driveStep, grid, out next);
                            }
                        }
                        if (!maneuver.Active && (!turnAround || searched) && CanBackOut(settings, entitySpatial.Position, waypoint, facing))
                        {
                            int room = settings.ReverseApproachDistance;
                            var retreat = AdvanceDrive(settings, entitySpatial.Position, waypoint, facing, 0, terrainSpeed, false, room);
                            if (retreat.Position != entitySpatial.Position && TryDriveTerrain(type, entitySpatial.Position, retreat, grid, out var retreatEnd))
                            { next = retreatEnd; driveStep = retreat; driveTerrain = true; backoff = room; }
                        }
                    }
                }
                else next = TerrainStep(entitySpatial.Position, ref entityMotion, type.Locomotor, waypoint, grid);
                if (next == entitySpatial.Position) continue;
                if (alley is not null && InAlleyCohort(entity, alley) && alley.HoldsEntry(entitySpatial.Position, next, type.Body))
                {
                    entityMotion.MovementRemainder = remainder;
                    entityNavigation.WaitTicks = 0;
                    _state.NavigationWaitingCount++;
                    continue;
                }
                if (_state._exitCount > 0 && reservation is null && !type.Aircraft && !drive.HasValue && type.Body.Kind != BodyKind.None &&
                    entityNavigation.YieldFor == default && (_state._sharedLine[index] || entityNavigation.GroupMember) &&
                    HoldForExit(index, entitySpatial.Position, ref next, entityMotion.Target, type.Body))
                {
                    _state.ExitHolds++;
                    entityMotion.MovementRemainder = remainder;
                    _state.NavigationWaitingCount++;
                    continue;
                }
                int entry = 0, mouthEntry = 0;
                bool held = false;
                if (passageGate is not null && !type.Aircraft && type.Body.Kind != BodyKind.None)
                {
                    if (markedPassage is not null)
                    {
                        entry = passageGate.Entry(entitySpatial.Position, next, entityMotion.Target, type.Body);
                        mouthEntry = passageGate.MouthEntry(entitySpatial.Position, next, type.Body);
                    }
                    else if (bridgeIntent.Direction != 0)
                    {
                        var target = passageGate.BeyondMouth(entityMotion.Target, bridgeIntent.Direction);
                        entry = passageGate.Entry(entitySpatial.Position, next, target, type.Body);
                    }
                    held = entry != 0 && passageGate.Hold(entry, entityIdentity.Id) ||
                        mouthEntry != 0 && passageGate.HoldMouth(mouthEntry, entityMotion.Target);
                }
                if (bridgeStep && !held) held = !CheckBridgeMouth(entitySpatial.Position, next, type.Body);
                // A denied forward step can still reveal a vehicle that needs the bank cleared.
                bool terrain = (!held || passageGate is { ClearsApproaches: true }) &&
                    (driveTerrain ?? ClearTerrain(type, entitySpatial.Position, next, grid));
                EntityId blockedBy = default;
                var body = terrain ? _motion.Resolve(entityIdentity.Id) : default;
                bool clear = terrain && _motion.ClearMove(body, next, out blockedBy);
                if (reservation is not null && reservation.MustWait(entityIdentity.Id, next, type.Body, clear, blockedBy, Tick))
                {
                    // This actor keeps its own route and cannot swap goals with,
                    // or start another yield for, a scheduled participant.
                    entityMotion.MovementRemainder = remainder;
                    _state.NavigationWaitingCount++;
                    continue;
                }
                if (!clear && passageGate is { ClearsApproaches: true } && blockedBy.Value != 0 &&
                    Tick - entityNavigation.LastProgressTick > ProgressWindowTicks && (Tick + entityIdentity.Id.Value) % 8 == 0 &&
                    _state._localSearch.Attempts < LocalSearchBudget && _indices.TryGetValue(blockedBy, out int approachBlocker) &&
                    TryYieldToDeparture(passageGate, index, approachBlocker))
                {
                    entityMotion.MovementRemainder = remainder;
                    _state.NavigationWaitingCount++;
                    continue;
                }
                if (held)
                {
                    if (maneuver.Active) entityMotion.Maneuver = default;
                    entityMotion.MovementRemainder = remainder;
                    entityNavigation.WaitTicks = 0;
                    _state.NavigationWaitingCount++;
                    continue;
                }
                if (!clear && !drive.HasValue && passageGate is not null && blockedBy.Value != 0 &&
                    Tick - entityNavigation.LastProgressTick > ProgressWindowTicks && _indices.TryGetValue(blockedBy, out int obstacle) &&
                    TrySidestepAtExit(passageGate, index, obstacle, body, grid, next, out var lateral))
                {
                    next = lateral;
                    entry = mouthEntry = 0;
                    clear = true;
                }
                if (!clear && terrain && passageGate is null && !drive.HasValue && !bridgeStep &&
                    (_state._scheduled.Count > 0 && _state._sharedLine[index] ||
                        _state._exitCount > 0 && !type.Aircraft && entityNavigation.GroupMember && NearPassage(index, entitySpatial.Position)) &&
                    (entityNavigation.WaitTicks >= ProgressWindowTicks ||
                        reservation is null && entityNavigation.GroupMember && entityNavigation.WaitTicks >= ProgressWindowTicks / 4 &&
                        AtCrowdedEntrance(index, entitySpatial.Position)) && entityNavigation.YieldFor == default &&
                    _indices.TryGetValue(blockedBy, out int stopped) && _state._rules.SameOwner(entity, _entityHandles[stopped]) &&
                    TryLeaveQueue(index, body, next, out var aside))
                {
                    if (entityNavigation.WaitTicks < ProgressWindowTicks) _state.EarlyTurnSteps++;
                    _state.RegularQueueExits++;
                    next = aside;
                    entityNavigation.PathCursor = entityNavigation.PathLength = 0;
                    if (entityNavigation.Route is { } resumedRoute) resumedRoute.HasWaypoint = false;
                    clear = true;
                }
                if (clear)
                {
                    if (entry != 0) passageGate!.Entered(entityIdentity.Id);
                    if (mouthEntry != 0) passageGate!.EnteredMouth();
                    if (bridgeStep) CheckBridgeMouth(entitySpatial.Position, next, type.Body, commit: true);
                    if (bridgeStep && passageGate is { IsOneCellWide: true } && entityNavigation.GroupMember &&
                        entityNavigation.YieldFor == default)
                        ExchangeSlotsOnDeparture(passageGate, index, entitySpatial.Position, next, type.Body);
                    entitySpatial.Position = next; entityNavigation.LastProgressTick = Tick;
                    _motion.SetEnd(body, next); entityNavigation.WaitTicks = 0;
                    if (drive.HasValue)
                    {
                        entityMotion.DriveSpeed = driveStep.Speed;
                        if (arc.Distance > 0 && arc.Distance > driveStep.Speed && next != waypoint)
                            entityMotion.Maneuver = new(arc with { Distance = arc.Distance - driveStep.Speed }, default, default);
                        if (maneuver.Active)
                        {
                            var remaining = next == entityMotion.Target ? default : maneuver.Advance(driveStep.Speed);
                            entityMotion.Maneuver = remaining;
                            if (!remaining.Active || maneuver.Current.Distance == driveStep.Speed) entityMotion.DriveSpeed = 0;
                            if (!remaining.Active)
                            {
                                ClearLocalDetour(ref entityNavigation);
                                if (entityNavigation.Route is { } resumed) resumed.HasWaypoint = false;
                            }
                        }
                        if (driveStep.Speed < 0 && backoff > 0)
                            entityMotion.DriveBackoff = Math.Max(0, backoff + driveStep.Speed);
                        _state._rules.DriveFacing(entity, driveStep.Facing);
                    }
                    if (entityNavigation.YieldFor.Value == 0 && next == entityMotion.Target) entityMotion.Moving = false;
                    if (bridgeStep && !entityMotion.Moving)
                        foreach (var gate in _state._bridgePassages.Values)
                            if (gate.IsOpen && gate.NearMouth(next, type.Body))
                                gate.Observe(next, next, type.Body, moving: false, progressing: false);
                    if (next == waypoint && entityNavigation.PathCursor < entityNavigation.PathLength) entityNavigation.PathCursor++;
                    if (entityNavigation.PathCursor == entityNavigation.PathLength && entityNavigation.PathLength > 0 && entityNavigation.Route is { } route)
                    { entityNavigation.PathLength = entityNavigation.PathCursor = 0; route.HasWaypoint = false; }
                    continue;
                }
                int blocker = blockedBy.Value != 0 && _indices.TryGetValue(blockedBy, out int blockedIndex) ? blockedIndex : -1;
                _state.ObserveLocalNavigation?.Invoke(new(terrain ? LocalNavigationEventKind.BodyBlocked : LocalNavigationEventKind.TerrainBlocked,
                    entityIdentity.Id, blockedBy, blocker >= 0 && _entityHandles[blocker].Get<MotionState>().Moving));
                if (maneuver.Active)
                {
                    int blockedTicks = maneuver.BlockedTicks + 1;
                    entityMotion.Maneuver = terrain && blockedTicks < DriveManeuver.MaximumBlockedTicks
                        ? maneuver with { BlockedTicks = blockedTicks } : default;
                    if (entityMotion.Maneuver.Active) { _state.NavigationWaitingCount++; continue; }
                }
                entityNavigation.WaitTicks = Math.Min(1024, entityNavigation.WaitTicks + 1);
                // Keep a short queue on its route while the outlet drains. A sidestep is still available after one window.
                if (_state._exitCount > 0 && terrain && blocker >= 0 && !drive.HasValue && !type.Aircraft &&
                    entityNavigation.YieldFor == default && entityNavigation.WaitTicks <= 2 * ProgressWindowTicks &&
                    (_state._sharedLine[index] || entityNavigation.GroupMember) && NearPassage(index, entitySpatial.Position) &&
                    _state._rules.SameOwner(entity, _entityHandles[blocker]))
                {
                    _state.NavigationWaitingCount++;
                    continue;
                }
                if (entityNavigation.YieldFor.Value == 0 && entityNavigation.WaitTicks >= 4 && entityNavigation.PathCursor == entityNavigation.PathLength &&
                    entityNavigation.Route is { } blockedRoute)
                {
                    int oldCursor = blockedRoute.Cursor; blockedRoute.HasWaypoint = false;
                    if (TryWaypoint(index, out _) && blockedRoute.Cursor > oldCursor) { _state.NavigationWaitingCount++; continue; }
                }
                if (blocker >= 0 && _state.Recovery == RecoveryMode.Automatic && entityNavigation.WaitTicks >= StalledTicks &&
                    queueProbes < LocalSearchBudget && (Tick + entityIdentity.Id.Value) % RetryStride == 0 &&
                    RecoveryAge(entity) is >= QueueProbe and < QueueProbe + RetryStride)
                {
                    queueProbes++;
                    if (TryPassQueue(index, blocker)) { _state.NavigationWaitingCount++; continue; }
                }
                if (blocker >= 0 && TryExchangeGoals(index, blocker)) { _state.NavigationWaitingCount++; continue; }
                if (blocker >= 0 && IsFollowing(index, blocker))
                {
                    _state.NavigationWaitingCount++; _state.NavigationQueueWaitingCount++;
                    // A small gap is enough to continue naturally when the front actor advances next tick.
                    continue;
                }
                if (entityNavigation.PathCursor < entityNavigation.PathLength)
                {
                    if (entityNavigation.WaitTicks >= 8) entityNavigation.PathLength = entityNavigation.PathCursor = 0;
                }
                else if (entityNavigation.WaitTicks >= 4 && (Tick + entityIdentity.Id.Value) % RetryStride == 0 && _state._localSearch.Attempts < LocalSearchBudget)
                {
                    var horizon = MovementMath.StepTowards(entitySpatial.Position, waypoint, 2048);
                    // Before asking a neighbour to yield, a large vehicle can try a wider detour
                    // around an occupied endpoint. Later retries retain the fine sampling for narrow gaps.
                    const int reach = 12 * 1024;
                    bool early = entityNavigation.WaitTicks < 2 * ProgressWindowTicks;
                    bool wideDetour = false;
                    bool largeSolo = !entityNavigation.GroupMember && drive is { PivotTurnRate: > 0 } &&
                        Math.Min(type.Body.HalfWidth, type.Body.HalfHeight) >= 2 * MotionIndex.BodyRadius;
                    if ((!early || largeSolo) && blocker >= 0 &&
                        entityNavigation.YieldFor == default && passageGate is null && entityNavigation.Route is { Crossings: null } &&
                        (!_entityHandles[blocker].Get<MotionState>().Moving ||
                         drive is { PivotTurnRate: > 0 } && _entityHandles[blocker].Get<NavigationAgentState>().YieldFor == entityIdentity.Id) &&
                        !_motion.ClearSegment(body, horizon, horizon))
                    {
                        wideDetour = early;
                        horizon = DistanceSquared(entitySpatial.Position, entityMotion.Target) <= (long)reach * reach
                            ? entityMotion.Target : MovementMath.StepTowards(entitySpatial.Position, waypoint, reach);
                    }
                    entityNavigation.PathLength = _state._localSearch.Find(grid, _motion, entityIdentity.Id, entitySpatial.Position,
                        horizon, Path(index), locomotor: PhysicalProfile(index),
                        sample: wideDetour ? 2 * MotionIndex.BodyRadius : LocalSample(entity));
                    entityNavigation.PathCursor = 0;
                    if (entityNavigation.PathLength == 0 && blocker >= 0 && _state._localSearch.Attempts < LocalSearchBudget) TryYield(index, blocker);
                }
                if (!terrain && entityNavigation.YieldFor.Value == 0)
                {
                    // Steering can leave the original visible segment; rebuild from the actual position.
                    entityNavigation.Route = null;
                }
                _state.NavigationWaitingCount++;
            }
            if (movementStarted != 0) _state.NavigationMovementTicks = System.Diagnostics.Stopwatch.GetTimestamp() - movementStarted;
        }

        private bool TrySidestepAtExit(PassageAdmission gate, int index, int obstacle, MotionIndex.BodyToken body,
            NavigationGrid? grid, WorldPosition next, out WorldPosition step)
        {
            step = default;
            var actor = _entityHandles[index];
            var position = actor.Get<SpatialState>().Position;
            var target = actor.Get<MotionState>().Target;
            var other = _entityHandles[obstacle];
            if (!gate.OpposedAtExit(position, target, other.Get<SpatialState>().Position, other.Get<MotionState>().Target)) return false;

            var oriented = gate.Orient(position);
            int stride = Math.Max(Math.Abs(next.X - position.X), Math.Abs(next.Y - position.Y)) / 2;
            if (stride == 0) return false;
            int side = Math.Sign(gate.Orient(target).Y - oriented.Y);
            if (side == 0) side = actor.Get<EntityIdentity>().Id.Value % 2 == 0 ? 1 : -1;
            // A short lateral step can fit when the regular detour samples leave two bodies stuck.
            for (int attempt = 0; attempt < 2; attempt++, side = -side)
            {
                var candidate = GroundPosition(gate.Orient(oriented with { Y = oriented.Y + side * stride }), position.Elevation, grid);
                if (!ClearTerrain(index, position, candidate) || !_motion.ClearMove(body, candidate, out _)) continue;
                step = candidate;
                return true;
            }
            return false;
        }

        private void PreparePassage(PassageAdmission gate)
        {
            gate.BeginTick();
            for (int i = 0; i < Count; i++)
            {
                var actor = _entityHandles[i];
                var profile = _state._profiles[actor.Get<EntityIdentity>().Type];
                if (profile.Aircraft || profile.Body.Kind == BodyKind.None || !_state._rules.IsOnMap(actor)) continue;
                var motion = actor.Get<MotionState>();
                ref var agent = ref actor.Get<NavigationAgentState>();
                gate.Observe(actor.Get<SpatialState>().Position, motion.Target, profile.Body, motion.Moving,
                    motion.Moving && Tick - agent.LastProgressTick <= ProgressWindowTicks);
            }
            gate.SelectDirection();
        }

        private void PreparePointRoutes(CancellationToken token)
        {
            var grid = _navigation.Grid;
            int goals = 0;
            for (int i = 0; i < Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var entity = _entityHandles[i];
                ref var entityMotion = ref entity.Get<MotionState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                if (!entityMotion.Moving || entityNavigation.GroupMember || entityNavigation.YieldFor.Value != 0 ||
                    entityNavigation.Route is { } existing && existing.Revision == grid.Revision) continue;
                if (!ClearTerrain(i, entityMotion.Target, entityMotion.Target)) { RejectRoute(entity); continue; }
                if (ClearTerrain(i, entity.Get<SpatialState>().Position, entityMotion.Target))
                    entityNavigation.Route = new([entityMotion.Target], grid.Revision);
                else _state._navigationGoals[goals++] = entityNavigation.GoalCell;
            }
            _navigation.PreparePoints(_state._navigationGoals.AsSpan(0, goals), token);
            for (int i = 0; i < Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var entity = _entityHandles[i];
                ref var entityMotion = ref entity.Get<MotionState>();
                ref var entityNavigation = ref entity.Get<NavigationAgentState>();
                if (!entityMotion.Moving || entityNavigation.GroupMember || entityNavigation.YieldFor.Value != 0 ||
                    entityNavigation.Route is { } existing && existing.Revision == grid.Revision) continue;
                int start = grid.CellAt(entity.Get<SpatialState>().Position);
                if (!_navigation.TryPointRoute(start, entityNavigation.GoalCell, entityMotion.Target, out var points, token)) continue;
                if (points is null) RejectRoute(entity);
                else entityNavigation.Route = new(points, grid.Revision);
            }
        }

        private bool TryWaypoint(int index, out WorldPosition waypoint, bool bypass = false)
        {
            var entity = _entityHandles[index];
            ref var entitySpatial = ref entity.Get<SpatialState>();
            ref var entityNavigation = ref entity.Get<NavigationAgentState>(); var grid = RoutePlanner(entity).Grid;
            waypoint = default;
            if (entityNavigation.Route is not { } route || route.Revision != grid.Revision) return false;
            // While bypassing, only verify that the convoy can still rejoin the current route.
            if (bypass && !route.HasWaypoint && route.Cursor < route.Points.Length &&
                ClearTerrain(index, entitySpatial.Position, route.Points[route.Cursor]))
            {
                waypoint = route.Points[route.Cursor];
                return true;
            }
            if (route.HasWaypoint && entitySpatial.Position != route.Waypoint) { waypoint = route.Waypoint; return true; }
            if (route.HasWaypoint) route.Cursor++;
            int last = route.Points.Length - 1;
            if (_state._scheduled.Count > 0 && _state._sharedLine[index] && route.Crossings is null)
                last = Math.Min(last, route.Cursor + 5);
            if (route.Crossings is { Length: > 0 } crossings)
            {
                int next = Array.BinarySearch(crossings, route.Cursor);
                if (next < 0) next = ~next;
                if (next < crossings.Length) last = crossings[next];
            }
            bool weighted = _navigation.UsesWeightedRoutes;
            if (weighted)
            {
                route.CostPrefix ??= new long[route.Points.Length];
                var previous = entitySpatial.Position; long cost = 0;
                for (int p = route.Cursor; p <= last; p++)
                {
                    var point = GroundPosition(route.Points[p], entitySpatial.Position.Elevation, grid);
                    long segment = TerrainCost.Segment(grid, PhysicalProfile(index)!, previous, point);
                    cost = segment == long.MaxValue || cost > long.MaxValue - segment ? long.MaxValue : cost + segment;
                    route.CostPrefix[p] = cost; previous = point;
                }
            }
            for (int i = last; i >= route.Cursor; i--)
            {
                var target = GroundPosition(route.Points[i], entitySpatial.Position.Elevation, grid);
                if (!ClearTerrain(index, entitySpatial.Position, target)) continue;
                if (weighted && TerrainCost.Segment(grid, PhysicalProfile(index)!, entitySpatial.Position, target) > route.CostPrefix![i]) continue;
                route.Cursor = i; route.Waypoint = waypoint = target; route.HasWaypoint = true; return true;
            }
            // A conservative start-cell center is also a useful recovery after a local detour.
            var center = GroundPosition(grid.Center(grid.CellAt(entitySpatial.Position)), entitySpatial.Position.Elevation, grid);
            if (entitySpatial.Position != center && ClearTerrain(index, entitySpatial.Position, center))
            { route.Waypoint = waypoint = center; route.HasWaypoint = false; return true; }
            entityNavigation.Route = null;
            return false;
        }

        private bool IsFollowing(int requesterIndex, int blockerIndex)
        {
            var a = _entityHandles[requesterIndex];
            ref var aSpatial = ref a.Get<SpatialState>();
            ref var aMotion = ref a.Get<MotionState>();
            var b = _entityHandles[blockerIndex];
            ref var bSpatial = ref b.Get<SpatialState>();
            ref var bMotion = ref b.Get<MotionState>();
            ref var bNavigation = ref b.Get<NavigationAgentState>();
            if (!bMotion.Moving || bNavigation.YieldFor.Value != 0 || bSpatial.Position == bMotion.Target ||
                Tick - bNavigation.LastProgressTick > ProgressWindowTicks) return false;
            var aTarget = bNavigation.Route is { Crossings: not null } &&
                a.Get<NavigationAgentState>().Route is { Crossings: not null, HasWaypoint: true } aRoute
                ? aRoute.Waypoint : aMotion.Target;
            var bTarget = bNavigation.Route is { Crossings: not null, HasWaypoint: true } bRoute
                ? bRoute.Waypoint : bMotion.Target;
            long ax = (long)aTarget.X - aSpatial.Position.X, ay = (long)aTarget.Y - aSpatial.Position.Y;
            long bx = (long)bTarget.X - bSpatial.Position.X, by = (long)bTarget.Y - bSpatial.Position.Y;
            Int128 cross = (Int128)ax * by - (Int128)ay * bx;
            return ax * bx + ay * by > 0 && cross * cross * 16 <= ((Int128)ax * ax + (Int128)ay * ay) * ((Int128)bx * bx + (Int128)by * by) &&
                DistanceSquared(bSpatial.Position, bTarget) < DistanceSquared(aSpatial.Position, bTarget);
        }

        private void TryYield(int requesterIndex, int blockerIndex)
        {
            var requester = _entityHandles[requesterIndex];
            var requesterIdentity = requester.Get<EntityIdentity>();
            ref var requesterNavigation = ref requester.Get<NavigationAgentState>();
            ref var requesterMotion = ref requester.Get<MotionState>();
            var blocker = _entityHandles[blockerIndex];
            ref var blockerSpatial = ref blocker.Get<SpatialState>();
            var blockerIdentity = blocker.Get<EntityIdentity>();
            ref var blockerNavigation = ref blocker.Get<NavigationAgentState>();
            ref var blockerMotion = ref blocker.Get<MotionState>();
            if (!_state._rules.CanYield(requester, blocker) || blockerNavigation.YieldFor.Value != 0 || IsFollowing(requesterIndex, blockerIndex) ||
                !requesterNavigation.GroupMember && requesterMotion.Target == blockerSpatial.Position) return;
            if (_state.Recovery is RecoveryMode.Automatic or RecoveryMode.Retreat or RecoveryMode.Refill or RecoveryMode.Fine &&
                TryRecover(requesterIndex, blockerIndex)) return;
            if (blockerMotion.Moving && blockerIdentity.Id.Value < requesterIdentity.Id.Value) return;
            BeginYield(requesterIndex, blockerIndex);
        }

        private bool TryYieldToDeparture(PassageAdmission gate, int index, int obstacle)
        {
            var actor = _entityHandles[index];
            var other = _entityHandles[obstacle];
            var position = actor.Get<SpatialState>().Position;
            var target = actor.Get<MotionState>().Target;
            var otherPosition = other.Get<SpatialState>().Position;
            var otherTarget = other.Get<MotionState>().Target;
            if (gate.LeavingTowardQueue(position, target, otherPosition, otherTarget))
                return _state._rules.CanYield(actor, other) && other.Get<NavigationAgentState>().YieldFor.Value == 0 && BeginYield(index, obstacle);
            if (gate.LeavingTowardQueue(otherPosition, otherTarget, position, target))
                return _state._rules.CanYield(other, actor) && actor.Get<NavigationAgentState>().YieldFor.Value == 0 && BeginYield(obstacle, index);
            return false;
        }

        private bool BeginYield(int requesterIndex, int blockerIndex)
        {
            var requester = _entityHandles[requesterIndex];
            var requesterIdentity = requester.Get<EntityIdentity>();
            var blocker = _entityHandles[blockerIndex];
            int length = _state._localSearch.Find(RoutePlanner(blocker).Grid, _motion, blocker.Get<EntityIdentity>().Id,
                blocker.Get<SpatialState>().Position, blocker.Get<MotionState>().Target, Path(blockerIndex),
                requester.Get<SpatialState>().Position, PhysicalProfile(blockerIndex), _state._profiles[requesterIdentity.Type].Body,
                sample: LocalSample(requester));
            if (length == 0) return false;
            return StartYield(requesterIdentity, blockerIndex, length);
        }

        private bool StartYield(EntityIdentity requesterIdentity, int blockerIndex, int length)
        {
            var blocker = _entityHandles[blockerIndex];
            var blockerIdentity = blocker.Get<EntityIdentity>();
            ref var blockerSpatial = ref blocker.Get<SpatialState>();
            ref var blockerNavigation = ref blocker.Get<NavigationAgentState>();
            ref var blockerMotion = ref blocker.Get<MotionState>();
            _state.ObserveLocalNavigation?.Invoke(new(LocalNavigationEventKind.YieldStarted, requesterIdentity.Id, blockerIdentity.Id, blockerMotion.Moving));
            blockerNavigation.YieldFor = requesterIdentity.Id; blockerNavigation.YieldDeadline = Tick + 128;
            blockerNavigation.PathLength = length; blockerNavigation.PathCursor = 0;
            blockerNavigation.LocalTarget = GroundPosition(Path(blockerIndex)[length - 1], blockerSpatial.Position.Elevation, RoutePlanner(blocker).Grid);
            blockerMotion.Moving = true; blockerNavigation.WaitTicks = 0;
            blockerNavigation.Route = null; _state.NavigationYields++;
            return true;
        }

        private void RejectRoute(Entity entity)
        {
            ref var entityMotion = ref entity.Get<MotionState>();
            ref var entityNavigation = ref entity.Get<NavigationAgentState>();
            entityMotion.Moving = false; entityNavigation.GroupMember = false; entity.Get<NavigationAgentState>().Route = null;
            entityNavigation.WaitTicks = entityNavigation.PathLength = entityNavigation.PathCursor = 0;
            entityNavigation.YieldFor = default; entityNavigation.YieldDeadline = 0; entityNavigation.LocalTarget = default;
            _state._rules.RouteRejected(entity, entityMotion.Target);
        }
    }
}
