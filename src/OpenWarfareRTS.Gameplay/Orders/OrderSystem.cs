using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

internal interface IOrderActivation
{
    bool StartOrder(int index, UnitOrder order, bool resumed = false, WorldPosition[]? groupContinuation = null);
}

/// <summary>Single owner of activation, replacement, suspension and dispatch. No cached entity handles.</summary>
internal sealed class OrderSystem : IOrderActivation
{
    internal readonly IOrderActors Actors;
    internal readonly IOrderMovement Movement;
    internal readonly IOrderWeapons Weapons;
    internal readonly IOrderActivities Activities;
    internal readonly IOrderEscorts Escorts;
    internal readonly Capture.CaptureSystem? Capture;
    internal readonly Transport.TransportSystem? Transport;
    internal readonly Construction.ConstructionSystem? Construction;
    internal readonly OrderHandlers Handlers;
    internal readonly StanceSystem Stances;
    internal readonly ObservedOrders Observations;
    internal readonly OrderCombat Combat;
    internal readonly OrderRoutes Routes;
    internal readonly PatrolSystem Patrol;
    internal readonly AnchorSystem Anchors;
    internal readonly TargetSystem Targets;
    internal readonly UpgradeSupportSystem Upgrades;

    internal OrderSystem(IOrderActors actors, IOrderMovement movement, IOrderWeapons weapons,
        IOrderActivities activities, IOrderEscorts escorts, OrderHandlers handlers, CombatStances stances,
        Capture.CaptureSystem? capture = null, Transport.TransportSystem? transport = null,
        Construction.ConstructionSystem? construction = null)
    {
        Actors = actors;
        Observations = new(this);
        Movement = movement;
        Weapons = weapons;
        Activities = activities;
        Escorts = escorts;
        Handlers = handlers;
        Capture = capture;
        Transport = transport;
        Construction = construction;
        Stances = new(actors, weapons, stances);
        Combat = new(actors, movement, weapons, activities, escorts, Stances);
        Routes = new(actors, movement, escorts);
        Patrol = new(actors, movement, weapons, Stances, Combat, this);
        Anchors = new(actors, movement, weapons, activities, escorts, Stances, Combat, this, construction);
        Targets = new(actors, movement, weapons, activities, Combat, this);
        Upgrades = new(actors, movement, activities);
    }

    internal const int MaximumQueuedOrders = 32;

    internal int[] Recipients(WorldCommand command)
    {
        bool escortCommand = command.Kind is CommandKind.Move or CommandKind.MoveGroup or CommandKind.MoveSelected or
            CommandKind.AttackTarget or CommandKind.AttackMove or CommandKind.Defend or CommandKind.Follow or CommandKind.Patrol or
            CommandKind.SetStance or CommandKind.Stop or CommandKind.HoldPosition or CommandKind.Land or CommandKind.ReturnToBase;
        if (command.Recipients is null)
        {
            if (command.Entity.Value == 0 && command.Kind == CommandKind.MoveGroup)
                return Enumerable.Range(0, Actors.Count).Where(i => CanReceiveOrders(Actors[i], escortCommand)).OrderBy(i => Actors[i].Get<EntityIdentity>().Id.Value).ToArray();
            if (Actors.TryIndex(command.Entity, out int index)) return CanReceiveOrders(Actors[index], escortCommand) ? [index] : [];
            Actors.Emit(new(Actors.Tick, WorldEventKind.MissingEntity, command.Entity)); return [];
        }
        var indices = new List<int>(command.Recipients.Count);
        foreach (var id in command.Recipients.Ids)
            if (Actors.TryIndex(id, out int index)) { if (CanReceiveOrders(Actors[index], escortCommand)) indices.Add(index); }
            else Actors.Emit(new(Actors.Tick, WorldEventKind.MissingEntity, id));
        return indices.ToArray();
    }

    private bool CanReceiveOrders(Frent.Entity actor, bool escortCommand)
    {
        var id = actor.Get<EntityIdentity>().Id;
        return Actors.IsOnMap(actor) && (!actor.Has<FlightState>() || actor.Get<FlightState>().Delivery == null) &&
            Actors.TypeOf(actor).TerrainSeeker is null && (!Escorts.IsDrone(id) || escortCommand);
    }

