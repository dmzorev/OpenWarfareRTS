using System.ComponentModel.DataAnnotations;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Samples;

/// <summary>Mission scripts use the normal deterministic mechanic and snapshot lifecycle.</summary>
public sealed class CampaignScenario : IGameModule
{
    public string Id => "sandbox.campaign";
    public int RulesVersion => 1;

    private sealed class Reinforcements
    {
        [Required, Range(1, int.MaxValue)] public int Tick { get; init; }
        [Required, Range(1, GameDefinition.MaximumPlayers)] public int Player { get; init; }
        [Required] public string From { get; init; } = "";
        [Required] public string Unit { get; init; } = "";
        [Range(1, 16)] public int Count { get; init; } = 1;
    }

    public void Register(GameRegistration game) =>
        game.AddMechanic<Reinforcements>("Reinforcements", (context, wave) =>
        {
            int from = context.UnitType(wave.From), type = context.UnitType(wave.Unit);
            var source = context.Placement.InitialActors.FirstOrDefault(actor =>
                actor.Owner == wave.Player && actor.Type == from).Actor;
            if (source == default || !context.Placement.Map.Catalog.Units[type].Movable)
                throw new InvalidDataException($"Invalid reinforcement source or unit in {context.Definition}.");
            return new Wave(wave, source, type);
        });

    private sealed class Wave(Reinforcements wave, EntityId source, int type) : IGameMechanic
    {
        public void Advance(GameplayTick tick)
        {
            if (tick.Tick != wave.Tick || !tick.TryGetOwner(source, out uint owner) || owner != wave.Player) return;
            for (int i = 0; i < wave.Count; i++)
                if (!tick.TrySpawnAtExit(source, type, 3072, out _)) break;
        }

        // The restored world tick alone determines whether the wave is still pending.
        public void WriteState(BinaryWriter writer) { }
        public void ReadState(BinaryReader reader) { }
    }
}
