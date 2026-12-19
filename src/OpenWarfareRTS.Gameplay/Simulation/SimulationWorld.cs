using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Frent;
using OpenWarfareRTS.Core.Capture;
using OpenWarfareRTS.Core.Construction;
using OpenWarfareRTS.Core.Economy;
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Transport;

namespace OpenWarfareRTS.Core;

/// <summary>Single-owner world. Hosts exchange commands and copied poses, never its mutable storage.</summary>
public sealed partial class SimulationWorld : Simulation<WorldCommand, WorldEvent>, ICaptureWorld, IConstructionWorld, IProductionWorld, ITransportWorld, IGroundMovementRules
{
    private readonly UnitDefinition[] _types;
    private readonly GameplayMechanics _mechanics;
    private readonly OrderSystem _orders;
    private readonly OrderCommands _orderCommands;
    private StanceSystem _stances => _orders.Stances;
    private readonly EconomySystem _economy;
    private readonly BuildRecipes _buildRecipes;
    private readonly ProductionSystem _production;
    private readonly CaptureSystem? _capture;
    private readonly ConstructionSystem? _construction;
    private readonly TransportSystem? _transport;
    private readonly ICombatTargetRule? _combatTargetRule;
    private readonly UnitTraitRuntime? _unitTraits;
    private readonly IEndOfTickRule? _endOfTick;
    private readonly GameplayPhase _phaseMask;
    private readonly NavigationMap? _navigation;
    private readonly MotionIndex? _motion;
    private readonly GroundMovement _groundMovement;
    private MotionIndex? _combatIndex;
    private long _orderGroupSequence;
    private int[] _movementOrder = [];
    private bool _orderDirty = true;
    private readonly IComparer<int> _idOrder;

    public int SpeedPerTick { get; }
    public NavigationGrid? BaseNavigationGrid => _baseGrid;
    public NavigationGrid? NavigationGrid => _navigation?.Grid;
    public int NavigationBuiltFields => _navigation?.BuiltFields ?? 0;
    public int NavigationVisitedCells => _navigation?.VisitedCells ?? 0;
    public double NavigationBuildMilliseconds => _navigation?.BuildMilliseconds ?? 0;
    public int MovingCount => CountMoving();

    public SimulationWorld(IEnumerable<UnitDefinition> unitTypes, int width, int depth, ulong seed = 1,
        int initialCapacity = 0, int tickRate = 25, int speedPerTick = 128,
        NavigationGrid? navigationGrid = null, int navigationWorkers = 1, int fieldsPerTick = 2,
        int cachedFields = 8, bool reverseNavigationJobs = false, IEnumerable<PlayerDefinition>? players = null)
        : this((ProductionRateRule?)null, unitTypes, width, depth, seed, initialCapacity, tickRate, speedPerTick,
            navigationGrid, navigationWorkers, fieldsPerTick, cachedFields, reverseNavigationJobs, players) { }

    public SimulationWorld(ProductionRateRule? productionRate, IEnumerable<UnitDefinition> unitTypes, int width, int depth,
        ulong seed = 1, int initialCapacity = 0, int tickRate = 25, int speedPerTick = 128,
        NavigationGrid? navigationGrid = null, int navigationWorkers = 1, int fieldsPerTick = 2,
        int cachedFields = 8, bool reverseNavigationJobs = false, IEnumerable<PlayerDefinition>? players = null)
        : this(new GameplayMechanics { ProductionRate = productionRate }, unitTypes, width, depth, seed, initialCapacity, tickRate,
            speedPerTick, navigationGrid, navigationWorkers, fieldsPerTick, cachedFields, reverseNavigationJobs, players) { }

    public static SimulationWorld CreateWithMechanics(GameplayMechanics mechanics, IEnumerable<UnitDefinition> unitTypes, int width, int depth,
        ulong seed = 1, int initialCapacity = 0, int tickRate = 25, int speedPerTick = 128,
        NavigationGrid? navigationGrid = null, int navigationWorkers = 1, int fieldsPerTick = 2,
        int cachedFields = 8, bool reverseNavigationJobs = false, IEnumerable<PlayerDefinition>? players = null)
        => new(mechanics, unitTypes, width, depth, seed, initialCapacity, tickRate, speedPerTick,
            navigationGrid, navigationWorkers, fieldsPerTick, cachedFields, reverseNavigationJobs, players);

