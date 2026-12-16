using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

/// <summary>Visible requires live state access. Global is only for events without an actor.</summary>
public enum OutputAudience { Owner, Visible, Global }

public sealed record SimulationEvent<T>(string Id) where T : unmanaged;
public sealed record TraitView<T>(string Id) where T : unmanaged;
public readonly record struct TraitSample<T>(EntityId Entity, uint Owner, T Value) where T : unmanaged;

public sealed record EventDefinition(Type Payload, OutputAudience Audience);

internal abstract record EventData(string Id, OutputAudience Audience);
internal sealed record EventData<T>(string Id, OutputAudience Audience, T Value) : EventData(Id, Audience) where T : unmanaged;

/// <summary>Stateless, side-effect-free read of one trait. Publication can be skipped entirely.</summary>
public abstract class TraitProjection
{
    private TraitProjection() { }
    public abstract string Id { get; }
    internal abstract Type StateType { get; }
    internal abstract void Write(TraitFrame frame, IUnitTrait state, UnitActor actor, long tick);

    public static TraitProjection Create<TTrait, T>(TraitView<T> view, Func<TTrait, UnitActor, long, T> project,
        OutputAudience audience = OutputAudience.Owner) where TTrait : class, IUnitTrait where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!WorldCommand.ValidActionId(view.Id) || audience is not (OutputAudience.Owner or OutputAudience.Visible))
            throw new ArgumentException($"Invalid trait view '{view.Id}' or audience.");
        return new Projection<TTrait, T>(view.Id, project, audience);
    }

    private sealed class Projection<TTrait, T>(string id, Func<TTrait, UnitActor, long, T> project, OutputAudience audience)
        : TraitProjection where TTrait : class, IUnitTrait where T : unmanaged
    {
        public override string Id => id;
        internal override Type StateType => typeof(TTrait);
        internal override void Write(TraitFrame frame, IUnitTrait state, UnitActor actor, long tick) =>
            frame.Add<T>(Id, audience, new(actor.Id, actor.Owner, project((TTrait)state, actor, tick)));
    }
}

public sealed partial class SimulationWorld
{
    internal void EmitCustom<T>(SimulationEvent<T> channel, EntityId source, T payload) where T : unmanaged
    {
        if (!_mechanics.Events.TryGetValue(channel.Id, out var definition) || definition.Payload != typeof(T))
            throw new InvalidOperationException($"Unregistered event '{channel.Id}' for {typeof(T)}.");
        var audience = definition.Audience;
        if (!Enum.IsDefined(audience)) throw new InvalidOperationException($"Invalid audience for '{channel.Id}'.");
        var value = new WorldEvent(Tick, WorldEventKind.Custom, source) { Data = new EventData<T>(channel.Id, audience, payload) };
        if (audience == OutputAudience.Global)
        {
            if (source != default) throw new ArgumentException("Global events have no source.", nameof(source));
        }
        else
        {
            if (!TryGetEntity(source, out var actor)) throw new ArgumentException("Expected a live event source.", nameof(source));
            value = value with { Owner = actor.Get<OwnershipState>().Owner, UnitType = actor.Get<EntityIdentity>().Type,
                Position = actor.Get<SpatialState>().Position };
            var players = ObservationPlayers;
            if (audience == OutputAudience.Visible && players.Count != 0)
            {
                ulong mask = 0;
                for (int i = 0; i < players.Count; i++)
                    if (((ModelObservation(players[i], source) ?? LiveObservationFields.None) & LiveObservationFields.States) != 0)
                        mask |= 1ul << i;
                value = value with { Visibility = new(players, mask, mask, 0) };
            }
        }
        _events.Add(value);
    }

    internal void CopyTraitViews(ref TraitFrame? frame)
    {
        if (_unitTraits is not { HasViews: true }) { frame = null; return; }
        frame ??= new();
        frame.Clear();
        _unitTraits.Project(frame, Tick);
    }
}
