using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Samples;

/// <summary>Deterministic L0 fixtures: three body classes, two movement profiles and three terrain complexities.</summary>
public static class NavigationBaselineScenario
{
    public const int Cell = 1024;
    public const int Ground = 0, Mud = 1, Water = 2;

    public static UnitDefinition Infantry { get; } = Unit("infantry", Circle(256), amphibious: false);
    public static UnitDefinition Vehicle { get; } = Unit("vehicle", Circle(512), amphibious: false);
    public static UnitDefinition Heavy { get; } = Unit("heavy", Box(1024, 1024), amphibious: false);
    public static UnitDefinition Amphibious { get; } = Unit("amphibious", Circle(512), amphibious: true);
    public static UnitDefinition Building { get; } = new("building", 100, ["idle"], movable: false,
        footprint: new(2, 2, [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))]));
    public static UnitDefinition[] Types { get; } = [Infantry, Vehicle, Heavy, Amphibious, Building];

    public static NavigationGrid Open(int width, int height) => new(width, height);

    public static NavigationGrid Wall(int width, int height, int wallX, int gapY, int gapHeight)
    {
        var blocked = new List<GridCell>();
        for (int y = 0; y < height; y++)
            if (y < gapY || y >= gapY + gapHeight) blocked.Add(new(wallX, y));
        return new(width, height, blocked);
    }

    /// <summary>Alternating vertical walls with one-cell doors; the first and last columns are open.</summary>
    public static NavigationGrid Maze(int width, int height)
    {
        var blocked = new List<GridCell>();
        for (int x = 3; x < width - 2; x += 5)
        {
            int door = (x / 5) % 2 == 0 ? 4 : height - 9;
            for (int y = 0; y < height; y++)
                if (y < door || y > door + 4) blocked.Add(new(x, y));
        }
        return new(width, height, blocked);
    }

    /// <summary>A water band with one narrow ground bridge; tracked units must detour, amphibious units may cross.</summary>
    public static NavigationGrid WaterBridge(int width, int height, int waterStart, int waterEnd, int bridgeY, int bridgeHeight)
    {
        var terrain = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = waterStart; x < waterEnd; x++)
                terrain[y * width + x] = y >= bridgeY && y < bridgeY + bridgeHeight ? (byte)Ground : (byte)Water;
        return new(width, height, terrain: terrain);
    }

    public static NavigationGrid HeavyGap(int width, int height, int wallX, int gapY, int gapHeight) =>
        Wall(width, height, wallX, gapY, gapHeight);

    private static UnitDefinition Unit(string id, BodyShape body, bool amphibious)
    {
        var rules = new[]
        {
            TerrainRule.Ground,
            new TerrainRule(true, true, amphibious ? 512 : 384, amphibious ? 1024 : 2048),
            amphibious ? new TerrainRule(true, true, 512, 1024) : TerrainRule.Blocked
        };
        var profile = new Locomotor(amphibious ? "amphibious" : id, rules, body: body);
        return new UnitDefinition(id, 100, locomotor: profile, body: body);
    }

    private static BodyShape Circle(int radius) => BodyShape.Circle(radius);
    private static BodyShape Box(int halfWidth, int halfHeight) => BodyShape.Box(halfWidth, halfHeight);
}