    private SimulationWorld(GameplayMechanics mechanics, IEnumerable<UnitDefinition> unitTypes, int width, int depth,
        ulong seed, int initialCapacity, int tickRate, int speedPerTick, NavigationGrid? navigationGrid, int navigationWorkers,
        int fieldsPerTick, int cachedFields, bool reverseNavigationJobs, IEnumerable<PlayerDefinition>? players)
        : base(width, depth, seed, initialCapacity, tickRate)
    {
        ArgumentNullException.ThrowIfNull(mechanics);
        if (!Enum.IsDefined(mechanics.ConstructionPayment)) throw new ArgumentException("Invalid construction payment policy.", nameof(mechanics));
        if (mechanics.FogVisibilityHoldTicks is < 0 or > 250) throw new ArgumentOutOfRangeException(nameof(mechanics.FogVisibilityHoldTicks));
        if (!Enum.IsDefined(mechanics.RadarStyle)) throw new ArgumentException("Invalid radar style.", nameof(mechanics));
        if (!Enum.IsDefined(mechanics.FogMode)) throw new ArgumentException("Invalid fog mode.", nameof(mechanics));
        if (speedPerTick < 1 || speedPerTick > 1 << 20) throw new ArgumentOutOfRangeException(nameof(speedPerTick));
        _types = unitTypes.ToArray();
        if (_types.Length == 0 || _types.Any(t => t is null) || _types.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != _types.Length)
            throw new ArgumentException("Unit definitions must be nonempty, nonnull and uniquely named.", nameof(unitTypes));
        _passiveExperience = _types.Any(t => t.Veterancy?.Passive == true);
        if (_types.Any(t => t.Veterancy?.Rules.Any(r => r.On is ExperienceSource.Damage or ExperienceSource.Kill or
            ExperienceSource.Healing or ExperienceSource.Ability) == true)) _combatExperience = [];
        CompileEscortTypes();
        CompileSupplyDrops();
        _mechanics = mechanics;
        ArgumentNullException.ThrowIfNull(mechanics.Stances);
        if (mechanics.UnitTraits.Count > 0) _unitTraits = new(_types.Length, mechanics.UnitTraits, mechanics.UnitCommands);
        var custom = mechanics.UnitCommands == null ? null : new CustomOrderHandler(mechanics.UnitCommands,
            _unitTraits ?? throw new ArgumentException("Custom actions require unit traits.", nameof(mechanics)));
        var handlers = mechanics.Orders.Count == 0 && custom == null ? OrderHandlers.Standard : new(mechanics.Orders, custom);
        _transformationRecipes = CompileTransformations(mechanics.Transformations);
        bool usesCapture = _types.Any(type => type.Capturable is not null || type.Abilities.Any(a => a.Kind == AbilityKind.Capture));
        if (usesCapture && mechanics.Capture is null)
            throw new ArgumentException("Unit definitions require a capture mechanic.", nameof(mechanics));
        bool usesTransport = _types.Any(type => type.Transport is not null || type.Passenger is not null);
        if (usesTransport && mechanics.Transport is null)
            throw new ArgumentException("Unit definitions require a transport mechanic.", nameof(mechanics));
        bool usesConstruction = _types.Any(type => type.ConstructionRange > 0);
        if (usesConstruction && mechanics.Construction is null)
            throw new ArgumentException("Unit definitions require a construction mechanic.", nameof(mechanics));
        if (mechanics.GridPathfinder is not null && navigationGrid is null)
            throw new ArgumentException("A registered grid pathfinder requires a navigation grid.", nameof(navigationGrid));
        if (mechanics.Orbits != null && !mechanics.SpatialMovement)
            throw new ArgumentException("An orbital field requires spatial movement.", nameof(mechanics));
        if (mechanics.SpatialMovement && navigationGrid is not null)
            throw new ArgumentException("Spatial movement requires a world without a navigation grid.", nameof(navigationGrid));
        _economy = new(players, StorageGate, IsConstructing, mechanics.Buildings);
        bool hasFog = mechanics.FogCellSize.HasValue && mechanics.FogMode != OpenWarfareRTS.Core.Visibility.FogMode.Visible;
        bool hasSensors = _types.Any(t => t.Sensors is not null);
        if (hasFog || hasSensors)
        {
            var initialPlayers = new PlayerPose[_economy.PlayerCount];
            _economy.CopyPlayers(initialPlayers, null);
            var viewers = initialPlayers.Where(p => p.Id != 0).Select(p => p.Id).ToArray();
            if (hasFog)
            {
                if (mechanics.TerrainOccludesFog && navigationGrid is null)
                    throw new ArgumentException("Terrain fog requires a navigation grid.", nameof(navigationGrid));
                _fog = new(width, depth, viewers, mechanics.FogCellSize!.Value, mechanics.OptimizeFogGroups, mechanics.FogMode,
                    mechanics.FogVisibilityHoldTicks, Horizons != null ? (source,x,y) => Horizons!.MapVisibility(source,x,y) :
                        mechanics.TerrainOccludesFog ? TerrainSight(navigationGrid!, mechanics.DownhillVision) : null);
            }
            // Trusted diagnostic worlds without observers do not maintain player knowledge.
            if (hasSensors && viewers.Length > 0) _sensors = new(_types, viewers);
        }
        mechanics.Buildings.Validate(_types);
        _buildRecipes = new(_types, mechanics.Buildings);
        _production = new(this, _types, _buildRecipes, _economy, mechanics.ProductionRate, StorageGate);
        SpeedPerTick = speedPerTick;
        int maximumGroundStep = Math.Max(speedPerTick, _types.Max(type => type.Locomotor.Drive?.ForwardSpeed ?? 0));
        _idOrder = Comparer<int>.Create((a, b) => _entityHandles[a].Get<EntityIdentity>().Id.Value.CompareTo(_entityHandles[b].Get<EntityIdentity>().Id.Value));
        if (navigationGrid is not null)
        {
            if (speedPerTick > 1024) throw new ArgumentOutOfRangeException(nameof(speedPerTick), "The current local motion budget allows at most 1024 world units per tick.");
            if (width != (long)navigationGrid.Width * navigationGrid.CellSize || depth != (long)navigationGrid.Height * navigationGrid.CellSize)
                throw new ArgumentException("World bounds must match the navigation grid.", nameof(navigationGrid));
            _baseGrid = navigationGrid;
            _navigation = new(navigationGrid, GameplayNavigation.Build(navigationGrid, _types), navigationWorkers, fieldsPerTick,
                cachedFields, reverseNavigationJobs, GameplayNavigation.CreatePathfinder(mechanics.GridPathfinder), mechanics.UseCoarseCorridors);
            _motion = new(maximumGroundStep);
            _motion.Clear(initialCapacity);
        }
        if (_combatIndex is null && _motion is null && (_transformationRecipes.Count != 0 || _types.Any(t => t.AmmoSupplier is not null || t.Weapon is not null || t.Footprint is not null || t.TaskQueues.Count > 0 || t.Transport is not null))) _combatIndex = new(_types.Any(t => t.Flight is not null) ? Math.Max(1024, maximumGroundStep) : maximumGroundStep);
        if (mechanics.Capture is { } capture && (usesCapture || !ReferenceEquals(capture, GameplayMechanics.BuiltInCapture)))
            _capture = new(this, capture.Create());
        if (mechanics.Transport is { } transport && (usesTransport || !ReferenceEquals(transport, GameplayMechanics.BuiltInTransport)))
            _transport = new(this, transport.Create(), _types, mechanics.CargoTransfers);
        if (mechanics.Construction is { } construction && (usesConstruction || !ReferenceEquals(construction, GameplayMechanics.BuiltInConstruction)))
            _construction = new(this, construction.Create(), mechanics.ConstructionPayment);
        _groundMovement = new(_types.Select(t => new MovementProfile(t.Locomotor, t.Flight is not null)).ToArray(), this,
            _construction is { } sites ? sites.SiteMovementClear : null);
        _orders = new(actors: this, movement: this, weapons: this, activities: this, escorts: this,
            handlers, mechanics.Stances, _capture, _transport, _construction);
        _orderCommands = new(_orders, this);
        _combatTargetRule = mechanics.CombatTargeting?.Create();
        if (mechanics.Victory is { } victory && victory.Matches.Length != _types.Length)
            throw new ArgumentException("Victory setup does not match the unit catalog.", nameof(mechanics));
        Match = mechanics.Victory?.Initial;
        if (mechanics.Victory is { Legacy: false }) _totals = new PlayerStatistics[9];
        _endOfTick = mechanics.EndOfTick?.Create();
        if (_endOfTick != null)
        {
            _phaseMask = (_endOfTick as IPhasedGameplayRule)?.Phases ?? GameplayPhase.EndOfTick;
            IPhasedGameplayRule.Validate(_phaseMask);
        }
    }

    public EntityId AddInitialUnit(int unitType, WorldPosition position, uint owner = 0, uint states = 0)
        => AddInitialUnit(unitType, position, owner, states, false, false);

    public EntityId AddInitialMapUnit(int unitType, WorldPosition position, uint owner, bool isStart,
        int quarterTurns = 0, int? initialHealth = null, uint states = 0)
        => AddInitialUnit(unitType, position, owner, states, true, isStart, quarterTurns, initialHealth);

