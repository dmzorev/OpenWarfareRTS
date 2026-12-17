using Frent;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Construction;

internal sealed partial class ConstructionSystem
{
    private const int MaximumPlayerProjects = 256;
    private const int ClearanceTimeout = 250;
    private readonly SortedDictionary<uint, SortedDictionary<uint, ConstructionProject>> _constructionProjects = new();
    private readonly List<ConstructionProject> _siteReservations = [];
    private readonly List<Entity> _siteOccupants = [];
    private readonly List<EntityId> _activeBuilders = [];
    private readonly List<EntityId> _idleBuilders = [];
    private readonly List<EntityId> _siteCandidates = [];
    private readonly List<(EntityId Id, UnitDefinition Type, WorldPosition Position, long Distance)> _nearbySites = [];
    private readonly List<(WorldPosition Position, BodyShape Body)> _evacuationGoals = [];
    private readonly IConstructionWorld _world;
    private readonly IConstructionMechanic _mechanic;
    private readonly ConstructionPaymentPolicy _payment;
    private readonly Action<Entity> _clearFoundation;
    private int _foundationCount;

    internal ConstructionSystem(IConstructionWorld world, IConstructionMechanic mechanic, ConstructionPaymentPolicy payment)
    {
        _world = world;
        _mechanic = mechanic;
        _payment = payment;
        _clearFoundation = ClearFoundation;
    }

    internal bool IsFoundation(Entity entity) => _mechanic.IsFoundation(entity);
    internal bool OwnsProject(uint owner, EntityId id) => _constructionProjects.TryGetValue(owner, out var projects) && projects.ContainsKey(id.Value);
    internal bool HasReservations => _siteReservations.Count != 0;
    internal void BeginOrders()
    {
        _activeBuilders.Clear();
        _idleBuilders.Clear();
    }

    internal void AddIdleBuilder(EntityId id)
    {
        if (_foundationCount > 0 || ProjectCount > 0) _idleBuilders.Add(id);
    }

    internal void BeforeRemove(Entity actor)
    {
        if (IsFoundation(actor)) _foundationCount--;
    }

    internal static void Apply(ConstructionSystem? system, IConstructionWorld world, WorldCommand command)
    {
        if (command.Kind == CommandKind.CancelConstruction)
        {
            if (system?.Cancel(command.Owner, command.TargetEntity) != true)
                world.Emit(new(world.Tick, WorldEventKind.ActionUnavailable, default, Owner: command.Issuer));
            return;
        }

        var recipients = world.Recipients(command);
        if (command.Kind == CommandKind.BuildSite)
        {
            foreach (var actor in recipients)
                world.IssueOrder(actor.Get<EntityIdentity>().Id, new(UnitActionKind.Build, default, command.TargetEntity), command.Queued);
            return;
        }

        if (system?.Plan(command, recipients) != true)
            world.Emit(new(world.Tick, WorldEventKind.ActionUnavailable, default, Owner: command.Issuer));
    }

    internal void CancelPlayer(uint player)
    {
        if (_constructionProjects.TryGetValue(player, out var projects))
            foreach (var project in projects.Values.ToArray()) RemoveProject(project, cancelled: true);
    }

    private bool Cancel(uint owner, EntityId target)
    {
        if (!_constructionProjects.TryGetValue(owner, out var projects) || !projects.TryGetValue(target.Value, out var project))
            return false;
        RemoveProject(project, cancelled: true);
        return true;
    }

