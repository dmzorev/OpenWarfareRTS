using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Game;

/// <summary>Local host definitions. Store factories here, never a live scene or per-match state.</summary>
public abstract record WidgetBinding(string Id, int Order = 0);
public abstract record EffectBinding(string Id);
public sealed record EffectTrigger(WorldEventKind Kind, string? CustomId, EffectBinding Binding);

public sealed partial class GameRegistration
{
    public void AddWidget(WidgetBinding widget) => Owner.Presentation.Add(widget);

    public void AddEffect<T>(SimulationEvent<T> channel, EffectBinding effect) where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (!MatchRule.ValidId(channel.Id)) throw new ArgumentException("Invalid event ID.", nameof(channel));
        Owner.Presentation.Add(new(WorldEventKind.Custom, channel.Id, effect), typeof(T));
    }

    public void AddEffect(WorldEventKind kind, EffectBinding effect)
    {
        if (!Enum.IsDefined(kind) || kind == WorldEventKind.Custom)
            throw new ArgumentException("Use a typed channel for custom events.", nameof(kind));
        Owner.Presentation.Add(new(kind, null, effect), null);
    }
}

public sealed class MatchPresentation
{
    public IReadOnlyList<WidgetBinding> Widgets { get; }
    public IReadOnlyList<EffectTrigger> Effects { get; }

    internal MatchPresentation(IEnumerable<WidgetBinding> widgets, IEnumerable<EffectTrigger> effects)
    {
        Widgets = Array.AsReadOnly(widgets.OrderBy(w => w.Order).ThenBy(w => w.Id, StringComparer.Ordinal).ToArray());
        Effects = Array.AsReadOnly(effects.OrderBy(e => e.Binding.Id, StringComparer.Ordinal).ToArray());
    }
}

internal sealed class PresentationBuilder
{
    private readonly Dictionary<string, WidgetBinding> _widgets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (EffectTrigger Trigger, Type? Payload)> _effects = new(StringComparer.Ordinal);

    internal void Add(WidgetBinding widget)
    {
        ArgumentNullException.ThrowIfNull(widget);
        if (!MatchRule.ValidId(widget.Id) || !_widgets.TryAdd(widget.Id, widget))
            throw new ArgumentException($"Invalid or duplicate widget '{widget.Id}'.");
    }

    internal void Add(EffectTrigger trigger, Type? payload)
    {
        ArgumentNullException.ThrowIfNull(trigger.Binding);
        var id = trigger.Binding.Id;
        if (!MatchRule.ValidId(id) || !_effects.TryAdd(id, (trigger, payload)))
            throw new ArgumentException($"Invalid or duplicate effect '{id}'.");
    }

    internal MatchPresentation Build(IReadOnlyDictionary<string, EventDefinition> events)
    {
        foreach (var (trigger, payload) in _effects.Values)
            if (trigger.CustomId is { } id && (!events.TryGetValue(id, out var channel) || channel.Payload != payload))
                throw new ArgumentException($"Effect '{trigger.Binding.Id}' requires event '{id}' with payload {payload}.");
        return new(_widgets.Values, _effects.Values.Select(e => e.Trigger));
    }
}
