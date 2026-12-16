using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Visibility;

internal sealed record AuthoredMap(GameDefinition Game, MatchInputs Inputs, bool WithBot);

internal sealed class BaseMatchScenario(UnitCatalog catalog, bool verification = false, AuthoredMap? authored = null)
{
    public const string Name = "Каменный водораздел";
    public const string AiProfileId = "ridge-skirmish";
    public const uint BotPlayer = 2;
    public GameMap? Map => authored?.Inputs.Map;
    public string MapName => Map?.Id ?? Name;
    public int PlayerCount => Map?.Slots.Count ?? 2;
    public bool HasAuthoredBot => authored?.WithBot == true;
    public bool ColoredRadar { get; set; }
    public ContactDisplayStyle RadarStyle { get; set; } = ContactDisplayStyle.BuildingModels;
    public FogMode Visibility { get; set; } = FogMode.Hidden;
    public bool DownhillVision { get; set; } = true;
    public bool HasLocalFog => Visibility != FogMode.Visible;
    // Face the open side of the starting depot so the engineer is visible on both starts.
    public float? OpeningYaw => authored is null ? 22 : null;
    public const int SquadSize = 3;
    private const int Cell = WorldPosition.UnitsPerCell;
    private const int Width = 64;
    private const int Depth = 44;
    private static readonly (string Type, float X, float Y)[] Start =
    [
        ("match-depot", 10.5f, 13), ("match-mine", 6.5f, 8.5f),
        ("match-truck", 10, 8.5f), ("match-engineer", 13, 11), ("rifleman", 14.5f, 9.5f)
    ];

    public NavigationGrid Grid { get; } = authored?.Inputs.Map.Grid ?? MakeGrid(catalog.Locomotion!.TerrainIndex("construction-slope"));

    public WorldPosition Base(uint player)
    {
        if (Map is not { } map) return Point(player, 11, 12);
        var point = map.IsSkirmish && player > 0 && player <= map.Slots.Count
            ? map.StartPosition(map.Slots[(int)player - 1])
            : new WorldPosition(Grid.Width * Grid.CellSize / 2, Grid.Height * Grid.CellSize / 2);
        return point with { Elevation = Grid.SurfaceElevationAt(point) };
    }

    public WorldPosition Point(uint player, float westX, float westY)
    {
        int x = (int)(westX * Cell), y = (int)(westY * Cell);
        var point = player == 1 ? new WorldPosition(x, y) : new(Width * Cell - x, Depth * Cell - y);
        return point with { Elevation = Grid.SurfaceElevationAt(point) };
    }

    public SkirmishAi CreateOpponent(SkirmishAiProfile profile) =>
        new(BotPlayer, profile, catalog.Units, Base(BotPlayer), Point(BotPlayer, 20, 12), Base(1));

    // Snapshot the menu only at launch. Verification can request independent worlds with different fog.
    public PreparedMatch PrepareAuthored()
    {
        if (authored is null) throw new InvalidOperationException("Expected an authored map.");
        var seats = authored.Inputs.Map.Slots.Select((start, index) =>
        {
            uint player = (uint)index + 1;
            return authored.WithBot && player == BotPlayer ? Seat.Bot(player, start) : Seat.Human(player, start);
        }).ToArray();
        return authored.Game.Prepare(authored.Inputs, new()
        {
            Seed = 1, Seats = seats, Authority = CommandAuthority.LocalSandbox, Fog = Visibility,
            Vision = new(TerrainOccludesFog: true, TerrainOccludesVision: true, DownhillVision: DownhillVision,
                ColoredRadar: ColoredRadar, RadarStyle: RadarStyle)
        }).Require();
    }

    public SimulationWorld CreateTerrainWorld()
    {
        var mechanics = new GameplayMechanics
        {
            ColoredRadar = ColoredRadar, RadarStyle = RadarStyle, FogMode = Visibility,
            FogCellSize = HasLocalFog ? Cell : null, TerrainOccludesFog = HasLocalFog, TerrainOccludesVision = HasLocalFog,
            DownhillVision = HasLocalFog && DownhillVision
        };
        return SimulationWorld.CreateWithMechanics(mechanics, catalog.Units, Width * Cell, Depth * Cell, navigationGrid: Grid,
            players: [new(1, "Синие"), new(2, "Красные")]);
    }

    public SimulationWorld CreateWorld()
    {
        if (authored is not null) return PrepareAuthored().CreateWorld();
        var world = CreateTerrainWorld();
        try
        {
            world.RestrictCommandsToPlayers();
            var types = catalog.Units.Select((type, index) => (type.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
            for (uint player = 1; player <= 2; player++)
                foreach (var (type, x, y) in Start)
                {
                    int index = types[type];
                    world.AddInitialMapUnit(index, Point(player, x, y), player, isStart: true,
                        quarterTurns: catalog.Units[index].Footprint is null ? 0 : BuildingTurns(player),
                        initialHealth: verification && type == "match-truck" ? catalog.Units[index].MaxHealth / 2 : null);
                }
            // Flat ground along both approaches to the ridge, outside the starting yards.
            for (uint side = 1; side <= 2; side++)
            {
                world.AddInitialMapUnit(types["civilian-house"], Point(side, 15.5f, 20.5f), 0, false);
                world.AddInitialMapUnit(types["civilian-clinic"], Point(side, 32, 13), 0, false);
            }
            if (verification)
                world.AddInitialMapUnit(types["match-power-plant"], RadarTestSite, 2, isStart: false);
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    public WorldPosition RadarTestSite => Point(1, 47, 8);

    public static int BuildingTurns(uint player) => player == 1 ? 0 : 2;

    private static NavigationGrid MakeGrid(byte constructionSlope)
    {
        var samples = new SurfaceSample[Width * Depth];
        var rises = new SurfaceRise[samples.Length];
        var terrain = new byte[samples.Length];
        const int supportRise = Cell / 4;
        for (int y = 0; y < Depth; y++)
            for (int x = 0; x < Width; x++)
            {
                int west = Ridge(x), east = Ridge(x + 1), north = Basin(y), south = Basin(y + 1);
                int cell = y * Width + x;
                samples[cell] = new((west + east + north + south) / 2);
                rises[cell] = new(east - west, south - north);
                int dx = east - west, dy = south - north;
                if (dx * dx + dy * dy > supportRise * supportRise) terrain[cell] = constructionSlope;
            }
        return new(Width, Depth, terrain: terrain, surface: samples, rises: rises);

        static int Ridge(int x) => Math.Clamp(14 - Math.Abs(Width / 2 - x), 0, 12) * Cell / 4;
        static int Basin(int y) => -Math.Clamp(7 - Math.Abs(Depth / 2 - y), 0, 5) * Cell / 8;
    }
}