    private bool Plan(WorldCommand command, IEnumerable<Entity> recipients)
    {
        ConstructionProject? plan = null;
        foreach (var actor in recipients)
        {
            var identity = actor.Get<EntityIdentity>();
            var type = _world.TypeOf(identity.Type);
            uint owner = actor.Get<OwnershipState>().Owner;
            if (owner == 0 || IsFoundation(actor) || command.Queued && !_world.CanQueueOrder(actor)) continue;
            if (!_world.TryGetRecipe(actor, command.Action, out int target, out var recipe)) continue;
            if (plan is null)
            {
                var position = _world.GroundPosition(command.Position);
                var targetType = _world.TypeOf(target).WithRotation(command.QuarterTurns);
                if (!_world.SiteTerrainAllows(targetType, position) || !StaticSiteClear(targetType.Footprint!, position) ||
                    !type.Movable && ObjectGeometry.Squared(actor.Get<SpatialState>().Position, position) > (long)type.ConstructionRange * type.ConstructionRange)
                    continue;

                if (!_constructionProjects.TryGetValue(owner, out var projects))
                    _constructionProjects.Add(owner, projects = new());
                var replaced = projects.Values.Where(p => ConstructionGeometry.Overlaps(targetType.Footprint!, position, ProjectType(p).Footprint!, p.Position)).ToArray();
                if (projects.Count - replaced.Length >= MaximumPlayerProjects) continue;
                int paid = _payment == ConstructionPaymentPolicy.Blueprint ? recipe.Cost : 0;
                long refunds = replaced.Sum(p => (long)p.Paid);
                if (!_world.CanAfford(owner, Math.Max(0, paid - refunds))) continue;
                var id = _world.ReserveEntityId();
                foreach (var old in replaced) RemoveProject(old, cancelled: true);
                if (paid > 0 && !_world.Spend(owner, paid)) throw new InvalidOperationException("Validated blueprint payment failed.");
                plan = new(id, owner, target, position, recipe, command.QuarterTurns) { Paid = paid };
                projects.Add(id.Value, plan);
            }
            if (owner == plan.Owner && target == plan.UnitType)
                _world.IssueOrder(identity.Id, new(UnitActionKind.Build, default, plan.Id), command.Queued);
        }
        return plan is not null;
    }

    internal bool CanBuild(Entity actor, EntityId id) => TryBuildTarget(actor, id, out _, out _);

    internal bool TryGetBuildSite(Entity actor, EntityId id, out WorldPosition position)
    {
        position = default;
        if (!TryBuildTarget(actor, id, out var project, out var foundation)) return false;
        position = project?.Position ?? foundation.Get<SpatialState>().Position;
        return true;
    }

    private bool StaticSiteClear(FootprintDefinition footprint, WorldPosition position)
    {
        _world.QuerySite(new(position.X - footprint.HalfWidth, position.Y - footprint.HalfHeight),
            new(position.X + footprint.HalfWidth, position.Y + footprint.HalfHeight), _siteCandidates);
        foreach (var id in _siteCandidates)
        {
            if (!_world.TryGetEntity(id, out var actor) || !_world.IsOnMap(actor)) continue;
            var type = TypeOf(actor);
            if (type.Movable) continue;
            var at = actor.Get<SpatialState>().Position;
            if (type.Footprint is { } existing ? ConstructionGeometry.Overlaps(footprint, position, existing, at) :
                ConstructionGeometry.Touches(footprint, position, at, at, type.Body)) return false;
        }
        return true;
    }

    private UnitDefinition TypeOf(Entity actor) => _world.TypeOf(actor);
    private UnitDefinition ProjectType(ConstructionProject project) => _world.TypeOf(project.UnitType).WithRotation(project.QuarterTurns);

    private bool TryBuildTarget(Entity actor, EntityId id, out ConstructionProject? project, out Entity foundation)
    {
        uint owner = actor.Get<OwnershipState>().Owner;
        foundation = default;
        project = null;
        var type = TypeOf(actor);
        if (owner == 0 || IsFoundation(actor) || type.ConstructionRange == 0) return false;
        if (_constructionProjects.TryGetValue(owner, out var projects) && projects.TryGetValue(id.Value, out project))
            return type.Movable || BuildInRange(actor, ProjectType(project), project.Position);
        if (!_world.TryGetEntity(id, out foundation)) return false;
        return IsFoundation(foundation) && foundation.Get<OwnershipState>().Owner == owner &&
            (type.Movable || BuildInRange(actor, TypeOf(foundation), foundation.Get<SpatialState>().Position));
    }

    private bool BuildInRange(Entity builder, UnitDefinition target, WorldPosition site, WorldPosition? from = null)
    {
        var type = TypeOf(builder);
        var position = from ?? builder.Get<SpatialState>().Position;
        long distance = type.Movable
            ? ObjectGeometry.DistanceSquared(type, position, target, site, out _, out _)
            : ObjectGeometry.Squared(position, site);
        return distance <= (long)type.ConstructionRange * type.ConstructionRange;
    }