    private EntityId AddInitialUnit(int unitType, WorldPosition position, uint owner, uint states, bool strictMapPlacement, bool isStart,
        int quarterTurns = 0, int? initialHealth = null)
    {
        ThrowIfDisposed();
        if (Tick != 0) throw new InvalidOperationException("After initialization, entities are created through commands.");
        ValidatePosition(position);
        ValidateType(unitType);
        ValidateVisionOwner(owner);
        var type = _types[unitType].WithRotation(quarterTurns);
        if (initialHealth is { } hp && (hp < 1 || hp > type.MaxHealth))
            throw new ArgumentOutOfRangeException(nameof(initialHealth), "Initial HP must fit the unit's maximum health.");
        if (type.Flight is not null && !FlightPlacementAllowed(type, position, owner))
            throw new ArgumentException("Initial aircraft placement is occupied or has no compatible landing surface.", nameof(position));
        if (type.Footprint is { } footprint)
        {
            if (isStart && _baseGrid is { } basis && (!FootprintFits(footprint, position) || !footprint.AllowsConstruction(basis, position, type.Locomotor)))
                throw new ArgumentException("Starting footprint cannot be placed on this terrain.", nameof(position));
            if (strictMapPlacement && _motion is not null && !InitialMapFootprintClear(footprint, position))
                throw new ArgumentException("Initial footprint overlaps another footprint.", nameof(position));
        }
        else if (!StopAllowed(unitType, position))
            throw new ArgumentException("Initial terrain does not permit stopping.", nameof(position));
        if (!PrepareFootprint(type, position, out var footprintGrid)) throw new ArgumentException("Footprint placement is out of bounds, misaligned or would trap an existing body.", nameof(position));
        if (_navigation is not null && type.Footprint is null && type.Flight is null)
        {
            if (!_motion!.ClearPlacement(position, out _, _types[unitType].Body))
                throw new ArgumentException("Initial navigation placement is blocked or occupied.", nameof(position));
        }
        if ((states & ~_types[unitType].AllowedStateMask) != 0) throw new ArgumentOutOfRangeException(nameof(states));
        try
        {
            var id = Spawn(unitType, position, owner, states, initialHealth: initialHealth, quarterTurns: quarterTurns);
            if (footprintGrid is not null) CommitGrid(footprintGrid);
            return id;
        }
        catch { _failed = true; throw; }
    }

    internal void RequirePublishableFrame() => RequireCompletedBoundary();

    protected override void PrepareStep()
    {
        if (MeasureNavigationTick)
        {
            NavigationDestinationTicks = 0;
            NavigationDestinationQueries = 0;
        }
        _snapshotOrigin ??= Report().StateHash;
        CaptureCommandVision();
        _conditionGrants?.Expire(Tick + 1);
        _sensors?.Expire(Tick + 1);
        RebuildMotionIndex();
        // Commands refer to the last published positions. Validate and project
        // their destinations in that frame before carrying them into the next.
        _applyingOrbitalCommands = CurrentOrbits is { Dynamic: true };
    }

    protected override void Update(CancellationToken cancellationToken)
    {
        _applyingOrbitalCommands = false;
        if (CurrentOrbits is { Dynamic: true } field) AdvanceOrbitalFrame(field);
        RunPhase(GameplayPhase.AfterCommands);
        AdvanceRecon();
        CapturePreviousFacings();
        CompleteTransformations();
        PrepareUpgrades();
        SynchronizeVisibility(cancellationToken);
        ForgetHiddenTargets();
        RefreshTransitPlans();
        UpdateOrders();
        _capture?.EndOrders(Tick);
        EnsureMotionIndex();
        SuspendAirMovement();
        long phaseStart = MeasureNavigationTick ? Stopwatch.GetTimestamp() : 0;
        if (_navigation is not null) UpdateNavigation(cancellationToken);
        else UpdateDirectMovement();
        if (phaseStart != 0) NavigationPhaseTicks = Stopwatch.GetTimestamp() - phaseStart;
        UpdateFlights();
        AdvanceTransit();
        AdvanceExperience();
        RunPhase(GameplayPhase.AfterMovement);
        SynchronizeVisibility(cancellationToken);
        ForgetHiddenTargets();
        phaseStart = MeasureNavigationTick ? Stopwatch.GetTimestamp() : 0;
        UpdateWeapons();
        CompleteDeployments();
        if (phaseStart != 0) NavigationCombatTicks = Stopwatch.GetTimestamp() - phaseStart;
        if (_lostEscortControllers.Count != 0)
        {
            foreach (uint id in _lostEscortControllers) RemoveEscortLinks(new(id), wreck: false, removingController: false);
            _lostEscortControllers.Clear();
        }
        RunPhase(GameplayPhase.AfterCombat);
        UpdateAmmoRequests();
        AdvanceAirService();
        AdvanceTransformations();
        _construction?.Advance();
        RunPhase(GameplayPhase.BeforeSupply);
        AdvanceSupply();
        _economy.AdvanceIncome(ExistingStorage, Tick);
        _production.Advance(ExistingStorage, StepCancellation);
        DeployEscorts();
        ClearStoppedPassages();
        RunPhase(GameplayPhase.AfterProduction);
        SynchronizeVisibility(cancellationToken);
        ForgetHiddenTargets();
        UpdatePresentation();
        if (_transformations.Count != 0) ApplyTransformationFacings();
        RunPhase(GameplayPhase.EndOfTick);
        SynchronizeVisibility(cancellationToken);
        if (_mechanics.Victory is { } victory) ResolveVictory(victory, cancellationToken);
    }

    private void RunPhase(GameplayPhase phase)
    {
        bool actors = _unitTraits != null && (_unitTraits.Phases & phase) != 0;
        if (!actors && (_phaseMask & phase) == 0) return;
        StepCancellation.ThrowIfCancellationRequested();
        var tick = new GameplayTick(this, phase);
        if (actors) _unitTraits!.Advance(tick, StepCancellation);
        if ((_phaseMask & phase) != 0) _endOfTick!.Advance(tick);
    }

    internal bool TryGetGameplayType(EntityId id, out int unitType)
    {
        if (TryGetEntity(id, out var entity)) { unitType = entity.Get<EntityIdentity>().Type; return true; }
        unitType = -1;
        return false;
    }

    internal bool TryGetGameplayOwner(EntityId id, out uint owner)
    {
        if (TryGetEntity(id, out var entity)) { owner = entity.Get<OwnershipState>().Owner; return true; }
        owner = 0;
        return false;
    }

    /// <summary>Check the shape of a recorded command before accepting a saved session.</summary>
    public void ValidateRecordedCommand(WorldCommand command) => ValidateCommand(command);

