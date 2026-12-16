using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Godot;

/// <summary>One synchronous update, including selection changes while paused. Borrow all spans and the lease.</summary>
public readonly ref struct WidgetFrame
{
    public FrameExchange.FrameLease Frame { get; }
    public ReadOnlySpan<EntityId> Selection { get; }
    public EntityId Primary { get; }
    public ReadOnlySpan<WorldEvent> Events { get; }
    public double Delta { get; }

    internal WidgetFrame(FrameExchange.FrameLease frame, ReadOnlySpan<EntityId> selection, EntityId primary,
        ReadOnlySpan<WorldEvent> events, double delta)
    {
        Frame = frame;
        Selection = selection;
        Primary = primary;
        Events = events;
        Delta = delta;
    }
}

/// <summary>Data copied at emission. Progress starts at zero and advances in presentation time.</summary>
public readonly record struct EffectFrame<T>(WorldEvent Event, T Value, float Progress) where T : unmanaged;

internal sealed record GodotWidget(string Id, int Order, string? Slot, Func<Control> Create, Action<Control, WidgetFrame> Update)
    : WidgetBinding(Id, Order);

internal sealed record GodotEffect(string Id, double Duration, int Capacity, Func<Node> Create,
    Action<Node, WorldEvent, float> Update) : EffectBinding(Id);

public static class PresentationExtensions
{
    /// <summary>Create one control per presentation. The host supplies its parent and owns its lifetime.</summary>
    public static void AddWidget<TControl>(this GameRegistration game, string id, Func<TControl> create,
        Action<TControl, WidgetFrame> update, int order = 0, string? slot = null) where TControl : Control
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(update);
        if (slot != null) ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        game.AddWidget(new GodotWidget(id, order, slot, create, (control, frame) => update((TControl)control, frame)));
    }

    /// <summary>Bind a reusable Godot node to a typed event. Set all visual state on each update.</summary>
    public static void AddEffect<T, TNode>(this GameRegistration game, string id, SimulationEvent<T> channel,
        Func<TNode> create, Action<TNode, EffectFrame<T>> update, double duration, int capacity = 32)
        where T : unmanaged where TNode : Node
    {
        ArgumentNullException.ThrowIfNull(update);
        game.AddEffect(channel, Effect(id, create, (node, e, progress) =>
        {
            if (!e.TryGet(channel, out var value)) throw new InvalidOperationException($"Wrong payload for '{id}'.");
            update(node, new(e, value, progress));
        }, duration, capacity));
    }

    /// <summary>Bind a reusable Godot node to a built-in event.</summary>
    public static void AddEffect<TNode>(this GameRegistration game, string id, WorldEventKind kind,
        Func<TNode> create, Action<TNode, WorldEvent, float> update, double duration, int capacity = 32)
        where TNode : Node => game.AddEffect(kind, Effect(id, create, update, duration, capacity));

    private static GodotEffect Effect<TNode>(string id, Func<TNode> create, Action<TNode, WorldEvent, float> update,
        double duration, int capacity) where TNode : Node
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(update);
        if (!double.IsFinite(duration) || duration <= 0) throw new ArgumentOutOfRangeException(nameof(duration));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        return new(id, duration, capacity, create, (node, e, progress) => update((TNode)node, e, progress));
    }
}