    internal void UpdateOrder(Entity builder, UnitOrder order)
    {
        var identity = builder.Get<EntityIdentity>();
        ref var state = ref builder.Get<OrderState>();
        if (!TryBuildTarget(builder, order.Target, out var project, out var foundation))
        {
            state.HasOrder = false;
            state.OrderPhase = OrderPhase.Idle;
            _world.Halt(identity.Id);
            return;
        }
        _activeBuilders.Add(identity.Id);
        var target = project is null ? TypeOf(foundation) : ProjectType(project);
        var site = project?.Position ?? foundation.Get<SpatialState>().Position;
        var position = builder.Get<SpatialState>().Position;
        var type = TypeOf(builder);
        if (!_world.PrepareWork(builder, site)) { state.OrderPhase = OrderPhase.Approaching; return; }
        if (type.Flight is null && project is { ReservedAt: > 0 } && ConstructionGeometry.Touches(target.Footprint!, site, position, position, type.Body))
        {
            state.OrderPhase = OrderPhase.Waiting;
            return; // Preserve the movement assigned by evacuation.
        }
        if (BuildInRange(builder, target, site))
        {
            _world.Halt(identity.Id);
            state.OrderPhase = OrderPhase.Engaging;
            return;
        }
        if (type.Movable && !builder.Get<MotionState>().Moving && (state.OrderStarted == _world.Tick || (_world.Tick + order.Target.Value) % 8 == 0))
        {
            var footprint = target.Footprint!;
            foreach (var point in ConstructionGeometry.Approaches(footprint, site, position, type.Body, type.ConstructionRange, _world.Width, _world.Depth))
                if (BuildInRange(builder, target, site, point) && _world.CanApproach(builder, point) &&
                    _world.TrySetTarget(identity.Id, point) && builder.Get<MotionState>().Moving) break;
        }
        state.OrderPhase = builder.Get<MotionState>().Moving ? OrderPhase.Approaching : OrderPhase.Waiting;
    }