    internal void IssueOrder(int index, UnitOrder order, bool queued)
    {
        var entity = Actors[index];
        bool escortCommand = order.Kind is UnitActionKind.Move or UnitActionKind.Attack or UnitActionKind.Stop or
            UnitActionKind.HoldPosition or UnitActionKind.Land or UnitActionKind.ReturnToBase || OrderTraits.IsEscortRoute(order.Kind);
        if (!CanReceiveOrders(entity, escortCommand)) return;
        var id = entity.Get<EntityIdentity>().Id;
        if (!Escorts.EscortOrderAllowed(index, order))
        {
            Actors.Emit(new(Actors.Tick, WorldEventKind.ActionUnavailable, id));
            return;
        }
        if (!Observations.Resolve(index, ref order)) return;
        if (Activities.IsTransformationLocked(entity))
        {
            Actors.Emit(new(Actors.Tick, WorldEventKind.ActionUnavailable, id));
            return;
        }

        ref var orders = ref entity.Get<OrderState>();
        if (order.Kind == UnitActionKind.Patrol)
        {
            if (!Actors.TypeOf(entity).Movable || Activities.UpgradeImmobilizes(entity))
            {
                Actors.Emit(new(Actors.Tick, WorldEventKind.InvalidOrder, id));
                return;
            }
            if (queued && Patrol.AppendPatrolPoint(entity, order.Position)) return;
            order = order with { PatrolRoute = [order.Position] };
        }
        if (queued && (orders.HasOrder || orders.PendingOrders is { Count: > 0 }))
        {
            orders.PendingOrders ??= new();
            if (orders.PendingOrders.Count == MaximumQueuedOrders) Actors.Emit(new(Actors.Tick, WorldEventKind.QueueFull, id));
            else orders.PendingOrders.Enqueue(order);
            return;
        }
        if (StartOrder(index, order) && !queued) orders.PendingOrders?.Clear();
    }

    // A validated work assignment replaces the route, but leaves the order slot free for automatic work.
    internal void ReplaceWithAutomaticWork(int index)
    {
        var actor = Actors[index];
        Movement.CancelJourney(actor.Get<EntityIdentity>().Id);
        Activities.InterruptWork(actor);
        GroundMovement.Halt(actor);
        GroundMovement.AssignCohort(actor, false, 0);
        Combat.ClearAutomaticAim(index);
        ref var orders = ref actor.Get<OrderState>();
        orders.ActiveOrder = default;
        orders.HasOrder = false;
        orders.SuspendedOrder = null;
        orders.PendingOrders?.Clear();
        orders.CombatTarget = default;
        orders.DefenseOrigin = orders.LastAnchor = null;
        orders.ProtectedAttackers = null;
        orders.OrderStarted = Actors.Tick;
        orders.OrderPhase = OrderPhase.Idle;
    }

    public bool StartOrder(int index, UnitOrder order, bool resumed = false, WorldPosition[]? groupContinuation = null)
    {
        var entity = Actors[index];
        if (!Observations.Resolve(index, ref order) || !Escorts.EscortOrderAllowed(index, order)) return false;
        if (Activities.UpgradeImmobilizes(entity) && order.Kind is not (UnitActionKind.UnloadAt or UnitActionKind.Stop)) return false;
        bool waiting = false;
        var execution = new OrderExecution(this, index, ref order, ref waiting, resumed, groupContinuation);
        if (Activities.IsConstructing(entity)) return execution.Reject();
        if (Observations.ApproachingContact(index, order)) execution.Halt();
        else if (!Handlers[order.Kind].Start(execution)) return false;

        ref var orders = ref entity.Get<OrderState>();
        // Landing and returning already own the aircraft's route and work state.
        bool flightOrder = order.Kind is UnitActionKind.Land or UnitActionKind.ReturnToBase;
        if (!flightOrder)
        {
            if (order.Kind is not (UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol))
                Movement.CancelJourney(execution.Id);
            Activities.InterruptWork(entity);
            if (orders.CombatTarget != default || order.Kind is UnitActionKind.Stop or UnitActionKind.HoldPosition)
            {
                ref var view = ref entity.Get<PresentationState>();
                view.HasAim = false;
                view.AimEntity = default;
            }
        }
        Weapons.CancelWindups(index);
        if (!flightOrder) Capture?.Reset(entity);
        orders.Activate(order, Actors.Tick, execution.Moving, waiting);
        return true;
    }

