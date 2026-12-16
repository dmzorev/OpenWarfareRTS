using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Samples;

internal static class SkirmishAiScenario
{
    public const int DefaultTicks = 1800;
    public const string ProfileId = "infantry-skirmish";
    public const string MechanizedProfileId = "mechanized-skirmish";

    public static SkirmishAi Create(UnitCatalog catalog, SkirmishAiProfile profile, GameMap map, uint player,
        IReadOnlyList<string>? assignedSlots = null, IBuildingSiteSearch? siteSearch = null, long initialTick = 0, IReadOnlySet<uint>? opponents = null)
    {
        var slots = assignedSlots ?? map.Slots;
        if (!map.IsSkirmish || player == 0 || player > slots.Count || slots.Count < 2)
            throw new ArgumentException("AI requires a skirmish map with at least two assigned starts.", nameof(map));

        var enemies = slots.Where((_, index) => index != (int)player - 1 &&
            (opponents is null || opponents.Contains((uint)index + 1)));
        return SkirmishStart.Resolve(map, profile, slots[(int)player - 1], enemies)
            .Create(catalog, map.Grid, profile, player, siteSearch, initialTick);
    }

    public static SimulationReport Run(SimulationWorld world, SkirmishAi ai, int ticks,
        Action<SimulationWorld>? onTick = null, CancellationToken cancellationToken = default)
    {
        while (world.Tick < ticks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var commands = ai.Plan(world);
            world.Step(commands, cancellationToken);
            onTick?.Invoke(world);
        }
        return world.Report();
    }
}