    internal void Advance()
    {
        // A clearing site releases its temporary reservation when nobody is actively starting it.
        for (int i = _siteReservations.Count - 1; i >= 0; i--)
        {
            var project = _siteReservations[i];
            if (project.LastAttempt >= _world.Tick - 1) continue;
            project.ReservedAt = 0;
            _siteReservations.RemoveAt(i);
        }
        foreach (var id in _activeBuilders)
        {
            if (!_world.TryGetEntity(id, out var actor)) continue;
            var orders = actor.Get<OrderState>();
            if (!orders.HasOrder || orders.ActiveOrder.Kind != UnitActionKind.Build || !_world.IsOnMap(actor) ||
                !TryBuildTarget(actor, orders.ActiveOrder.Target, out var project, out var foundation)) continue;

            var target = project is null ? TypeOf(foundation) : ProjectType(project);
            var position = project?.Position ?? foundation.Get<SpatialState>().Position;
            if (!BuildInRange(actor, target, position) || !_world.PrepareWork(actor, position)) continue;
            var conditions = _world.ReadConditions(actor);
            if (project is not null)
            {
                if (project.LastAttempt == _world.Tick) continue;
                project.LastAttempt = _world.Tick;
                if (!TryStartConstruction(project, out foundation)) continue;
            }
            if (TypeOf(actor).WorksAt(_world.Tick, id)) AdvanceConstruction(actor, foundation, conditions);
        }
        foreach (var id in _idleBuilders)
        {
            if (_foundationCount == 0 && ProjectCount == 0) break;
            if (!_world.TryGetEntity(id, out var actor) || !_world.IsOnMap(actor)) continue;
            var orders = actor.Get<OrderState>();
            uint owner = actor.Get<OwnershipState>().Owner;
            if (orders.HasOrder || orders.CombatTarget != default || actor.Get<MotionState>().Moving || owner == 0) continue;

            var type = TypeOf(actor);
            var position = actor.Get<SpatialState>().Position;
            int radius = type.ConstructionRange + Math.Max(type.Body.HalfWidth, type.Body.HalfHeight);
            _world.QuerySite(new(position.X - radius, position.Y - radius),
                new(position.X + radius, position.Y + radius), _siteCandidates);
            Entity foundation = default;
            uint bestId = uint.MaxValue;
            foreach (var candidate in _siteCandidates)
            {
                if (candidate.Value > bestId || !_world.TryGetEntity(candidate, out var site) || !IsFoundation(site) ||
                    site.Get<OwnershipState>().Owner != owner ||
                    !BuildInRange(actor, TypeOf(site), site.Get<SpatialState>().Position) ||
                    type.DroneEscort is { Role: DroneEscortRole.Engineering } escort &&
                    !_world.CanDelegateBuild(actor, site.Get<SpatialState>().Position, escort.Radius)) continue;
                foundation = site;
                bestId = candidate.Value;
            }
            if (foundation != default)
            {
                if (type.Flight is not null || type.DroneEscort?.Role == DroneEscortRole.Engineering)
                    _world.IssueOrder(id, new(UnitActionKind.Build, default, foundation.Get<EntityIdentity>().Id), queued: false);
                else if (type.WorksAt(_world.Tick, id)) AdvanceConstruction(actor, foundation, _world.ReadConditions(actor));
                continue;
            }
            if (!type.Movable || (_world.Tick + id.Value) % 8 != 0) continue;
            const int helpRange = 8 * WorldPosition.UnitsPerCell;
            _nearbySites.Clear();
            _world.QuerySite(new(position.X - helpRange, position.Y - helpRange),
                new(position.X + helpRange, position.Y + helpRange), _siteCandidates);
            foreach (var candidate in _siteCandidates)
                if (_world.TryGetEntity(candidate, out var site) && IsFoundation(site) && site.Get<OwnershipState>().Owner == owner)
                    AddSite(candidate, TypeOf(site), site.Get<SpatialState>().Position);
            if (_constructionProjects.TryGetValue(owner, out var projects))
                foreach (var project in projects.Values) AddSite(project.Id, ProjectType(project), project.Position);
            foreach (var site in _nearbySites.OrderBy(s => s.Distance).ThenBy(s => s.Id.Value))
            {
                if (type.DroneEscort is { Role: DroneEscortRole.Engineering } escort)
                {
                    if (!_world.CanDelegateBuild(actor, site.Position, escort.Radius)) continue;
                }
                else if (type.Flight is null && !BuildInRange(actor, site.Type, site.Position) && !ConstructionGeometry.Approaches(site.Type.Footprint!, site.Position,
                    position, type.Body, type.ConstructionRange, _world.Width, _world.Depth)
                    .Any(p => BuildInRange(actor, site.Type, site.Position, p) && _world.CanApproach(actor, p))) continue;
                _world.IssueOrder(id, new(UnitActionKind.Build, default, site.Id), queued: false);
                break;
            }
            void AddSite(EntityId target, UnitDefinition targetType, WorldPosition at)
            {
                long distance = ObjectGeometry.DistanceSquared(type, position, targetType, at, out _, out _);
                if (distance <= (long)helpRange * helpRange) _nearbySites.Add((target, targetType, at, distance));
            }
        }
    }