    protected override void ValidateCommand(WorldCommand command)
    {
        const string batchArgument = "commands";
        if (!Enum.IsDefined(command.Kind))
            throw new ArgumentException("Commands must have a known kind.", batchArgument);
        if (command.Kind == CommandKind.Surrender && !command.IsValidSurrender())
            throw new ArgumentException("Only a player may surrender their own seat.", batchArgument);
        if (command.Kind == CommandKind.Custom && !command.IsValidCustomAction())
            throw new ArgumentException("Invalid custom action.", batchArgument);
        if (!command.HasValidContactTarget())
            throw new ArgumentException("Invalid observation target.", batchArgument);
        if (command.Kind == CommandKind.SetStance && (!_stances.Contains((UnitStance)command.Amount) ||
            command.Queued || command.TargetEntity != default || command.Position != default))
            throw new ArgumentException("SetStance requires a known stance without a target or queue flag.", batchArgument);
        if (command.Kind == CommandKind.Follow && command.TargetEntity == default)
            throw new ArgumentException("Follow requires an actor target.", batchArgument);
        if (command.Kind is CommandKind.Defend or CommandKind.ForceFire && command.TargetEntity == default)
            ValidatePosition(command.Position);
        if (command.Kind == CommandKind.Patrol)
        {
            if (command.TargetEntity != default) throw new ArgumentException("Patrol requires a ground point.", batchArgument);
            ValidatePosition(command.Position);
        }
        if (command.Kind is CommandKind.Move or CommandKind.MoveAll or CommandKind.MoveGroup or CommandKind.Scatter or CommandKind.Spawn or CommandKind.BlockCell or CommandKind.UnblockCell or CommandKind.Aim or CommandKind.AttackMove or CommandKind.MoveSelected or CommandKind.UseAbility or CommandKind.Custom or CommandKind.PlaceProduced or CommandKind.SetRally or CommandKind.UnloadAt or CommandKind.PlanConstruction or CommandKind.Land)
            ValidatePosition(command.Position);
        if (command.Kind == CommandKind.Transform)
        {
            if (command.Entity == default || command.Recipients is not null || command.Queued ||
                string.IsNullOrWhiteSpace(command.Action) || command.Action.Length > 128)
                throw new ArgumentException("Transform requires one actor and a named transition.", batchArgument);
            if (!command.TransformHere) ValidatePosition(command.Position);
        }
        if (command.Kind == CommandKind.StartUpgrade && command.Action is { Length: > 128 })
            throw new ArgumentException("Upgrade ID is too long.", batchArgument);
        if (command.Kind is CommandKind.UseAbility or CommandKind.SetAutoCast or CommandKind.EnqueueTask or CommandKind.CancelTasks or CommandKind.PlaceProduced or CommandKind.PlanConstruction)
            if (string.IsNullOrWhiteSpace(command.Action) || command.Action.Length > 128 || command.Amount < 1 || command.Kind == CommandKind.EnqueueTask && command.Amount > 256 || command.TaskId < 0)
                throw new ArgumentException("Custom actions require a valid ID, amount and task identity.", batchArgument);
        if (command.Kind == CommandKind.Scatter && (command.Position.X == 0 || command.Position.Y == 0))
            throw new ArgumentException("Scatter area must have positive extents.", batchArgument);
        if ((uint)command.QuarterTurns > 3 ||
            command.QuarterTurns != 0 && command.Kind is not (CommandKind.Spawn or CommandKind.PlanConstruction or CommandKind.PlaceProduced or CommandKind.Transform))
            throw new ArgumentException("A building orientation requires 0 to 3 quarter turns.", batchArgument);
        if (command.Kind == CommandKind.Spawn)
        {
            ValidateType(command.UnitType);
            if (command.QuarterTurns != 0 && _types[command.UnitType].Footprint is null)
                throw new ArgumentException("Only footprints can be rotated.", batchArgument);
        }
        if (command.Kind == CommandKind.PlayAnimation && (command.Animation < 0 || command.DurationTicks < 1 ||
            command.DurationTicks > 1000000 || !Enum.IsDefined(command.Track)))
            throw new ArgumentException("Animation commands require a valid track, nonnegative ID and duration in 1..1000000 ticks.", batchArgument);
        if (command.Kind is CommandKind.GrantCondition or CommandKind.RevokeCondition && command.Recipients is not null)
            throw new ArgumentException("Condition commands target a single entity.", batchArgument);
        if (command.Kind == CommandKind.GrantCondition && (command.Condition != GameplayConditions.WeaponsDisabled || command.DurationTicks is < 0 or > 1000000))
            throw new ArgumentException("GrantCondition requires WeaponsDisabled and a duration in 0..1000000 ticks.", batchArgument);
        if (command.Kind == CommandKind.RevokeCondition && command.ConditionGrantId <= 0)
            throw new ArgumentException("RevokeCondition requires a positive grant ID.", batchArgument);
        if ((command.Kind is CommandKind.BlockCell or CommandKind.UnblockCell or CommandKind.MoveGroup) && _navigation is null)
            throw new ArgumentException("This world has no navigation layer.", batchArgument);
    }

    public void CopyPoses(Span<EntityPose> destination) => CopyPoses(destination, null);

