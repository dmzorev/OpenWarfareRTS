namespace OpenWarfareRTS.Core.Orders;

internal struct OrderState
{
    public UnitOrder ActiveOrder;
    public UnitOrder? SuspendedOrder;
    public bool HasOrder, AutoBuild;
    public OrderPhase OrderPhase;
    public Queue<UnitOrder>? PendingOrders;
    public EntityId CombatTarget;
    public long OrderStarted;
    public UnitStance Stance;
    public WorldPosition? DefenseOrigin;
    public WorldPosition? LastAnchor;
    public Dictionary<EntityId, AttackerMemory>? Attackers;
    public Dictionary<EntityId, AttackerMemory>? ProtectedAttackers;

    // Commit only after the handler has accepted the target. Queued work belongs to the caller.
    internal void Activate(UnitOrder order, long tick, bool moving, bool waiting)
    {
        SuspendedOrder = null;
        ActiveOrder = order;
        OrderStarted = tick;
        HasOrder = order.Kind != UnitActionKind.Stop || moving;
        DefenseOrigin = null;
        LastAnchor = order.Kind is (UnitActionKind.Defend or UnitActionKind.Follow) && order.Target == default
            ? order.Position : null;
        ProtectedAttackers = null;
        CombatTarget = order.Kind == UnitActionKind.ForceFire ? order.Target : default;
        OrderPhase = order.Kind switch
        {
            UnitActionKind.Land or UnitActionKind.ReturnToBase => OrderPhase.Approaching,
            _ when waiting => OrderPhase.Waiting,
            UnitActionKind.HoldPosition => OrderPhase.Holding,
            _ => moving ? OrderPhase.Moving : OrderPhase.Idle
        };
    }
}

internal readonly record struct AttackerMemory(long LastHit, long LastContact);
