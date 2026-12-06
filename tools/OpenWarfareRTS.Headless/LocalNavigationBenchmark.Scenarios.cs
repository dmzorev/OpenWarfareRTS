using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    private static readonly string[] Cases =
    [
        "mixed-terrain", "bridge-one-way", "bridge-head-on", "bridge-late-wave", "bridge-repeated-waves",
        "base-clear", "base-blocked", "base-bypass", "base-detour",
        "supply-light", "supply-only", "supply-traffic", "supply-detour", "supply-wide",
        "crossing-simultaneous", "crossing-staggered", "crossing-parallel",
        "merge-minority-alone", "merge-main-alone", "merge-competing",
        "exit-clear", "exit-spillback", "passing-no-bay", "passing-bay", "passing-bay-scripted"
    ];

    private sealed record Leg(string Name, EntityId[] Members, int Tick, WorldPosition Goal, int Until = int.MaxValue);
    private sealed record Passage(int Left, int Right, int X, int MainMinY, int MainMaxY);
    private sealed record GuardLine(int Left, int Right, EntityId[] Members);
    private sealed record Logistics(EntityId Depot, EntityId[] Mines, EntityId[][] TrucksByMine);
    private sealed record Scenario(SimulationWorld World, UnitDefinition[] Types, int Ticks, Passage Passage,
        WorldCommand[] Commands, Leg[] Legs, GuardLine? Guards = null, Logistics? Supply = null,
        EntityId ExitBlocker = default, int LateWaveCount = 0, WorldBox? Bypass = null);

    private static Scenario Create(string name, int workers, bool reverseJobs, bool mapBridge = false) => name switch
    {
        "mixed-terrain" => Mixed(workers, reverseJobs),
        "bridge-one-way" or "bridge-head-on" => Bridge(name == "bridge-head-on", workers, reverseJobs, mapBridge),
        "bridge-late-wave" or "bridge-repeated-waves" => LateBridgeWave(name == "bridge-repeated-waves", workers, reverseJobs, mapBridge),
        "base-clear" or "base-blocked" or "base-bypass" or "base-detour" => Base(name, workers, reverseJobs),
        "supply-light" or "supply-only" or "supply-traffic" or "supply-detour" or "supply-wide" => Supply(name, workers, reverseJobs),
        "crossing-simultaneous" or "crossing-staggered" => Crossing(name == "crossing-staggered", workers, reverseJobs),
        "crossing-parallel" => ParallelTraffic(workers, reverseJobs),
        "merge-minority-alone" or "merge-main-alone" or "merge-competing" => Merge(name, workers, reverseJobs),
        "exit-clear" or "exit-spillback" => Exit(name == "exit-spillback", workers, reverseJobs, mapBridge),
        "passing-no-bay" or "passing-bay" or "passing-bay-scripted" => Passing(name, workers, reverseJobs),
        _ => throw new ArgumentException($"Unknown local navigation case '{name}'. Cases: {string.Join(", ", Cases)}.")
    };

    private static Scenario Mixed(int workers, bool reverseJobs)
    {
        const int width = 96, height = 64;
        var terrain = new byte[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bool barrier = x is >= 39 and <= 48 && y is not (>= 27 and <= 33);
            bool island = x is >= 28 and <= 32 && y is >= 33 and <= 49;
            bool mud = x is >= 18 and <= 38 && y is >= 22 and <= 42 ||
                x is >= 51 and <= 70 && y is >= 16 and <= 40;
            terrain[y * width + x] = barrier || island ? (byte)2 : mud ? (byte)1 : (byte)0;
        }

        string[] names = ["small", "medium", "heavy"];
        BodyShape[] bodies = [BodyShape.Circle(256), BodyShape.Circle(512), BodyShape.Box(1024, 1024)];
        int[] groundSpeed = [1024, 896, 768], mudSpeed = [768, 640, 384], mudCost = [1400, 1750, 2400];
        var types = names.Select((id, i) => new UnitDefinition(id, 100, body: bodies[i], locomotor: new(id,
            [new(true, true, groundSpeed[i], 1024), new(true, true, mudSpeed[i], mudCost[i]), TerrainRule.Blocked],
            bodies[i]))).ToArray();
        var grid = new NavigationGrid(width, height, terrain: terrain);
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var ids = new EntityId[72];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = world.AddInitialUnit(i % types.Length, Center(grid, 4 + 3 * (i % 8), 33 + 3 * (i / 8)), 1);
        var goal = Center(grid, 79, 27);
        var legs = new List<Leg> { new("mixed", ids, 1, goal) };
        for (int i = 0; i < types.Length; i++)
            legs.Add(new(names[i], ids.Where((_, j) => j % types.Length == i).ToArray(), 1, goal));
        return new(world, types, 1280, Gate(grid, 39, 49, 27, 34), [Move(legs[0], 1)], legs.ToArray());
    }

    private static Scenario Bridge(bool twoWay, int workers, bool reverseJobs, bool mapBridge)
    {
        var grid = Barrier(82, 58, 1024, 32, 49, 27, 30);
        UnitDefinition[] types = [new("unit", 100, body: BodyShape.Circle(384))];
        var world = CreateBridgeWorld(grid, ref types, workers, reverseJobs, mapBridge, 32, 49, 27, 30);
        int groupCount = twoWay ? 4 : 2;
        var legs = new Leg[groupCount];
        for (int g = 0; g < groupCount; g++)
        {
            var goal = Center(grid, g < 2 ? 66 : 15, g % 2 == 0 ? 17 : 41);
            legs[g] = new(g < 2 ? $"eastbound-{g + 1}" : $"westbound-{g - 1}", new EntityId[20], 1, goal);
        }
        for (int i = 0; i < legs[0].Members.Length; i++)
        for (int g = 0; g < groupCount; g++)
        {
            int x = (g < 2 ? 9 : 59) + 2 * (i % 5);
            int y = (g % 2 == 0 ? 17 : 35) + 2 * (i / 5);
            legs[g].Members[i] = world.AddInitialUnit(0, Center(grid, x, y), 1);
        }
        return new(world, types, 1280, Gate(grid, 32, 49, 27, 30), legs.Select((leg, i) => Move(leg, i + 1)).ToArray(), legs);
    }

    private static Scenario LateBridgeWave(bool repeated, int workers, bool reverseJobs, bool mapBridge)
    {
        var grid = Barrier(82, 58, 1024, 32, 49, 27, 30);
        UnitDefinition[] types = [new("unit", 100, body: BodyShape.Circle(384))];
        var world = CreateBridgeWorld(grid, ref types, workers, reverseJobs, mapBridge, 32, 49, 27, 30);
        var legs = new Leg[repeated ? 6 : 4];
        for (int group = 0; group < 3; group++)
        {
            var members = new EntityId[24];
            int row = 14 + 12 * group;
            for (int i = 0; i < members.Length; i++)
                members[i] = world.AddInitialUnit(0, Center(grid, 6 + 2 * (i % 6), row + 2 * (i / 6)), 1);
            legs[group] = new($"eastbound-{group + 1}", members, 1, Center(grid, 70, row + 3));
        }
        var late = new EntityId[12];
        for (int i = 0; i < late.Length; i++)
            late[i] = world.AddInitialUnit(0, Center(grid, 60 + 2 * (i % 3), 24 + 2 * (i / 3)), 1);
        legs[3] = new("late-westbound", late, 115, Center(grid, 8, 27));
        if (repeated)
        {
            for (int wave = 0; wave < 2; wave++)
            {
                var members = new EntityId[8];
                int row = wave == 0 ? 6 : 50;
                for (int i = 0; i < members.Length; i++)
                    members[i] = world.AddInitialUnit(0, Center(grid, 60 + 2 * (i % 4), row + 2 * (i / 4)), 1);
                legs[4 + wave] = new($"late-westbound-{wave + 2}", members, 350 + 300 * wave, Center(grid, 8, row));
            }
        }
        return new(world, types, 2000, Gate(grid, 32, 49, 27, 30), legs.Select((leg, i) => Move(leg, i + 1)).ToArray(), legs,
            LateWaveCount: repeated ? 3 : 1);
    }

    private static Scenario Base(string name, int workers, bool reverseJobs)
    {
        bool withGuards = name != "base-clear";
        var grid = Barrier(78, 38, 1024, 16, 56, 17, 18, name != "base-blocked" ? (29, 35) : null,
            name == "base-detour");
        UnitDefinition[] types = [new("unit", 100), new("guard", 100)];
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var guards = withGuards ? new EntityId[5] : [];
        for (int i = 0; i < guards.Length; i++)
            guards[i] = world.AddInitialUnit(1, Center(grid, 31 + i * 2, 17), 1);
        var members = new EntityId[32];
        for (int i = 0; i < members.Length; i++)
            members[i] = world.AddInitialUnit(0, Center(grid, 4 + i % 8, 15 + i / 8), 1);
        var leg = new Leg("through-base", members, 1, Center(grid, 66, 17));
        var alley = Gate(grid, 16, 56, 17, 18);
        WorldBox? bypass = name == "base-blocked" ? null : new(alley.Left, 29 * grid.CellSize, alley.Right, 35 * grid.CellSize);
        return new(world, types, 1280, alley, [Move(leg, 1)], [leg], new(alley.Left, alley.Right, guards), Bypass: bypass);
    }

    private static Scenario Supply(string name, int workers, bool reverseJobs)
    {
        const int cellSize = 1536;
        int mainStart = name == "supply-wide" ? 16 : 19;
        int mainEnd = name == "supply-wide" ? 23 : 20;
        var grid = Barrier(64, 42, cellSize, 23, 37, mainStart, mainEnd, (30, 34), name == "supply-detour");
        var dock = new FootprintDefinition(2, 2,
            [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))], cellSize);
        UnitDefinition[] types =
        [
            new("truck", 100, body: BodyShape.Box(320, 384), supply: new(SupplyRole.Truck, 24),
                abilities: [new("harvest", "", AutoCast: true, Kind: AbilityKind.Harvest)]),
            new("unit", 100),
            new("depot", 100, movable: false, footprint: dock, supply: new(SupplyRole.Depot)),
            new("mine", 100, movable: false, footprint: dock, destruction: DestructionPolicy.Neutralize,
                supply: new(SupplyRole.Mine, 100000))
        ];
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var depot = world.AddInitialUnit(2, new(15 * cellSize, 20 * cellSize), 1);
        EntityId[] mines =
        [
            world.AddInitialUnit(3, new(48 * cellSize, 18 * cellSize)),
            world.AddInitialUnit(3, new(48 * cellSize, 21 * cellSize))
        ];

        int fleetPerMine = name == "supply-light" ? 1 : 12;
        EntityId[][] trucks = [new EntityId[fleetPerMine], new EntityId[fleetPerMine]];
        for (int i = 0; i < fleetPerMine; i++)
        for (int m = 0; m < mines.Length; m++)
        {
            var start = i < 5 ? Center(grid, 50 + i * 2, 18 + m * 3) : Center(grid, 5 + i - 5, 15 + m * 7);
            trucks[m][i] = world.AddInitialUnit(0, start, 1);
        }
        var commands = new List<WorldCommand>();
        for (int i = 0; i < mines.Length; i++)
            commands.Add(new(1, 0, i + 1, CommandKind.UseAbility, TargetEntity: mines[i], Recipients: new EntitySet(trucks[i]), Action: "harvest"));
        commands.Add(new(1, 0, 3, CommandKind.UseAbility, TargetEntity: depot, Recipients: new EntitySet(trucks.SelectMany(t => t)), Action: "harvest"));

        var legs = new List<Leg>();
        if (name is not ("supply-light" or "supply-only"))
        {
            var west = new EntityId[16];
            var east = new EntityId[16];
            for (int i = 0; i < west.Length; i++)
            {
                west[i] = world.AddInitialUnit(1, Center(grid, 8 + 2 * (i % 4), 8 + 2 * (i / 4)), 1);
                east[i] = world.AddInitialUnit(1, Center(grid, 53 + 2 * (i % 4), 25 + 2 * (i / 4)), 1);
            }
            int[] dates = [24, 800, 1576];
            for (int i = 0; i < dates.Length; i++)
            {
                int end = i + 1 < dates.Length ? dates[i + 1] - 1 : int.MaxValue;
                var westYard = Center(grid, 10, 10);
                var eastYard = Center(grid, 56, 29);
                legs.Add(new($"convoy-west-{i + 1}", west, dates[i], i % 2 == 0 ? eastYard : westYard, end));
                legs.Add(new($"convoy-east-{i + 1}", east, dates[i], i % 2 == 0 ? westYard : eastYard, end));
            }
            commands.AddRange(legs.Select((leg, i) => Move(leg, i + 4)));
        }
        return new(world, types, StandardSupplyTicks, Gate(grid, 23, 37, mainStart, mainEnd), commands.ToArray(), legs.ToArray(),
            Supply: new(depot, mines, trucks));
    }

    private static WorldCommand Move(Leg leg, int sequence) =>
        new(leg.Tick, 0, sequence, CommandKind.MoveGroup, Position: leg.Goal, Recipients: new EntitySet(leg.Members));

    private static SimulationWorld CreateWorld(NavigationGrid grid, UnitDefinition[] types, int workers, bool reverseJobs) =>
        new(types, grid.Width * grid.CellSize, grid.Height * grid.CellSize, speedPerTick: 384, navigationGrid: grid,
            navigationWorkers: workers, reverseNavigationJobs: reverseJobs, players: [new(1, "Allied", 0)]);

    private static SimulationWorld CreateBridgeWorld(NavigationGrid grid, ref UnitDefinition[] types, int workers,
        bool reverseJobs, bool mapBridge, int left, int right, int top, int bottom)
    {
        if (!mapBridge) return CreateWorld(grid, types, workers, reverseJobs);
        types = [.. types, new("bridge-control", 100, movable: false, body: BodyShape.None)];
        var blocked = Barrier(grid.Width, grid.Height, grid.CellSize, left, right, 0, 0);
        var world = CreateWorld(blocked, types, workers, reverseJobs);
        var anchor = world.AddInitialUnit(types.Length - 1, Center(blocked, left - 1, top));
        var deck = from y in Enumerable.Range(top, bottom - top)
                   from x in Enumerable.Range(left, right - left)
                   select new GridCell(x, y);
        world.AddInitialBridge(anchor, deck);
        return world;
    }

    private static WorldPosition Center(NavigationGrid grid, int x, int y) =>
        new(x * grid.CellSize + grid.CellSize / 2, y * grid.CellSize + grid.CellSize / 2);

    private static Passage Gate(NavigationGrid grid, int left, int right, int mainStart, int mainEnd) =>
        new(left * grid.CellSize, right * grid.CellSize, (left + right + 1) / 2 * grid.CellSize,
            mainStart * grid.CellSize, mainEnd * grid.CellSize);

    private static NavigationGrid Barrier(int width, int height, int cellSize, int left, int right,
        int mainStart, int mainEnd, (int Start, int End)? bypass = null, bool closeMain = false)
    {
        var blocked = new List<GridCell>();
        for (int y = 0; y < height; y++)
        for (int x = left; x < right; x++)
        {
            bool main = y >= mainStart && y < mainEnd && (!closeMain || x != left + 4);
            bool alternate = bypass is { } other && y >= other.Start && y < other.End;
            if (!main && !alternate) blocked.Add(new(x, y));
        }
        return new(width, height, blocked, cellSize);
    }
}
