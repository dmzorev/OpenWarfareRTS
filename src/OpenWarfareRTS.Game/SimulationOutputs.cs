using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

public sealed partial class GameRegistration
{
    /// <summary>Register a typed notification. Use Global only for data safe to disclose to all players.</summary>
    public void AddEvent<T>(SimulationEvent<T> channel, OutputAudience audience = OutputAudience.Owner) where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (!MatchRule.ValidId(channel.Id) || !Enum.IsDefined(audience) ||
            !Owner.Behaviors.Events.TryAdd(channel.Id, new(typeof(T), audience)))
            throw new ArgumentException($"Invalid or duplicate simulation event '{channel.Id}'.");
    }

    /// <summary>Publish a pure projection of one full key, including any @suffix, in leased frames.</summary>
    public void AddTraitView<TTrait, T>(TraitView<T> view, string traitKey, Func<TTrait, UnitActor, long, T> project,
        OutputAudience audience = OutputAudience.Owner) where TTrait : class, IUnitTrait where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentException.ThrowIfNullOrWhiteSpace(traitKey);
        if (!Owner.Behaviors.Views.TryAdd(view.Id, (traitKey, TraitProjection.Create(view, project, audience))))
            throw new ArgumentException($"Duplicate trait view '{view.Id}'.");
    }
}
