namespace OpenWarfareRTS.Core.Orders;

/// <summary>Stateless per-order behavior. Keep per-actor state in the simulation. Reject before changing motion.</summary>
public abstract class OrderHandler
{
    /// <summary>Wrap stock behavior without recursively calling the replacement registered in this world.</summary>
    public static OrderHandler BuiltIn(UnitActionKind kind) => OrderHandlers.Standard[kind];

    // Commands without an entity (including immediate commands) use the point overload.
    public virtual bool StartAt(in OrderExecution actor, WorldPosition point) => actor.Reject();
    public virtual bool StartOn(in OrderExecution actor, EntityId target) => actor.Reject();
    public abstract void Advance(in OrderExecution actor);
    /// <summary>Called after a stance change while this order is active. The new policy is already visible.</summary>
    public virtual void OnStanceChanged(in OrderExecution actor, UnitStance previous) { }
    public virtual void WriteConfiguration(BinaryWriter writer) { }

    internal bool Start(in OrderExecution actor) => actor.Order.Target == default
        ? StartAt(actor, actor.Order.Position) : StartOn(actor, actor.Order.Target);
}

/// <summary>Compile once per world. Dispatch never enumerates registrations on a tick.</summary>
internal sealed class OrderHandlers
{
    internal static OrderHandlers Standard { get; } = new(new Dictionary<UnitActionKind, GameplayRegistration<OrderHandler>>());
    private readonly OrderHandler?[] _handlers = new OrderHandler?[Enum.GetValues<UnitActionKind>().Length];
    private readonly KeyValuePair<UnitActionKind, GameplayRegistration<OrderHandler>>[] _overrides;
    public OrderHandler this[UnitActionKind kind] => _handlers[(int)kind] ??
        throw new InvalidOperationException($"{kind} is not a persistent order.");

    public OrderHandlers(IReadOnlyDictionary<UnitActionKind, GameplayRegistration<OrderHandler>> replacements, CustomOrderHandler? custom = null)
    {
        _handlers[(int)UnitActionKind.Move] = new MoveOrder();
        _handlers[(int)UnitActionKind.AttackMove] = new AttackMoveOrder();
        _handlers[(int)UnitActionKind.Patrol] = new PatrolOrder();
        _handlers[(int)UnitActionKind.Stop] = new StopOrder();
        _handlers[(int)UnitActionKind.HoldPosition] = new HoldOrder();
        _handlers[(int)UnitActionKind.Attack] = new AttackOrder();
        _handlers[(int)UnitActionKind.Repair] = new RepairOrder();
        _handlers[(int)UnitActionKind.AttackContact] = new ContactOrder();
        _handlers[(int)UnitActionKind.ForceFire] = new ForceFireOrder();
        _handlers[(int)UnitActionKind.Defend] = new DefendOrder();
        _handlers[(int)UnitActionKind.Follow] = new FollowOrder();
        _handlers[(int)UnitActionKind.Ability] = new AbilityOrder();
        _handlers[(int)UnitActionKind.Capture] = new CaptureOrder();
        _handlers[(int)UnitActionKind.Build] = new BuildOrder();
        _handlers[(int)UnitActionKind.UpgradeSupport] = new UpgradeSupportOrder();
        _handlers[(int)UnitActionKind.Pickup] = new PickupOrder();
        _handlers[(int)UnitActionKind.Enter] = new EnterOrder();
        _handlers[(int)UnitActionKind.UnloadAt] = new UnloadOrder();
        _handlers[(int)UnitActionKind.Land] = new LandOrder();
        _handlers[(int)UnitActionKind.ReturnToBase] = new ReturnOrder();
        _overrides = replacements.OrderBy(pair => pair.Key).ToArray();
        foreach (var (kind, registration) in _overrides)
        {
            if (!Enum.IsDefined(kind) || _handlers[(int)kind] is null)
                throw new ArgumentException($"Cannot replace a non-order command: {kind}.", nameof(replacements));
            _handlers[(int)kind] = registration.Create();
        }
        _handlers[(int)UnitActionKind.Custom] = custom;
    }

    // External activities (such as transformation) can occupy the order slot without a handler.
    internal void NotifyStanceChanged(in OrderExecution actor, UnitStance previous) =>
        _handlers[(int)actor.Order.Kind]?.OnStanceChanged(actor, previous);

    public void WriteConfiguration(BinaryWriter writer)
    {
        foreach (var (kind, registration) in _overrides)
        {
            writer.Write(45);
            writer.Write((int)kind);
            registration.WriteIdentity(writer);
            this[kind].WriteConfiguration(writer);
        }
    }
}