    // Movement may have arrived, paused for combat or yielded to a bridge/transport route.
    // Use the live components already resolved by the tick loop.
    internal bool Prepare(int i, EntityId id, Entity entity, ref OrderState orders, ref MotionState motion, out bool interrupted)
    {
        bool global = orders.HasOrder && orders.ActiveOrder.GlobalRoute;
        interrupted = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.AttackMove &&
            orders.OrderPhase is OrderPhase.Approaching or OrderPhase.Engaging or OrderPhase.Withdrawing;
        if (!global && !motion.Moving && orders.CombatTarget == default)
        {
            if (Movement.HasJourney(id)) return false;
            if (orders.HasOrder && orders.OrderPhase == OrderPhase.Waiting &&
                orders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.AttackMove && Movement.HasBridges) return false;
        }
        if (orders.PendingOrders is { Count: > 0 } && Movement.AdvanceQueuedGroupMove(i, entity, ref orders)) return false;
        if (orders.HasOrder && !interrupted && !motion.Moving && (!global || orders.OrderPhase != OrderPhase.Waiting) &&
            orders.CombatTarget == default && orders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Stop)
            orders.HasOrder = false;
        if (!orders.HasOrder) Resume(i, id, ref orders, ref motion);
        return true;
    }

    private void Resume(int i, EntityId id, ref OrderState entityOrders, ref MotionState entityMotion)
    {
        if (entityOrders.SuspendedOrder is { } suspended)
        {
            entityOrders.SuspendedOrder = null;
            if (suspended.Kind != UnitActionKind.Defend || entityOrders.PendingOrders is not { Count: > 0 })
                StartOrder(i, suspended, resumed: true);
            else
            {
                while (!entityOrders.HasOrder && entityOrders.PendingOrders.Count > 0)
                    StartOrder(i, entityOrders.PendingOrders.Dequeue());
                if (!entityOrders.HasOrder) StartOrder(i, suspended, resumed: true);
            }
        }
        while (!entityOrders.HasOrder && entityOrders.PendingOrders is { Count: > 0 }) StartOrder(i, entityOrders.PendingOrders.Dequeue());
        if (!entityOrders.HasOrder && entityOrders.CombatTarget.Value == 0)
        {
            entityOrders.OrderPhase = OrderPhase.Idle;
            if (entityOrders.AutoBuild && !entityMotion.Moving && Stances[entityOrders.Stance].Automatic)
                Construction!.AddIdleBuilder(id);
        }
    }

    internal void Advance(int index, ref OrderState orders, UnitDefinition type, bool interrupted)
    {
        if (orders.HasOrder) AdvanceOrder(index, ref orders.ActiveOrder, interrupted);
        else if (type.Weapons.Count != 0 || Transport?.HasStoredActors == true)
            Combat.AdvanceCombatOrder(index, interrupted);
    }

    internal void AdvanceOrder(int index, ref UnitOrder order, bool interruptedAttackMove = false,
        bool escortRoute = false, WeaponDefinition? escortWeapon = null)
    {
        if (Observations.ApproachingContact(index, order))
        {
            Observations.Approach(index, order.Position);
            return;
        }
        bool waiting = false;
        var execution = new OrderExecution(this, index, ref order, ref waiting, interrupted: interruptedAttackMove,
            escortRoute: escortRoute, escortWeapon: escortWeapon);
        Handlers[order.Kind].Advance(execution);
    }

    internal void ApplyStance(WorldCommand command)
    {
        var next = (UnitStance)command.Amount;
        foreach (int index in Recipients(command))
        {
            var entity = Actors[index];
            if (!CombatStances.Supports(Actors.TypeOf(entity)) ||
                !Escorts.EscortOrderAllowed(index, new(UnitActionKind.HoldPosition, default))) continue;
            ref var orders = ref entity.Get<OrderState>();
            var previous = orders.Stance;
            if (previous == next) continue;
            orders.Stance = next;
            if (Escorts.Busy(entity.Get<EntityIdentity>().Id)) continue;

            bool waiting = false;
            var actor = new OrderExecution(this, index, ref orders.ActiveOrder, ref waiting);
            if (orders.SuspendedOrder is { Kind: UnitActionKind.AttackMove or UnitActionKind.Patrol } route)
                StartOrder(index, route, resumed: true);
            else if (orders.HasOrder) Handlers.NotifyStanceChanged(actor, previous);
            else StanceSystem.ChangeIdle(ref orders, actor);
        }
    }
}
