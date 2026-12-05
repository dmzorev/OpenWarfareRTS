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
}

internal readonly record struct AttackerMemory(long LastHit, long LastContact);
