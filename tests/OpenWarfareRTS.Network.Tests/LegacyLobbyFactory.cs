using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Network;
using OpenWarfareRTS.Samples;

// Frozen v2–v5 reference factory. The production reader goes through GameDefinition.
internal static class LegacyLobbyFactory
{
    internal static MapMatch Prepare(this MatchSetupOptions options, GameMap map, StartingSet? set)
    {
        options.ValidateMap(map, set, legacy: true);
        string[] slots = options.PlayerSlots(map);
        return MapScenario.Prepare(map, set, slots, options.Seats.Take(slots.Length).Select(s => s.Controller != SlotController.None).ToArray());
    }

    internal static SimulationWorld CreateWorld(this MatchSetupOptions options, MapMatch map, int workers, bool restrict)
    {
        var fog = (FogMode)options.Fog;
        var world = map.CreateWorld(new GameplayMechanics
        {
            ColoredRadar = options.ColoredRadar, RadarStyle = options.RadarStyle ?? ContactDisplayStyle.BuildingModels,
            FogCellSize = fog == FogMode.Visible ? null : 1024, FogMode = fog, FogVisibilityHoldTicks = options.FogHoldTicks
        }, speedPerTick: options.SpeedPerTick, workers: workers, restrictPlayerCommands: restrict, tickRate: options.TickRate);
        try
        {
            world.SetInitialTeams(options.Seats.Select((s, i) => (s, i)).Where(p => p.s.Controller != SlotController.None)
                .ToDictionary(p => (uint)p.i + 1, p => p.s.Team));
            return world;
        }
        catch { world.Dispose(); throw; }
    }
}