    private bool TryStartConstruction(ConstructionProject project, out Entity foundation)
    {
        foundation = default;
        var typeDefinition = ProjectType(project);
        var footprint = typeDefinition.Footprint!;
        if (!_world.SiteTerrainAllows(typeDefinition, project.Position) ||
            _siteReservations.Any(p => p != project && ConstructionGeometry.Overlaps(footprint, project.Position, ProjectType(p).Footprint!, p.Position)))
        {
            RemoveProject(project, cancelled: true);
            return false;
        }

        _siteOccupants.Clear();
        var center = project.Position;
        _world.QuerySite(new(center.X - footprint.HalfWidth, center.Y - footprint.HalfHeight),
            new(center.X + footprint.HalfWidth, center.Y + footprint.HalfHeight), _siteCandidates);
        foreach (var id in _siteCandidates)
        {
            if (!_world.TryGetEntity(id, out var actor) || !_world.IsOnMap(actor)) continue;
            var type = TypeOf(actor);
            var position = actor.Get<SpatialState>().Position;
            if (type.Flight is not null && position.Elevation > project.Position.Elevation + 512) continue;
            bool intersects = type.Footprint is { } existing
                ? ConstructionGeometry.Overlaps(footprint, center, existing, position)
                : ConstructionGeometry.Touches(footprint, center, position, position, type.Body);
            if (!intersects) continue;
            uint owner = actor.Get<OwnershipState>().Owner;
            if (!type.Movable || owner != 0 && owner != project.Owner)
            {
                RemoveProject(project, cancelled: true);
                return false;
            }
            _siteOccupants.Add(actor);
        }

        if (_siteOccupants.Count > 0)
        {
            if (project.ReservedAt == 0)
            {
                if (!_world.CanAfford(project.Owner, project.Recipe.Cost - project.Paid)) return false;
                project.ReservedAt = _world.Tick;
                _siteReservations.Add(project);
            }
            else if (_world.Tick - project.ReservedAt >= ClearanceTimeout)
            {
                RemoveProject(project, cancelled: true);
                return false;
            }
            if ((_world.Tick - project.ReservedAt) % 8 == 0)
            {
                _siteOccupants.Sort(static (a, b) => a.Get<EntityIdentity>().Id.Value.CompareTo(b.Get<EntityIdentity>().Id.Value));
                _evacuationGoals.Clear();
                foreach (var actor in _siteOccupants)
                    if (IsEvacuating(actor, project)) _evacuationGoals.Add((actor.Get<MotionState>().Target, TypeOf(actor).Body));
                foreach (var actor in _siteOccupants)
                    if (!IsEvacuating(actor, project)) Evacuate(actor, project);
            }
            return false;
        }
        if (!_world.CanAfford(project.Owner, project.Recipe.Cost - project.Paid))
        {
            project.ReservedAt = 0;
            _siteReservations.Remove(project);
            return false;
        }
        if (!_world.PrepareFootprint(typeDefinition, project.Position, out var grid))
        {
            RemoveProject(project, cancelled: true);
            return false;
        }
        if (!_world.Spend(project.Owner, project.Recipe.Cost - project.Paid))
        {
            if (project.ReservedAt > 0)
            {
                project.ReservedAt = 0;
                _siteReservations.Remove(project);
            }
            return false;
        }
        var start = _mechanic.PlanFoundation(typeDefinition, project.Recipe);
        if (start.Health < 1 || start.Health > typeDefinition.MaxHealth || start.RequiredWork < 1)
            throw new InvalidOperationException("Construction returned invalid foundation health or work.");
        foundation = _world.SpawnFoundation(project.Id, project.UnitType, project.Position, project.Owner, start.Health, project.QuarterTurns,
            entity =>
            {
                _mechanic.Initialize(entity, start, _world.Tick);
                if (!_mechanic.IsFoundation(entity)) throw new InvalidOperationException("Construction did not initialize the foundation.");
            });
        _foundationCount++;
        RemoveProject(project, cancelled: false);
        if (grid is not null) _world.CommitFootprint(grid);
        _world.Emit(new(_world.Tick, WorldEventKind.ConstructionStarted, project.Id, project.Position, project.UnitType, Owner: project.Owner));
        return true;
    }

    private void AdvanceConstruction(Entity builder, Entity actor, GameplayConditions conditions)
    {
        var type = TypeOf(actor);
        ref var health = ref actor.Get<HealthState>().Current;
        var step = _mechanic.Advance(new(actor, type, health, conditions, _world.Tick));
        if (step.Health < 1 || step.Health > type.MaxHealth)
            throw new InvalidOperationException("Construction returned invalid health.");
        health = step.Health;
        if (!step.Complete) return;
        _world.CompleteFoundation(actor, _clearFoundation);
        ExperienceState.CompleteWork(builder, AbilityKind.Build);
        _foundationCount--;
        var identity = actor.Get<EntityIdentity>();
        _world.Emit(new(_world.Tick, WorldEventKind.ConstructionCompleted, identity.Id, actor.Get<SpatialState>().Position, identity.Type, Owner: actor.Get<OwnershipState>().Owner));
    }

    private void ClearFoundation(Entity entity)
    {
        _mechanic.Complete(entity);
        if (_mechanic.IsFoundation(entity)) throw new InvalidOperationException("Construction did not clear the completed foundation.");
    }

