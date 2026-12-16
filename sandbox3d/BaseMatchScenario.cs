using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Visibility;

internal sealed class BaseMatchScenario(GameDefinition game, MatchInputs inputs, bool withBot)
{
    private bool BuiltIn { get; init; }
    public const string Name = "Каменный водораздел";
    public const uint BotPlayer = 2;
    public MatchInputs Inputs => inputs;
    public BaseMatchScenario NewSetup() => new(game, inputs, withBot) { BuiltIn = BuiltIn };
    public GameMap Map => inputs.Map;
    public string MapName => BuiltIn ? Name : Map.Id;
    public int PlayerCount => Map.Slots.Count;
    public bool HasBot => withBot;
    public bool ColoredRadar { get; set; }
    public ContactDisplayStyle RadarStyle { get; set; } = ContactDisplayStyle.BuildingModels;
    public FogMode Visibility { get; set; } = FogMode.Hidden;
    public bool DownhillVision { get; set; } = true;
    public bool HasLocalFog => Visibility != FogMode.Visible;
    // Face the open side of the starting depot so the engineer is visible on both starts.
    public float? OpeningYaw => BuiltIn ? 22 : null;
    public const int SquadSize = 3;
    private const int Cell = WorldPosition.UnitsPerCell;
    private const int Width = 64;
    private const int Depth = 44;
    public NavigationGrid Grid => Map.Grid;

    public static BaseMatchScenario Watershed(GameDefinition game, GameManifest manifest, bool withBot = false,
        bool verification = false)
    {
        var set = StartingSet.Load(manifest.Files.Read("start-sets/watershed.yaml"));
        var source = WatershedSource();
        if (verification) source = HudFixture(source, set, game.Catalog);
        var inputs = game.FromCompiled(MapCompiler.Compile(source, game.Catalog), verification ? null : set);
        if (withBot) inputs = inputs.WithDefaultBotProfile().WithRally("red", Position(BotPlayer, 20, 12));
        return new(game, inputs, withBot) { BuiltIn = true };
    }

    public WorldPosition Base(uint player)
    {
        if (BuiltIn && !Map.IsSkirmish) return Point(player, 11, 12);
        var point = Map.IsSkirmish && player > 0 && player <= Map.Slots.Count
            ? Map.StartPosition(Map.Slots[(int)player - 1])
            : new WorldPosition(Grid.Width * Grid.CellSize / 2, Grid.Height * Grid.CellSize / 2);
        return point with { Elevation = Grid.SurfaceElevationAt(point) };
    }

    private static WorldPosition Position(uint player, float westX, float westY)
    {
        int x = (int)(westX * Cell), y = (int)(westY * Cell);
        return player == 1 ? new(x, y) : new(Width * Cell - x, Depth * Cell - y);
    }

    public WorldPosition Point(uint player, float westX, float westY)
    {
        var point = Position(player, westX, westY);
        return point with { Elevation = Grid.SurfaceElevationAt(point) };
    }

    // Snapshot the menu only at launch. Verification can request independent worlds with different fog.
    public PreparedMatch Prepare()
    {
        var request = MatchRequest.ForMap(Map, 1, (player, start) =>
        {
            var seat = withBot && player == BotPlayer ? Seat.Bot(player, start) : Seat.Human(player, start);
            return BuiltIn ? seat with { WorldName = player == 1 ? "Синие" : "Красные" } : seat;
        });
        return game.Prepare(inputs, request with
        {
            Fog = Visibility,
            Authority = BuiltIn ? CommandAuthority.Players : CommandAuthority.LocalSandbox,
            Vision = new(TerrainOccludesFog: true, TerrainOccludesVision: true, DownhillVision: DownhillVision,
                ColoredRadar: ColoredRadar, RadarStyle: RadarStyle)
        }).Require();
    }

    public SimulationWorld CreateWorld() => Prepare().CreateWorld();

    // Empty terrain for isolated visibility checks only.
    public SimulationWorld CreateTerrainWorld()
    {
        var mechanics = new GameplayMechanics
        {
            ColoredRadar = ColoredRadar, RadarStyle = RadarStyle, FogMode = Visibility,
            FogCellSize = HasLocalFog ? Cell : null, TerrainOccludesFog = HasLocalFog, TerrainOccludesVision = HasLocalFog,
            DownhillVision = HasLocalFog && DownhillVision
        };
        return SimulationWorld.CreateWithMechanics(mechanics, Map.Catalog.Units, Grid.Width * Grid.CellSize, Grid.Height * Grid.CellSize,
            navigationGrid: Grid,
            players: [new(1, "Синие"), new(2, "Красные")]);
    }

    public WorldPosition RadarTestSite => Point(1, 47, 8);

    public static int BuildingTurns(uint player) => player == 1 ? 0 : 2;

    // A fixed fixture can own a test building outside either start. It never enters a normal match.
    private static MapSource HudFixture(MapSource map, StartingSet set, UnitCatalog catalog)
    {
        var units = new List<MapObjectSource>();
        int truckHp = catalog.Units.Single(u => u.Id == "match-truck").MaxHealth / 2;
        foreach (var slot in map.Slots)
            foreach (var entry in set.Units)
                units.Add(new($"start-{units.Count}", entry.Type, entry.At(slot.Position!.Value, slot.Reverse), slot.Id,
                    QuarterTurns: entry.QuarterTurns(slot.Reverse),
                    InitialHealth: entry.Type == "match-truck" ? truckHp : null));
        units.AddRange(map.Objects);
        units.Add(new("radar-test", "match-power-plant", Position(1, 47, 8), "red"));
        return new("watershed-hud", false, Width, Depth, map.Terrain, map.Visual,
            map.Slots.Select(s => new MapSlotSource(s.Id)).ToArray(), units, surface: map.Surface);
    }

    private static MapSource WatershedSource()
    {
        var surface = new MapSurfaceCell[Width * Depth];
        var terrain = new int[surface.Length];
        const int supportRise = Cell / 4;
        for (int y = 0; y < Depth; y++)
            for (int x = 0; x < Width; x++)
            {
                int west = Ridge(x), east = Ridge(x + 1), north = Basin(y), south = Basin(y + 1);
                int cell = y * Width + x;
                int dx = east - west, dy = south - north;
                surface[cell] = new((west + east + north + south) / 2, dx, dy);
                if (dx * dx + dy * dy > supportRise * supportRise) terrain[cell] = 1;
            }
        var layer = new MapLayer(["ground", "construction-slope"], terrain);
        var objects = new List<MapObjectSource>();
        for (uint side = 1; side <= 2; side++)
        {
            objects.Add(new($"house-{side}", "civilian-house", Position(side, 15.5f, 20.5f), "neutral"));
            objects.Add(new($"clinic-{side}", "civilian-clinic", Position(side, 32, 13), "neutral"));
        }
        // Ordinal slot order preserves entity IDs in the original west-to-east spawn order.
        return new("watershed", true, Width, Depth, layer, layer,
            [new("blue", Position(1, 11, 12)), new("red", Position(2, 11, 12), Reverse: true)],
            objects, surface: surface);

        static int Ridge(int x) => Math.Clamp(14 - Math.Abs(Width / 2 - x), 0, 12) * Cell / 4;
        static int Basin(int y) => -Math.Clamp(7 - Math.Abs(Depth / 2 - y), 0, 5) * Cell / 8;
    }
}
