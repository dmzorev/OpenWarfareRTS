using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

internal sealed class BaseMatchScenario(UnitCatalog catalog)
{
    public const string Name = "Каменный водораздел";
    public const int SquadSize = 3;
    private const int Cell = WorldPosition.UnitsPerCell;
    private const int Width = 64;
    private const int Depth = 44;
    private static readonly (string Type, float X, float Y)[] Start =
    [
        ("match-depot", 10.5f, 13), ("match-mine", 6.5f, 8.5f),
        ("match-truck", 10, 8.5f), ("match-engineer", 13, 11), ("rifleman", 14.5f, 9.5f)
    ];

    public NavigationGrid Grid { get; } = MakeGrid();
    public WorldPosition Base(uint player) => Point(player, 11, 12);

    public WorldPosition Point(uint player, float westX, float westY)
    {
        int x = (int)(westX * Cell), y = (int)(westY * Cell);
        var point = player == 1 ? new WorldPosition(x, y) : new(Width * Cell - x, Depth * Cell - y);
        return point with { Elevation = Grid.SurfaceElevationAt(point) };
    }

    public SimulationWorld CreateWorld()
    {
        var world = new SimulationWorld(catalog.Units, Width * Cell, Depth * Cell, navigationGrid: Grid,
            players: [new(1, "Синие"), new(2, "Красные")]);
        try
        {
            var types = catalog.Units.Select((type, index) => (type.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
            for (uint player = 1; player <= 2; player++)
                foreach (var (type, x, y) in Start)
                {
                    int index = types[type];
                    world.AddInitialMapUnit(index, Point(player, x, y), player, isStart: true,
                        quarterTurns: catalog.Units[index].Footprint is null ? 0 : BuildingTurns(player));
                }
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    public static int BuildingTurns(uint player) => player == 1 ? 0 : 2;

    private static NavigationGrid MakeGrid()
    {
        var samples = new SurfaceSample[Width * Depth];
        var rises = new SurfaceRise[samples.Length];
        for (int y = 0; y < Depth; y++)
            for (int x = 0; x < Width; x++)
            {
                int west = Ridge(x), east = Ridge(x + 1), north = Basin(y), south = Basin(y + 1);
                int cell = y * Width + x;
                samples[cell] = new((west + east + north + south) / 2);
                rises[cell] = new(east - west, south - north);
            }
        return new(Width, Depth, surface: samples, rises: rises);

        static int Ridge(int x) => Math.Clamp(14 - Math.Abs(Width / 2 - x), 0, 12) * Cell / 4;
        static int Basin(int y) => -Math.Clamp(7 - Math.Abs(Depth / 2 - y), 0, 5) * Cell / 8;
    }
}