    private void RemoveProject(ConstructionProject project, bool cancelled)
    {
        _constructionProjects[project.Owner].Remove(project.Id.Value);
        if (project.ReservedAt > 0) _siteReservations.Remove(project);
        if (cancelled)
        {
            _world.Refund(project.Owner, project.Paid);
            _world.ReleaseEntityId(project.Id);
            _world.Emit(new(_world.Tick, WorldEventKind.ConstructionCancelled, project.Id, project.Position, project.UnitType, Owner: project.Owner));
        }
    }

    private bool SiteTouches(ConstructionProject project, WorldPosition from, WorldPosition to, BodyShape body) =>
        ConstructionGeometry.Touches(ProjectType(project).Footprint!, project.Position, from, to, body);

    internal bool SiteMovementClear(WorldPosition from, WorldPosition to, BodyShape body)
    {
        foreach (var site in _siteReservations)
            if (SiteTouches(site, from, to, body) && !SiteTouches(site, from, from, body))
                return false;
        return true;
    }

    internal bool SiteStopClear(WorldPosition point, BodyShape body)
    {
        foreach (var site in _siteReservations)
            if (SiteTouches(site, point, point, body)) return false;
        return true;
    }

    private bool IsEvacuating(Entity actor, ConstructionProject project)
    {
        var motion = actor.Get<MotionState>();
        return motion.Moving && !GroundMovement.HasWaited(actor, 8) &&
            !SiteTouches(project, motion.Target, motion.Target, TypeOf(actor).Body);
    }

    private void Evacuate(Entity actor, ConstructionProject project)
    {
        var identity = actor.Get<EntityIdentity>();
        var type = _world.TypeOf(identity.Type);
        var position = actor.Get<SpatialState>().Position;
        var footprint = ProjectType(project).Footprint!;
        var orders = actor.Get<OrderState>();
        bool preserveOrder = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Build && orders.ActiveOrder.Target == project.Id;
        foreach (var point in ConstructionGeometry.Exits(footprint, project.Position, position, type.Body, _world.Width, _world.Depth))
        {
            if (_evacuationGoals.Any(goal => BodyGeometry.Overlap(point, point, type.Body, goal.Position, goal.Position, goal.Body)) ||
                !_world.TryEvacuate(identity.Id, point, preserveOrder)) continue;
            _evacuationGoals.Add((point, type.Body));
            return;
        }
    }

    internal ConstructionProgress Project(Entity entity, UnitDefinition type, ref uint visualStates)
    {
        if (!IsFoundation(entity)) return default;
        if (type.States.Contains("constructing")) visualStates |= type.StateMask("constructing");
        return _mechanic.GetProgress(entity);
    }

    internal static void WriteFoundation(ConstructionSystem? system, BinaryWriter writer, Entity entity)
    {
        bool constructing = system?.IsFoundation(entity) == true;
        writer.Write(constructing);
        if (constructing) system!._mechanic.WriteFoundationState(writer, entity);
    }

    internal void WriteState(BinaryWriter writer) => _mechanic.WriteState(writer);
    internal int ProjectCount => _constructionProjects.Values.Sum(projects => projects.Count);

    internal void CopyProjects(Span<ConstructionProjectPose> destination)
    {
        int at = 0;
        foreach (var projects in _constructionProjects.Values)
            foreach (var project in projects.Values)
                destination[at++] = new(project.Id, project.Owner, project.UnitType, project.Position, project.ReservedAt > 0)
                { UnpaidCost = project.Recipe.Cost - project.Paid, QuarterTurns = project.QuarterTurns };
    }

    internal static void WriteProjects(ConstructionSystem? system, BinaryWriter writer)
    {
        writer.Write(system?.ProjectCount ?? 0);
        if (system is null) return;
        foreach (var projects in system._constructionProjects.Values)
            foreach (var project in projects.Values)
            {
                writer.Write(project.Id.Value);
                writer.Write(project.Owner);
                writer.Write(project.UnitType);
                writer.Write(project.Position.X);
                writer.Write(project.Position.Y);
                writer.Write(project.Position.Elevation);
                project.Recipe.Write(writer);
                writer.Write(project.ReservedAt);
                writer.Write(project.LastAttempt);
                writer.Write(project.QuarterTurns);
                writer.Write(project.Paid);
            }
    }
}
