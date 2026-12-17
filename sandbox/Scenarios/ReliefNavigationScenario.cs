using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Samples;

internal static class ReliefNavigationScenario
{
    internal sealed record Fixture(SimulationWorld World, UnitDefinition[] Types, WorldCommand[] Moves,
        EntityId[][] Groups, MapBridgeDeck? Deck, EntityId Bridge);

    internal readonly record struct StoneRun(int Count, bool Westbound, int Inset, int OffsetY)
    {
        internal string Name => $"stone-{(Westbound ? "west" : "east")}-{Count}-{(Inset == 0 ? "far" : "near")}-{OffsetY switch
        {
            < 0 => "north", > 0 => "south", _ => "center"
        }}";
    }

    internal static readonly StoneRun[] StoneRuns = (
        from count in new[] { 6, 12, 18, 24, 36, 48 }
        from west in new[] { false, true }
        from inset in new[] { 0, 3 }
        from offset in new[] { 0, -3, 3 }
        select new StoneRun(count, west, inset, offset)).ToArray();

    private static GameMap LoadMap(bool river, bool flat)
    {
        string name = river ? "river-bend" : "stone-gates";
        string path = $"sandbox/content/test/maps/local-{name}.mapsource.json";
        var catalog = GameManifest.Load(river ? "sandbox3d/river.yaml" : "sandbox3d/game.yaml").LoadUnits();
        var source = MapSource.Read(new(path, File.ReadAllText(path)));
        if (flat)
        {
            // Keep the water and lower projection. Only flatten the terrain used by the vehicles.
            var surface = source.Surface!.ToArray();
            int level = source.Objects.SingleOrDefault()?.Bridge is { } deck
                ? surface[deck.Y * source.Width + deck.X].Elevation : WorldPosition.UnitsPerCell;
            for (int i = 0; i < surface.Length; i++)
                if (source.Terrain.Palette[source.Terrain.Cells[i]] != "water") surface[i] = new(level);
            source = new(source.Id, false, source.Width, source.Height, source.Terrain, source.Visual,
                [], source.Objects, source.CellSize, surface: surface);
        }
        return MapCompiler.Compile(source, catalog).Map;
    }

    internal static Fixture Create(bool river, bool flat, bool drive, bool headOn, int workers, bool reverse,
        StoneRun? stone = null, int trafficSpeed = 0)
    {
        var map = LoadMap(river, flat);
        var grid = map.Grid;
        var catalog = map.Catalog;
        UnitDefinition Vehicle(string name)
        {
            var unit = catalog.Units.Single(u => u.Id == name);
            var profile = unit.Locomotor;
            return new(name, 100, body: unit.Body, locomotor: drive ? profile :
                new(profile.Id, profile.Rules, unit.Body, profile.MaximumDepth, profile.Pathfinding));
        }
        UnitDefinition[] types = [Vehicle("apc"), Vehicle("radar-buggy"),
            new("bridge", 100, movable: false, body: BodyShape.None, locomotor: catalog.Locomotion!.Profiles["vehicle"])];
        if (trafficSpeed > 0)
        {
            var apc = types[0].Locomotor;
            var traffic = new Locomotor("traffic", apc.Rules, apc.Body, apc.MaximumDepth, apc.Pathfinding,
                apc.Drive!.Value with { ForwardSpeed = trafficSpeed });
            types = [.. types, new("traffic", 100, body: apc.Body, locomotor: traffic)];
        }
        var world = new SimulationWorld(types, grid.Width * grid.CellSize, grid.Height * grid.CellSize,
            speedPerTick: 128, navigationGrid: grid, navigationWorkers: workers, reverseNavigationJobs: reverse,
            players: [new(1, "Allied")]);
        WorldPosition At(int x, int y)
        {
            var p = grid.Center(grid.Index(new(x, y)));
            return p with { Elevation = grid.SurfaceElevationAt(p) };
        }
        MapBridgeDeck? deck = null;
        EntityId bridge = default;
        if (river)
        {
            deck = map.Prepare(new Dictionary<string, PlayerDefinition>()).Bridges.Single().Deck;
            bridge = world.AddInitialUnit(2, map.ObjectPositions.Single());
            world.AddInitialBridgeWithUnderpass(bridge, deck.Value.Cells(), map.WaterBridgeFloor!,
                catalog.Locomotion!.TerrainIndex("road"), workers, reverse);
        }
        var groups = new EntityId[headOn ? 2 : 1][];
        var moves = new WorldCommand[groups.Length];
        for (int g = 0; g < groups.Length; g++)
        {
            bool west = stone?.Westbound ?? g != 0;
            var members = groups[g] = new EntityId[stone?.Count ?? 24];
            for (int i = 0; i < members.Length; i++)
            {
                int x = (river ? 4 : 1) + i % 6;
                members[i] = world.AddInitialUnit(i % 2, At(west ? grid.Width - 1 - x : x, 8 + i / 6), 1);
            }
            int margin = river ? 7 : 4 + (stone?.Inset ?? 0);
            var goal = At(west ? margin - 1 : grid.Width - margin, 12 + (stone?.OffsetY ?? 0));
            moves[g] = new(1, 0, g + 1, CommandKind.MoveSelected, Position: goal, Recipients: new(members));
        }
        return new(world, types, moves, groups, deck, bridge);
    }
}
