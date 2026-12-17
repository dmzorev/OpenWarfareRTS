using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Orders;

/// <summary>One synchronous activation or tick. No ECS handles or writable component references escape to games.</summary>
public readonly ref struct OrderExecution
{
    internal readonly OrderSystem Systems;
    internal readonly int Index;
    private readonly ref UnitOrder _order;
    private readonly ref bool _waiting;
    private readonly bool _resumed, _interrupted;
    private readonly WorldPosition[]? _continuation;
    public bool EscortRoute { get; }
    internal WeaponDefinition? EscortWeapon { get; }

    internal OrderExecution(OrderSystem systems, int index, ref UnitOrder order, ref bool waiting,
        bool resumed = false, WorldPosition[]? continuation = null, bool interrupted = false,
        bool escortRoute = false, WeaponDefinition? escortWeapon = null)
    {
        Systems = systems;
        Index = index;
        _order = ref order;
        _waiting = ref waiting;
        _resumed = resumed;
        _continuation = continuation;
        _interrupted = interrupted;
        EscortRoute = escortRoute;
        EscortWeapon = escortWeapon;
    }

    internal Entity Entity => Systems.Actors[Index];
    public EntityId Id => Entity.Get<EntityIdentity>().Id;
    public uint Owner => Entity.Get<OwnershipState>().Owner;
    public UnitDefinition Type => Systems.Actors.TypeOf(Entity);
    public WorldPosition Position => Entity.Get<SpatialState>().Position;
    public bool Moving => Entity.Get<MotionState>().Moving;
    public long Tick => Systems.Actors.Tick;
    /// <summary>Start tick of the active order, available during Advance.</summary>
    public long StartedTick => Entity.Get<OrderState>().OrderStarted;
    public UnitOrder Order => _order;
    public UnitStance Stance => Entity.Get<OrderState>().Stance;
    public StancePolicy Policy => Systems.Stances[Stance];
    public StancePolicy PolicyFor(UnitStance stance) => Systems.Stances[stance];
    public EntityId CombatTarget => Entity.Get<OrderState>().CombatTarget;
    public WorldPosition? DefenseOrigin => Entity.Get<OrderState>().DefenseOrigin;
    public void ClearAim() => Systems.Combat.ClearAutomaticAim(Index);
    public OrderPhase Phase => Entity.Get<OrderState>().OrderPhase;
    public void SetPhase(OrderPhase phase) => Entity.Get<OrderState>().OrderPhase = phase;
    public bool TryMove(WorldPosition destination) => Systems.Movement.SetTarget(Index, destination);
    public bool Halt() { GroundMovement.Halt(Entity); return true; }
    public void Emit<T>(SimulationEvent<T> channel, T payload) where T : unmanaged =>
        Systems.Actors.EmitCustom(channel, Id, payload);
    public bool Reject()
    {
        Systems.Actors.Emit(new(Tick, WorldEventKind.InvalidOrder, Id));
        return false;
    }

    public bool TryGetTarget(out UnitDefinition? type, out WorldPosition position, out uint owner)
    {
        if (Systems.Actors.TryGetEntity(Order.Target, out var target) && Systems.Actors.IsOnMap(target) &&
            Systems.Actors.IsVisible(Owner, Order.Target))
        {
            type = Systems.Actors.TypeOf(target);
            position = target.Get<SpatialState>().Position;
            owner = target.Get<OwnershipState>().Owner;
            return true;
        }
        type = null;
        position = default;
        owner = 0;
        return false;
    }

    public bool TargetHasEquipment(string equipment) =>
        TryGetTarget(out _, out _, out _) && Systems.Actors.HasEquipment(Order.Target, equipment);

    public void Complete()
    {
        ref var orders = ref Entity.Get<OrderState>();
        orders.HasOrder = false;
        orders.CombatTarget = default;
        orders.OrderPhase = OrderPhase.Idle;
        ClearAim();
    }

    internal ref OrderState State => ref Entity.Get<OrderState>();
    internal bool Interrupted => _interrupted;
    internal void RememberPosition(WorldPosition point) => _order = Order with { Position = point };

    internal bool DelegateUpgrade()
    {
        _order = Order with { Kind = UnitActionKind.UpgradeSupport };
        return Systems.Handlers[_order.Kind].Start(this);
    }

    internal bool StartRoute() => Systems.Routes.StartRoute(Index, ref _order, _continuation, out _waiting);
    internal bool StartPatrol()
    {
        if (_resumed) return Systems.Patrol.SetPatrolLeg(Index, ref _order, Order.PatrolPoint, out _waiting);
        _order = Order with { PatrolRoute = [Position, .. Order.PatrolRoute!] };
        if (Systems.Patrol.SetPatrolLeg(Index, ref _order, 1, out _waiting)) return true;
        Systems.Actors.Emit(new(Tick, WorldEventKind.InvalidOrder, Id, Order.Position));
        return false;
    }

    internal bool CheckBoarding(EntityId target)
    {
        if (!Systems.Actors.TryGetEntity(target, out var carrier) || !carrier.Has<FlightState>()) return true;
        uint revision = carrier.Get<FlightState>().BoardingRevision;
        if (_resumed && Order.BoardingRevision != revision) return false;
        _order = Order with { BoardingRevision = revision };
        return true;
    }
}
