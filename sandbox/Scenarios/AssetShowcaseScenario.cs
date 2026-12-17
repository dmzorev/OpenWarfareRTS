using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Samples;

public static class AssetShowcaseScenario
{
    public const int Size = 80, TileSize = 4;

    public static NavigationGrid Grid(LocomotionCatalog locomotion) => new(Size, Size,
        terrain: Enumerable.Repeat(locomotion.TerrainIndex("grass"), Size * Size));

    public static SimulationWorld Create(UnitCatalog catalog)
    {
        const int cell = WorldPosition.UnitsPerCell;
        const int center = Size / 2 * cell;
        var types = catalog.Units.Select((type, index) => (type.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
        var world = new SimulationWorld(catalog.Units, Size * cell, Size * cell, navigationGrid: Grid(catalog.Locomotion!),
            initialCapacity: types.Count, players: [new(1, "Синий")]);
        try
        {
            // The camera looks along X+Y. Keep comparable silhouettes on the same screen row.
            AddRow(-19, 5, "classic-barracks", "classic-factory");
            AddRow(-14, 4, "civilian-community", "civilian-station", "civilian-apartments", "civilian-library",
                "civilian-market", "civilian-house", "civilian-clinic");
            AddRow(-9, 5, "airfield", "helipad", "headquarters", "power-plant", "crane", "supply-center", "barracks", "factory");
            AddRow(-4, 4, "mine", "oil-derrick", "tunnel-entrance", "teleport-gate", "shield-generator", "stealth-generator",
                "drone-microfactory", "bunker", "bunker-cannon", "bunker-mixed");
            AddRow(1, 4, "fighter", "interceptor", "attack-aircraft", "bomber", "awacs", "transport-aircraft");
            AddRow(5, 3, "tiltrotor", "missile-tiltrotor", "engineering-tiltrotor", "supply-tiltrotor", "heavy-air-transport", "carryall",
                "naval-asw-tiltrotor");
            AddRow(8, 3, "engineer", "construction-engineer", "supply-truck", "shield-truck", "stealth-truck", "mobile-aa",
                "howitzer", "mlrs", "tomahawk", "scud");
            AddRow(11, 2, "rifleman", "classic-rifleman", "sniper", "rocketeer", "heavy-gunner", "flamethrower", "turret-operator", "rigger", "uav-operator", "radar-buggy", "apc-mg", "apc-rocket", "tank", "tank-mixed");
            AddRow(14, 2, "scout-drone", "ring-drone", "grenade-drone", "construction-drone", "naval-engineering-drone", "kamikaze-drone");
            AddRow(17, 3, "light-infantry", "medium-apc", "large-tank", "box-vehicle", "range-target",
                "nature-trees", "nature-rocks", "nature-cliff", "nature-debris");
            return world;
        }
        catch { world.Dispose(); throw; }

        void AddRow(int depth, int spacing, params string[] ids)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                if (!types.TryGetValue(ids[i], out int index)) continue;
                var type = catalog.Units[index];
                int across = (2 * i - ids.Length + 1) * spacing * cell / 2;
                int x = center + depth * cell + across, y = center + depth * cell - across;
                if (type.Footprint is { } footprint)
                {
                    x = (x - footprint.HalfWidth + cell / 2) / cell * cell + footprint.HalfWidth;
                    y = (y - footprint.HalfHeight + cell / 2) / cell * cell + footprint.HalfHeight;
                }
                uint owner = ids[i].StartsWith("civilian-", StringComparison.Ordinal) ||
                    ids[i].StartsWith("nature-", StringComparison.Ordinal) || ids[i] is "mine" or "oil-derrick" or "tunnel-entrance" ? 0u : 1u;
                uint states = type.States.Contains("working") ? type.StateMask("working") : 0;
                world.AddInitialMapUnit(index, new(x, y, type.Flight is null ? 0 : cell), owner, isStart: false, states: states);
            }
        }
    }
}