    internal void CopyPoses(Span<EntityPose> destination, FrameExchange.OrderGuideBuffer? pendingGuides)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("An interrupted world cannot publish a frame.");
        if (destination.Length < Count) throw new ArgumentException("Destination is too small.", nameof(destination));
        pendingGuides?.Clear();
        int weaponOffset = 0;
        for (int i = 0; i < Count; i++)
        {
            ref var entity = ref _entityHandles[i];
            var entityIdentity = entity.Get<EntityIdentity>();
            ref var entityPresentation = ref entity.Get<PresentationState>();
            ref var entityOwnership = ref entity.Get<OwnershipState>();
            ref var entityCombat = ref entity.Get<CombatState>();
            ref var entityOrders = ref entity.Get<OrderState>();
            ref var entityMotion = ref entity.Get<MotionState>();
            int health = entity.Get<HealthState>().Current;
            var type = _types[entityIdentity.Type];
            uint states = entityPresentation.VisualStates;
            if (entity.Has<SubmergenceState>() && type.States.Contains("submerged")) states &= ~type.StateMask("submerged");
            var bodyAnimation = entityPresentation.BodyAnimation;
            foreach (var rule in type.Definition.Presentation!.ConditionalStates)
            {
                if (!AllowsCondition(entity, rule.Condition)) continue;
                states |= rule.Mask;
                if (entityPresentation.BodyAnimationOverride) continue;
                int animation = bodyAnimation.Animation == type.MoveAnimation ? rule.Move :
                    bodyAnimation.Animation == type.IdleAnimation ? rule.Idle : -1;
                if (animation >= 0) bodyAnimation = bodyAnimation with { Animation = animation };
            }
            if (IsAircraft(entity) && type.States.Contains("airborne"))
                states = Airborne(entity) ? states | type.StateMask("airborne") : states & ~type.StateMask("airborne");
            if (type.Ammo is not null && type.States.Contains("spent") &&
                AmmoService.Depleted(type, entity.Get<AmmoState>(), entity.Get<CombatState>().Weapons))
                states |= type.StateMask("spent");
            var carrier = TransportSystem.Project(_transport, entity, type, ref states, out var spatial);
            bool docked = IsDockedDrone(entityIdentity.Id);
            if (docked)
            {
                carrier = _droneControllers[entityIdentity.Id].Controller;
                spatial = EscortOrderSource(_entityHandles[_indices[carrier]]).Get<SpatialState>();
            }
            if (type.DroneEscort is { Deployment: not DroneDeployment.Airborne } &&
                type.States.Contains("drone-docked") && _escorts.TryGetValue(entityIdentity.Id.Value, out var escorts))
            {
                foreach (var drone in escorts.Drones)
                    if (IsDockedDrone(drone))
                    {
                        states |= type.StateMask("drone-docked");
                        break;
                    }
            }
            var facing = entityPresentation;
            CargoDescent drop = default;
            bool externalCargo = false;
            if (carrier != default && !docked)
            {
                var host = _entityHandles[_indices[carrier]];
                drop = host.Has<FlightState>() ? _transport!.CargoDrop(host, entityIdentity.Id, host.Get<OrderState>(), host.Get<FlightState>()) : default;
                if (drop.Ticks > 0) drop = drop with { Destination = GroundPosition(drop.Destination, 0) };
                externalCargo = TypeOf(host).Transport?.External == true || drop.Ticks > 0;
                if (externalCargo) facing = host.Get<PresentationState>();
            }
            var construction = _construction?.Project(entity, type, ref states) ?? default;
            if (!construction.Active && type.LowPowerVisualMask != 0 && ReadConditions(type, entityOwnership.Owner).HasFlag(GameplayConditions.LowPower))
                states |= type.LowPowerVisualMask;
            if (type.WeaponDisableVisualMask != 0 && WeaponsDisabled(entityIdentity.Id))
                states |= type.WeaponDisableVisualMask;
            var transformation = ReadTransformation(entityIdentity.Id);
            if (transformation.Phase is TransformationPhase.Preparing or TransformationPhase.Finishing &&
                type.States.Contains("constructing")) states |= type.StateMask("constructing");
            var rally = ProductionSystem.Project(entity, type, ref states);
            bool underBridge = !externalCargo && carrier == default && UnderBridge(entity);
            if (underBridge && type.States.Contains("under-bridge")) states |= type.StateMask("under-bridge");
            var upgrade = ReadUpgrade(entity, type, ref states);
            var supply = ReadSupply(entity, type, ref states);
            var capture = _capture?.GetProgress(entity, entityOrders) ?? default;
            var captureTarget = _capture?.GetTargetProgress(entity, type) ?? default;
            destination[i] = new(entityIdentity.Id, entityIdentity.Type, spatial.Previous, spatial.Position,
                new(entityOwnership.Owner, facing.PreviousBodyFacing, facing.BodyFacing,
                    externalCargo ? facing.PreviousBodyFacing : facing.PreviousWeaponFacing, externalCargo ? facing.BodyFacing : facing.WeaponFacing,
                    bodyAnimation, entityPresentation.WeaponAnimation, states),
                new(!entityOrders.HasOrder && supply.Automatic ? UnitActionKind.Ability : entityOrders.ActiveOrder.Kind, entityOrders.OrderPhase,
                    entityOrders.HasOrder && (entityOrders.ActiveOrder.GlobalRoute || entityOrders.ActiveOrder.Kind is UnitActionKind.AttackMove or UnitActionKind.Patrol or UnitActionKind.ForceFire or UnitActionKind.Custom) ? entityOrders.ActiveOrder.Position : entityMotion.Target, entityOrders.HasOrder && entityOrders.ActiveOrder.Kind is UnitActionKind.Build or UnitActionKind.UpgradeSupport or UnitActionKind.Capture or UnitActionKind.Pickup or UnitActionKind.Custom ? entityOrders.ActiveOrder.Target : entityOrders.CombatTarget, entityOrders.PendingOrders?.Count ?? 0, entityCombat.WeaponReadyTick, capture.Progress, capture.Duration), health, weaponOffset, entityCombat.Weapons.Length, GroundMovement.IsStranded(entity), rally.HasRally, rally.Rally, carrier, construction, entityOrders.AutoBuild, supply, upgrade, captureTarget)
                { Stance = entityOrders.Stance, RallyTarget = rally.RallyTarget, Cloaked = IsOpticallyConcealed(entity), UnderBridge = underBridge, Emitter = ReadEmitterVisual(entity), QuarterTurns = type.Footprint is not null ? RotationOf(entity) : 0, Transformation = transformation,
                    ReadyActions = ReadyActions(entity, entityIdentity),
                    Guide = ReadOrderGuide(entity, entityIdentity.Id, entityOrders, entityMotion.Target, supply),
                    Submergence = ProjectSubmergence(entity), ExternalCargo = externalCargo, Transit = ReadTransitPose(entityIdentity.Id),
                    TransitEndpoint = ReadTransitEndpointPose(entityIdentity.Id, type),
                    CargoDrop = drop,
                    DroneController = _droneControllers.Count == 0 ? default : _droneControllers.GetValueOrDefault(entityIdentity.Id).Controller,
                    EscortArmed = (type.CanSwitchDrones || type.DroneEscort is not null) &&
                        EscortDesignationWeapon(entity, requireDeployed: true) is not null,
                    EscortReturning = _escortSorties.Count != 0 && _escortSorties.TryGetValue(entityIdentity.Id, out var sortie) &&
                        sortie.Phase is SortiePhase.Returning or SortiePhase.Reloading,
                    Experience = type.Veterancy == null ? 0 : entity.Get<ExperienceState>().Points,
                    Ammo = type.Ammo is null ? default : ReadAmmo(entity),
                    Flight = IsAircraft(entity) ? entity.Get<FlightState>().Snapshot(!docked && Airborne(entity)) : default };
            if (pendingGuides is not null && (entityOrders.PendingOrders is { Count: > 0 } ||
                entityOrders.HasOrder && entityOrders.ActiveOrder.PatrolRoute is { Count: > 1 }))
                CopyPendingOrderGuides(entityIdentity.Id, entityOrders, destination[i].Guide, pendingGuides);
            weaponOffset += entityCombat.Weapons.Length;
        }
    }

    public int ConstructionProjectCount => _construction?.ProjectCount ?? 0;

    public void CopyConstructionProjects(Span<ConstructionProjectPose> destination)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("An interrupted world cannot publish a frame.");
        if (destination.Length < ConstructionProjectCount) throw new ArgumentException("Destination is too small.", nameof(destination));
        _construction?.CopyProjects(destination);
    }

    public override SimulationReport Report()
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("An interrupted world has no completed state.");
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            SynchronizeVisibility();
            if (_fog is not null) { writer.Write(29); _fog.WriteState(writer); }
            _sensors?.WriteState(writer);
            if (_fieldDeployment.Count > 0)
            {
                writer.Write(-33); writer.Write(_fieldDeployment.Count);
                foreach (var (id, state) in _fieldDeployment.OrderBy(p => p.Key.Value))
                { writer.Write(id.Value); writer.Write(state.Position.X); writer.Write(state.Position.Y); writer.Write(state.Position.Elevation); writer.Write(state.StoppedAt); }
            }
            WriteTeams(writer);
            if (_mechanics.Victory is { } victory) WriteVictory(writer, victory);
            WriteMechanics(writer);
            WriteBridges(writer);
            WriteTransit(writer);
            WriteRecon(writer);
            if (_escorts.Count != 0) { writer.Write(-41); WriteEscorts(writer); }
            if (_escortSorties.Count != 0) { writer.Write(-43); WriteEscortSorties(writer); }
            if (_escortReplacements.Count != 0) { writer.Write(-44); WriteEscortReplacements(writer); }
            if (HasDroneHangarState) { writer.Write(-47); WriteDroneHangars(writer); }
            writer.Write(Tick); writer.Write(Width); writer.Write(Depth);
            writer.Write(TickRate); writer.Write(SpeedPerTick); writer.Write(NextEntityId); writer.Write(_random.State);
            writer.Write(_types.Length);
            foreach (var type in _types)
            {
                type.WriteState(writer);
            }
            writer.Write(_orderGroupSequence); writer.Write(Count);
            foreach (var entity in _entityHandles.AsSpan(0, Count).ToArray().OrderBy(e => e.Get<EntityIdentity>().Id.Value))
            {
                var entityIdentity = entity.Get<EntityIdentity>();
                ref var entityMotion = ref entity.Get<MotionState>();
                var position = entity.Get<SpatialState>().Position;
                writer.Write(entityIdentity.Id.Value); writer.Write(entityIdentity.Type); writer.Write(entity.Get<HealthState>().Current);
                if (entity.Has<SubmergenceState>())
                {
                    var dive = entity.Get<SubmergenceState>();
                    dive.Write(writer);
                    if (TypeOf(entity).Abilities.Any(ability => ability.Kind == AbilityKind.ActiveSonar)) writer.Write(dive.ActiveSonar);
                }
                writer.Write(RotationOf(entity));
                writer.Write(position.X); writer.Write(position.Y); writer.Write(position.Elevation);
                writer.Write(entityMotion.Target.X); writer.Write(entityMotion.Target.Y); writer.Write(entityMotion.Target.Elevation);
                writer.Write(entityMotion.Moving); writer.Write(GroundMovement.IsStranded(entity));
                writer.Write(entityMotion.MovementRemainder);
                if (_types[entityIdentity.Type].Locomotor.Drive.HasValue)
                {
                    writer.Write(entityMotion.DriveSpeed); writer.Write(entityMotion.DriveBackoff);
                    if (entityMotion.Maneuver.Active)
                    { writer.Write("DriveManeuver"); entityMotion.Maneuver.Write(writer); }
                }
                WritePresentation(writer, entity); OrderHash.Write(writer, entity); WriteWeapons(writer, entity);
                TransportSystem.WriteEntityState(_transport, writer, entity);
                ConstructionSystem.WriteFoundation(_construction, writer, entity);
                WriteSupply(writer, entity);
                WriteUpgrade(writer, entity);
                _unitTraits?.WriteState(writer, entityIdentity.Id, entityIdentity.Type);
                if (IsAircraft(entity)) entity.Get<FlightState>().Write(writer);
                if (_types[entityIdentity.Type].Veterancy != null) entity.Get<ExperienceState>().Write(writer);
                if (_types[entityIdentity.Type].Ammo is not null)
                {
                    entity.Get<AmmoState>().Write(writer);
                    var service = entity.Get<AmmoServiceState>();
                    writer.Write(service.ReloadWork); writer.Write(service.RequestedAt); writer.Write(service.Supplier.Value);
                }
                if (_navigation is not null) GroundMovement.WriteAgentState(writer, entity);
            }
            WriteProjectiles(writer);
            _production.WriteState(writer, ExistingStorage);
            WritePlayers(writer);
            ConstructionSystem.WriteProjects(_construction, writer);
            writer.Write(_baseGrid is not null); _baseGrid?.WriteState(writer);
            if (_navigation is null) writer.Write(false);
            else
            {
                _navigation.WriteState(writer);
                _groundMovement.WriteGroupSlots(writer);
                _groundMovement.WriteGroupState(writer, _navigation, _entityHandles.AsSpan(0, Count));
            }
        }
        return new(Tick, Count, Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length)))) { Outcome = Match?.Outcome, Statistics = Match?.Statistics };
    }

    protected override void ApplyCommand(WorldCommand command)
    {
        if ((_totals != null || command.Kind == CommandKind.Surrender) && !ApplyParticipation(command)) return;
        if (Systems(command.Entity)?.Autonomous == true || !CommandTargetVisible(command))
        {
            EmitEvent(new(Tick, WorldEventKind.CommandDenied, command.Entity, Owner: command.Issuer));
            return;
        }
        if (_restrictPlayerCommands && command.Issuer != 0 && !CanApplyPlayerCommand(command))
        {
            EmitEvent(new(Tick, WorldEventKind.CommandDenied, command.Entity, TargetEntity: command.TargetEntity, Owner: command.Issuer));
            return;
        }
        if (command.Kind == CommandKind.Custom) { ApplyCustomAction(command); return; }
        if (command.Kind == CommandKind.Transform)
        {
            if (!TryStartTransformation(command.Entity, command.Action!, command.TransformHere ? null : command.Position, command.QuarterTurns))
                RejectAction(command.Entity);
            return;
        }
        if (command.Kind is CommandKind.GrantCondition or CommandKind.RevokeCondition) { ApplyConditionCommand(command); return; }
        if (_orderCommands.TryApply(command)) return;
        if (command.Kind == CommandKind.ReloadDrone) { ApplyDroneReload(command); return; }
        if (command.Kind is CommandKind.LaunchDrones or CommandKind.RecallDrones) { ApplyDronePatrol(command); return; }
        if (command.Kind is CommandKind.UseAbility or CommandKind.SetAutoCast) { ApplyAbility(command); return; }
        if (command.Kind is CommandKind.EnqueueTask or CommandKind.CancelTasks or CommandKind.PlaceProduced or CommandKind.SetRally)
        {
            if (command.Kind == CommandKind.SetRally && command.TargetEntity != default)
            {
                if (!TryGetEntity(command.TargetEntity, out var target) || !IsOnMap(target))
                {
                    RejectAction(command.Entity);
                    return;
                }
                command = command with { Position = target.Get<SpatialState>().Position };
            }
            var recipients = Array.ConvertAll(_orders.Recipients(command), index => _entityHandles[index]);
            _production.Apply(command, recipients);
            return;
        }
        if (command.Kind is CommandKind.StartUpgrade or CommandKind.CancelUpgrade) { ApplyUpgrade(command); return; }
        if (command.Kind is CommandKind.PlanConstruction or CommandKind.BuildSite or CommandKind.CancelConstruction)
        {
            ConstructionSystem.Apply(_construction, this, command);
            return;
        }
        if (command.Kind is CommandKind.Enter or CommandKind.Pickup or CommandKind.Unload or CommandKind.UnloadAt)
        {
            TransportSystem.Apply(_transport, this, command);
            return;
        }
        if (command.Kind is CommandKind.BlockCell or CommandKind.UnblockCell)
        {
            SetBaseBlocked(_navigation!.Grid.CellAt(command.Position), command.Kind == CommandKind.BlockCell);
            return;
        }
        if (command.Kind == CommandKind.Spawn)
        {
            var type = _types[command.UnitType].WithRotation(command.QuarterTurns);
            bool footprint = type.Footprint is not null;
            bool terrain = footprint || StopAllowed(command.UnitType, command.Position);
            bool free = type.Flight is not null ? FlightPlacementAllowed(type, command.Position, command.Owner) : footprint || _motion is null || _motion.ClearPlacement(command.Position, out _, _types[command.UnitType].Body);
            bool stamp = PrepareFootprint(type, command.Position, out var footprintGrid);
            terrain &= stamp;
            if (!terrain || !free)
            {
                EmitEvent(new(Tick, !free ? WorldEventKind.CellOccupied : WorldEventKind.CellBlocked,
                    default, command.Position, command.UnitType));
                return;
            }
            if ((command.States & ~_types[command.UnitType].AllowedStateMask) != 0)
            { EmitEvent(new(Tick, WorldEventKind.InvalidPresentation, default, command.Position, command.UnitType)); return; }
            var id = Spawn(command.UnitType, command.Position, command.Owner, command.States, quarterTurns: command.QuarterTurns);
            if (footprintGrid is not null) CommitGrid(footprintGrid);
            EmitEvent(new(Tick, WorldEventKind.Spawned, id, command.Position, command.UnitType) { QuarterTurns = command.QuarterTurns });
            return;
        }
        if (command.Kind is CommandKind.MoveAll or CommandKind.Scatter)
        {
            ulong seed = command.Kind == CommandKind.Scatter ? _random.NextUInt64() : 0;
            for (int i = 0; i < Count; i++)
            {
                // Per-entity streams make this independent of packed storage and future task scheduling.
                var random = new DeterministicRandom(seed ^ _entityHandles[i].Get<EntityIdentity>().Id.Value);
                var target = command.Kind == CommandKind.Scatter
                    ? new WorldPosition(random.NextInt(command.Position.X), random.NextInt(command.Position.Y)) : command.Position;
                _orders.IssueOrder(i, new(UnitActionKind.Move, target), false);
            }
            return;
        }
        if (!_indices.TryGetValue(command.Entity, out int index))
        {
            EmitEvent(new(Tick, WorldEventKind.MissingEntity, command.Entity));
            return;
        }
        if (command.Kind is CommandKind.PlayAnimation or CommandKind.SetVisualStates or CommandKind.ToggleVisualState or CommandKind.Aim or CommandKind.ClearAim)
        {
            if (IsTransformationLocked(_entityHandles[index])) RejectAction(command.Entity);
            else ApplyPresentation(index, command);
            return;
        }
        if (command.Kind is CommandKind.Destroy or CommandKind.Remove)
        {
            DestroyIndex(index, wreck: command.Kind == CommandKind.Destroy);
            RebuildMotionIndex();
            return;
        }
        RejectAction(command.Entity);
    }

    private void RejectAction(EntityId id = default, uint issuer = 0) => EmitEvent(new(Tick, WorldEventKind.ActionUnavailable, id, Owner: issuer));

    private void DestroyIndex(int index, bool wreck = true, bool replacing = false, NavigationGrid? collapsedDeckSurface = null,
        DestructionHit? hit = null)
    {
        var actor = _entityHandles[index];
        var id = actor.Get<EntityIdentity>().Id;
        wreck &= !IsDockedDrone(id);
        RemoveEscortLinks(id, wreck);
        index = _indices[id];
        if (IsBridge(id))
        {
            CollapseBridge(id, actor);
            return;
        }
        if (IsTransitEndpoint(id) && !IsConstructing(actor))
        {
            CollapseTransit(id, actor);
            return;
        }
        if (_transitEndpoints.Remove(id.Value))
        {
            _transitOverrides.Remove(id); _closedTransit.Remove(id); _transitTopology++;
        }
        _journeys.Remove(id.Value);
        _reconCooldowns.Remove(id);
        RemoveAmmo(id);
        if (IsAircraft(actor))
        {
            var flight = actor.Get<FlightState>();
            if (flight.Delivery is { Time: <= 0 } delivery) _production.LoseDelivery(delivery, id);
            ReleaseAirAssignment(id, flight, true);
        }
        if (_airbases.Contains(id)) DetachAirbase(id);
        _aircraft.Remove(id); _flightOrder = null; _airbases.Remove(id);
        if (!replacing) CancelTransformation(id);
        wreck = _transport?.BeforeRemove(actor, wreck) ?? wreck;
        index = _indices[id];
        _production.BeforeRemove(_entityHandles[index]);
        _construction?.BeforeRemove(_entityHandles[index]);
        RemoveSupply(_entityHandles[index], actor.Get<EntityIdentity>());
        uint wreckStates = 0;
        if (wreck && !replacing)
        {
            var destroyed = _entityHandles[index];
            var type = TypeOf(destroyed);
            wreckStates = destroyed.Get<PresentationState>().VisualStates;
            ReadUpgrade(destroyed, type, ref wreckStates);
        }
        CancelUpgrade(actor, restoreNeutral: false);
        bool stamped = _footprints.Remove(id);
        if (!replacing)
        {
            var destroyed = _entityHandles[index];
            var spatial = destroyed.Get<SpatialState>();
            var support = wreck && _navigation is not null && IsOnMap(destroyed)
                ? collapsedDeckSurface ?? GroundGrid(spatial.Position) : null;
            int? landing = collapsedDeckSurface?.SurfaceElevationAt(spatial.Position);
            EmitEvent(new(Tick, wreck ? WorldEventKind.Destroyed : WorldEventKind.Removed, id, spatial.Position,
                destroyed.Get<EntityIdentity>().Type, Owner: destroyed.Get<OwnershipState>().Owner)
            {
                QuarterTurns = RotationOf(actor),
                Destruction = wreck ? new(spatial.Previous, destroyed.Get<PresentationState>().BodyFacing, Airborne(destroyed),
                    support?.TerrainAt(spatial.Position), UnderBridge(destroyed), ProjectSubmergence(destroyed).Depth,
                    landing < spatial.Position.Elevation ? landing : null)
                {
                    Hit = hit,
                    VisualStates = wreckStates,
                    WeaponFacing = destroyed.Get<CombatState>().Weapons is [var first, ..] ? first.Facing : destroyed.Get<PresentationState>().WeaponFacing
                } : null
            });
        }
        _economy.InvalidatePower();
        _conditionGrants?.RemoveEntity(id);
        if (!replacing) _sensors?.Grants.Remove(id);
        _fieldDeployment.Remove(id);
        if (_underpassNavigation is not null) _lowerRoutes.Remove(id);
        var drop = wreck && !replacing ? SupplyLoss(actor) : default;
        if (!replacing) _unitTraits?.Remove(id, wreck ? UnitRemoval.Destroyed : UnitRemoval.Removed, Tick);
        DeleteEntity(index);
        if (drop.Amount > 0) DropSupply(drop.Type, drop.Position, drop.Amount);
        _orderDirty = true;
        if (!replacing && stamped && _baseGrid is not null) CommitGrid(ComposeFootprints(_baseGrid));
    }

    private bool SetTarget(int index, WorldPosition position, bool requireMove = false, bool preservePursuitRoute = false,
        bool keepGroupSlot = false)
    {
        ref var entity = ref _entityHandles[index];
        ref var entitySpatial = ref entity.Get<SpatialState>();
        var entityIdentity = entity.Get<EntityIdentity>();
        if ((!_types[entityIdentity.Type].Movable || UpgradeImmobilizes(entity)) && position != entitySpatial.Position)
        { EmitEvent(new(Tick, WorldEventKind.InvalidOrder, entityIdentity.Id)); return false; }
        if (IsAircraft(entity))
        {
            var body = _types[entityIdentity.Type].Body;
            if (requireMove && Math.Clamp(position.X, body.HalfWidth, Width - body.HalfWidth) == entitySpatial.Position.X &&
                Math.Clamp(position.Y, body.HalfHeight, Depth - body.HalfHeight) == entitySpatial.Position.Y)
                return false;
            GroundMovement.SetAirTarget(entity, position, body, Width, Depth);
            return true;
        }
        NavigationMap? pursuitMap = null;
        WorldPosition? projectedFrom = null;
        if (_navigation is not null)
        {
            var planner = SelectRoutePlanner(entityIdentity.Type, entitySpatial.Position, position);
            if (preservePursuitRoute && planner == RoutePlanner(entity) && !_journeys.ContainsKey(entityIdentity.Id.Value))
                pursuitMap = planner;
            if (IsUnderpassCell(position) && OnLowerSurface(position) != (planner == _underpassNavigation))
            {
                EmitEvent(new(Tick, WorldEventKind.NoRoute, entityIdentity.Id, position, entityIdentity.Type));
                return false;
            }
            long started = MeasureNavigationTick ? Stopwatch.GetTimestamp() : 0;
            bool found = planner.ResolveDestination(entityIdentity.Type, _types[entityIdentity.Type].Locomotor,
                entitySpatial.Position, position, out var resolved, StepCancellation);
            if (started != 0)
            {
                NavigationDestinationTicks += Stopwatch.GetTimestamp() - started;
                NavigationDestinationQueries++;
            }
            if (!found || keepGroupSlot && (resolved.X != position.X || resolved.Y != position.Y))
            { EmitEvent(new(Tick, WorldEventKind.NoRoute, entityIdentity.Id, position, entityIdentity.Type)); return false; }
            if (resolved != position)
            {
                projectedFrom = position;
                EmitEvent(new(Tick, WorldEventKind.DestinationAdjusted, entityIdentity.Id, resolved, entityIdentity.Type));
            }
            position = resolved;
            if (_underpassNavigation is not null)
            {
                position = position with { Elevation = planner.Grid.SurfaceElevationAt(position) };
                if (requireMove && position == entitySpatial.Position) return false;
                if (planner == _underpassNavigation) _lowerRoutes.Add(entityIdentity.Id);
                else _lowerRoutes.Remove(entityIdentity.Id);
            }
        }
        else if (!StopAllowed(entityIdentity.Type, position))
        { EmitEvent(new(Tick, WorldEventKind.NoRoute, entityIdentity.Id, position, entityIdentity.Type)); return false; }
        var target = (_mechanics.SpatialMovement && _types[entityIdentity.Type].Locomotor.Drive is null) || _underpassNavigation is not null
            ? position : GroundPosition(position, entitySpatial.Position.Elevation);
        if (Horizons is { } field) target = field.Accessible(target);
        bool returning = target == entitySpatial.Position && Systems(entityIdentity.Id)?.Motor?.Moving == true;
        if (requireMove && target == entitySpatial.Position && !returning) return false;
        if (pursuitMap is not null && _groundMovement.TryRetargetPursuit(entity, target, pursuitMap, projectedFrom, StepCancellation)) return true;
        GroundMovement.SetTarget(entity, target, _navigation);
        if (returning) entity.Get<MotionState>().Moving = true;
        return true;
    }

    bool ICaptureWorld.TryGetEntity(EntityId id, out Entity entity) => TryGetEntity(id, out entity);
    UnitDefinition ICaptureWorld.TypeOf(Entity entity) => TypeOf(entity);
    bool ICaptureWorld.AreAllied(uint first, uint second) => AreAllied(first, second);
    bool ICaptureWorld.HasPassengers(Entity entity) => _transport?.HasPassengers(entity) == true;
    void ICaptureWorld.IssueOrder(EntityId actor, UnitOrder order, bool queued) => _orders.IssueOrder(_indices[actor], order, queued);
    void ICaptureWorld.SetMovementTarget(EntityId actor, WorldPosition position) => SetTarget(_indices[actor], position);
    void ICaptureWorld.Halt(EntityId actor) => Halt(_indices[actor]);
    bool ICaptureWorld.PrepareWork(Entity actor, WorldPosition target) => PrepareAirWork(actor, target);
    void ICaptureWorld.ChangeOwner(EntityId target, uint owner) => ChangeOwner(_indices[target], owner);

    private EntityId Spawn(int unitType, WorldPosition position, uint owner = 0, uint states = 0,
        EntityId id = default, int? initialHealth = null, Action<Frent.Entity>? initialize = null, int quarterTurns = 0,
        bool notifyTraits = true)
    {
        ValidateVisionOwner(owner);
        if (_types[unitType].Flight is not null) InitializeFlightTerrain();
        else if (_navigation?.Grid is { } grid && (grid.HasSlopedSurface || grid.HasCliffs))
            position = GroundPosition(position, position.Elevation);
        if (Horizons is { } field) position = field.Accessible(position);
        if (id.Value == 0) id = AllocateEntityId();
        Frent.Entity state;
        var type = _types[unitType].WithRotation(quarterTurns);
        if (type.Flight is not null && _combatIndex is null)
        { _combatIndex = new(Math.Max(1024, SpeedPerTick)); RebuildMotionIndex(); }
        var health = new HealthState(initialHealth ?? type.MaxHealth);
        var producer = ProductionSystem.CreateProducer(type);
        var orders = new OrderState { AutoBuild = type.Abilities.Any(a => a.Kind == AbilityKind.Build && a.AutoCast) };
        lock (StorageGate)
        {
            var storage = Storage;
            state = producer is null
                ? storage.Create(new EntityIdentity(id, unitType), type.Definition, new SpatialState(position), health, orders, new MotionState(position), new CombatState(type), new PresentationState(type.IdleAnimation, Tick, states), new OwnershipState(owner))
                : storage.Create(new EntityIdentity(id, unitType), type.Definition, new SpatialState(position), health, orders, new MotionState(position), new CombatState(type), new PresentationState(type.IdleAnimation, Tick, states), new OwnershipState(owner), producer);
            GroundMovement.InitializeActor(state, _navigation);
            if (quarterTurns != 0)
            {
                state.Add(new FootprintOrientation(quarterTurns));
                var facing = FacingDirection.FromQuarterTurns(quarterTurns);
                ref var presentation = ref state.Get<PresentationState>();
                presentation.BodyFacing = presentation.PreviousBodyFacing = facing;
                presentation.WeaponFacing = presentation.PreviousWeaponFacing = facing;
                foreach (ref var mount in state.Get<CombatState>().Weapons.AsSpan())
                    mount.Facing = mount.PreviousFacing = facing;
            }
            if (type.Veterancy != null) state.Add(new ExperienceState(type.Veterancy));
            InitializeAmmo(state, type, id);
            InitializeFlight(state, type, id);
            if (type.Abilities.FirstOrDefault(ability => ability.Kind == AbilityKind.Submerge) is { } dive)
                state.Add(new SubmergenceState(dive.DurationTicks));
            _transport?.Initialize(state, type);
            initialize?.Invoke(state);
            _economy.Initialize(state, type.Economy, owner, Tick);
            _capture?.Initialize(state, type);
            if (type.Supply is not null) InitializeSupply(state, id, type);
            if (type.Upgrades.Count > 0)
                state.Add(new UpgradeState { Completed = type.CanSwitchDrones ? type.UpgradeIndex(type.DefaultUpgrade!.Id) : -1 });
        }
        _economy.InvalidatePower();
        if (GroundContact(state)) (_motion ?? _combatIndex)?.Add(id, position, type.Body, type.Footprint?.HalfWidth ?? type.Body.HalfWidth, type.Footprint?.HalfHeight ?? type.Body.HalfHeight);
        if (_motion is not null && _combatIndex is not null || !GroundContact(state)) _combatIndex?.Add(id, position, type.Body, type.Footprint?.HalfWidth ?? type.Body.HalfWidth, type.Footprint?.HalfHeight ?? type.Body.HalfHeight);
        if (type.Footprint is not null) _footprints.Add(id);
        TrackEntity(state);
        if (EscortProfile(state) is { } escort)
        {
            _escorts.Add(id.Value, new(escort.Count));
            _escortsNeedDeployment |= owner != 0;
        }
        if (type.Transit is not null) { _transitEndpoints.Add(id.Value); _transitTopology++; }
        if (producer is not null) _production.InvalidateProducerOrder();
        for (int a = 0; a < type.Abilities.Count; a++) if (type.Abilities[a].Kind == AbilityKind.Weapon) _entityHandles[_indices[id]].Get<CombatState>().Weapons[AbilityMount(unitType, a)].AutoCast = type.Abilities[a].AutoCast;
        if (notifyTraits) _unitTraits?.Spawn(new(id, unitType, owner), Tick);
        _orderDirty = true;
        return id;
    }

    private void ValidateType(int type)
    {
        if ((uint)type >= (uint)_types.Length) throw new ArgumentOutOfRangeException(nameof(type));
    }

    internal static ulong SquareRoot(ulong value) => IntegerMath.SquareRoot(value);
}
