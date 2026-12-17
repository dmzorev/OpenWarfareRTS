using OpenWarfareRTS.Core;
using OpenWarfareRTS.Samples;

internal static partial class LocalNavigationBenchmark
{
    private static readonly string[] Cases =
    [
        "mixed-terrain", "bridge-one-way", "bridge-head-on", "bridge-late-wave", "bridge-repeated-waves",
        "base-clear", "base-blocked", "base-bypass", "base-detour", "base-hold",
        "supply-light", "supply-only", "supply-traffic", "supply-detour", "supply-wide", "supply-three",
        "crossing-simultaneous", "crossing-staggered", "crossing-parallel",
        "merge-minority-alone", "merge-main-alone", "merge-competing",
        "exit-clear", "exit-spillback", "passing-no-bay", "passing-bay", "passing-bay-scripted"
    ];

    private static readonly Dictionary<string, int> DetourShifts = new()
    {
        ["supply-detour-32"] = -32, ["supply-detour-16"] = -16, ["supply-detour"] = 0,
        ["supply-detour+16"] = 16, ["supply-detour+32"] = 32
    };

    private static readonly string[] ReliefCases =
        ["stone-3d", "stone-flat", "stone-no-drive", "river-3d", "river-flat", "river-no-drive",
         "river-head-on-3d", "river-head-on-flat", "river-head-on-no-drive", "river-head-on-unmanaged",
         "stone-rows", "river-rows", "river-return"];
    private static readonly Dictionary<string, ReliefNavigationScenario.StoneRun> StoneCases =
        ReliefNavigationScenario.StoneRuns.ToDictionary(run => run.Name);

    private sealed record Leg(string Name, EntityId[] Members, int Tick, WorldPosition Goal, int Until = int.MaxValue);
    private sealed record Passage(int Left, int Right, int X, int MainMinY, int MainMaxY, int RotatedWidth = 0)
    {
        // Report all crossings in the original road coordinates, including the rotated fixture.
        public WorldPosition Project(WorldPosition p) => RotatedWidth == 0 ? p : new(p.Y, RotatedWidth - p.X);
    }
    private sealed record GuardLine(int Left, int Right, EntityId[] Members);
    private sealed record Logistics(EntityId Depot, EntityId[] Mines, EntityId[][] TrucksByMine);
    private sealed record Scenario(SimulationWorld World, UnitDefinition[] Types, int Ticks, Passage Passage,
        WorldCommand[] Commands, Leg[] Legs, GuardLine? Guards = null, Logistics? Supply = null,
        EntityId ExitBlocker = default, int LateWaveCount = 0, WorldBox? Bypass = null, EntityId Bridge = default);

    private static Scenario Create(string name, int workers, bool reverseJobs, bool mapBridge = false) => name switch
    {
        _ when StoneCases.TryGetValue(name, out var run) => Relief(name, workers, reverseJobs, run),
        _ when ReliefCases.Contains(name) => Relief(name, workers, reverseJobs),
        "mixed-terrain" => Mixed(workers, reverseJobs),
        "bridge-one-way" or "bridge-head-on" => Bridge(name == "bridge-head-on", workers, reverseJobs, mapBridge),
        "bridge-late-wave" or "bridge-repeated-waves" => LateBridgeWave(name == "bridge-repeated-waves", workers, reverseJobs, mapBridge),
        "base-clear" or "base-blocked" or "base-bypass" or "base-detour" or "base-hold" => Base(name, workers, reverseJobs),
        _ when DetourShifts.TryGetValue(name, out var shift) => Supply("supply-detour", workers, reverseJobs, shift),
        "supply-light" or "supply-only" or "supply-traffic" or "supply-wide" or "supply-three" => Supply(name, workers, reverseJobs),
        "crossing-simultaneous" or "crossing-staggered" => Crossing(name == "crossing-staggered", workers, reverseJobs),
        "crossing-parallel" => ParallelTraffic(workers, reverseJobs),
        "merge-minority-alone" or "merge-main-alone" or "merge-competing" => Merge(name, workers, reverseJobs),
        "exit-clear" or "exit-spillback" => Exit(name == "exit-spillback", workers, reverseJobs, mapBridge),
        "passing-no-bay" or "passing-bay" or "passing-bay-scripted" => Passing(name, workers, reverseJobs),
        _ => throw new ArgumentException($"Unknown local navigation case '{name}'. Cases: {string.Join(", ", Cases)}, supply-shifts, {string.Join(", ", LayoutModes.Keys)}, map-bridges, relief, stone-game, stone-sweep, stone-immediate, stone-retreat, stone-refill, stone-recovery, stone-chain, stone-local, stone-repeat, stone-row, stone-cancel, stone-resume, stone-waves, stone-window, stone-irregular, stone-reactive, stone-stress, stone-stress-reactive, stone-local-side, {string.Join(", ", ReliefCases)}.")
    };

    private static Scenario Relief(string name, int workers, bool reverse, ReliefNavigationScenario.StoneRun? stone = null, int trafficSpeed = 0)
    {
        bool river = name.StartsWith("river-", StringComparison.Ordinal);
        var f = ReliefNavigationScenario.Create(river, name.EndsWith("-flat", StringComparison.Ordinal),
            !name.EndsWith("-no-drive", StringComparison.Ordinal), name.Contains("head-on") || name == "river-return", workers, reverse, stone, trafficSpeed);
        var grid = f.World.NavigationGrid!;
        var passage = f.Deck is { } deck ? Gate(grid, deck.X, deck.X + deck.Columns, deck.Y, deck.Y + deck.Rows)
            : Gate(grid, 23, 34, 9, 14);
        var legs = f.Groups.Select((ids, i) => new Leg(f.Moves[i].Position.X >= passage.X ? "east" : "west", ids, 1, f.Moves[i].Position)).ToArray();
        if (name == "river-return")
        {
            var back = legs.Select((leg, i) => new Leg("return-" + legs[1 - i].Name, leg.Members, 2001, legs[1 - i].Goal)).ToArray();
            return new(f.World, f.Types, 5000, passage,
                [.. f.Moves, .. back.Select((leg, i) => f.Moves[i] with { Tick = leg.Tick, Sequence = 3 + i, Position = leg.Goal })],
                [.. legs.Select(leg => leg with { Until = 2000 }), .. back], Bridge: f.Bridge);
        }
        return new(f.World, f.Types, stone.HasValue ? 6000 : 2000, passage, f.Moves, legs, Bridge: f.Bridge);
    }

    private static Scenario Mixed(int workers, bool reverseJobs)
    {
        var fixture = MixedTerrainScenario.Create(workers, reverseJobs);
        var (world, types, ids, move) = fixture;
        var goal = MixedTerrainScenario.Goal;
        var legs = new List<Leg> { new("mixed", ids, 1, goal) };
        for (int i = 0; i < types.Length; i++)
            legs.Add(new(types[i].Id, ids.Where((_, j) => j % types.Length == i).ToArray(), 1, goal));
        return new(world, types, 1280, Gate(world.NavigationGrid!, 39, 49, 27, 34), [move], legs.ToArray());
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
        bool hasBypass = name is not ("base-blocked" or "base-hold");
        var grid = Barrier(78, 38, 1024, 16, 56, 17, 18, hasBypass ? (29, 35) : null,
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
        WorldBox? bypass = hasBypass ? new(alley.Left, 29 * grid.CellSize, alley.Right, 35 * grid.CellSize) : null;
        WorldCommand[] orders = name == "base-hold"
            ? [Move(leg, 1), new(1, 0, 2, CommandKind.HoldPosition, Recipients: new(guards)),
                new(161, 0, 3, CommandKind.Stop, Recipients: new(guards))]
            : [Move(leg, 1)];
        return new(world, types, 1280, alley, orders, [leg], new(alley.Left, alley.Right, guards), Bypass: bypass);
    }

    private static Scenario Supply(string name, int workers, bool reverseJobs, int shift = 0, SupplyLayout? layout = null)
    {
        const int cellSize = 1536;
        int mainStart = name == "supply-wide" ? 16 : 19;
        int mainEnd = name == "supply-wide" ? 23 : 20;
        var road = layout?.Road ?? new Road("lower");
        var grid = Barrier(64, 42, cellSize, 23, road.End, mainStart, mainEnd, (road.Low, road.High),
            name == "supply-detour" && !road.MainOpen, road.Rotate);
        WorldPosition Site(int x, int y) => road.Rotate ? new((42 - y) * cellSize, x * cellSize) : new(x * cellSize, y * cellSize);
        WorldPosition Cell(int x, int y) => road.Rotate ? Center(grid, 41 - y, x) : Center(grid, x, y);
        var truckBody = road.Rotate ? BodyShape.Box(384, 320) : BodyShape.Box(320, 384);
        var dock = new FootprintDefinition(2, 2,
            [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))], cellSize);
        UnitDefinition[] types =
        [
            new("truck", 100, body: truckBody, supply: new(SupplyRole.Truck, 24),
                abilities: [new("harvest", "", AutoCast: true, Kind: AbilityKind.Harvest)]),
            new("unit", 100),
            new("depot", 100, movable: false, footprint: dock, supply: new(SupplyRole.Depot)),
            new("mine", 100, movable: false, footprint: dock, destruction: DestructionPolicy.Neutralize,
                supply: new(SupplyRole.Mine, 100000))
        ];
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var location = layout?.Depot ?? new GridCell(15, 20);
        var depot = world.AddInitialUnit(2, Site(location.X, location.Y), 1);
        EntityId[] mines =
        [
            world.AddInitialUnit(3, Site(48, 18)),
            world.AddInitialUnit(3, Site(48, 21))
        ];

        if (name == "supply-three")
            mines = [.. mines, world.AddInitialUnit(3, Site(48, 24))];
        int fleetPerMine = layout?.Trucks / 2 ?? (name == "supply-light" ? 1 : name == "supply-three" ? 8 : 12);
        EntityId[][] trucks = mines.Select(_ => new EntityId[fleetPerMine]).ToArray();
        for (int i = 0; i < fleetPerMine; i++)
        for (int m = 0; m < mines.Length; m++)
        {
            var start = i < 5 ? Cell(50 + i * 2, 18 + m * 3) : Cell(i, 15 + m * 7);
            trucks[m][i] = world.AddInitialUnit(0, start, 1);
        }
        var commands = new List<WorldCommand>();
        for (int i = 0; i < mines.Length; i++)
            commands.Add(new(1, 0, i + 1, CommandKind.UseAbility, TargetEntity: mines[i], Recipients: new EntitySet(trucks[i]), Action: "harvest"));
        commands.Add(new(1, 0, mines.Length + 1, CommandKind.UseAbility, TargetEntity: depot, Recipients: new EntitySet(trucks.SelectMany(t => t)), Action: "harvest"));

        var legs = new List<Leg>();
        if (name is not ("supply-light" or "supply-only" or "supply-three"))
        {
            var west = new EntityId[16];
            var east = new EntityId[16];
            for (int i = 0; i < west.Length; i++)
            {
                west[i] = world.AddInitialUnit(1, Cell(8 + 2 * (i % 4), 8 + 2 * (i / 4)), 1);
                east[i] = world.AddInitialUnit(1, Cell(53 + 2 * (i % 4), 25 + 2 * (i / 4)), 1);
            }
            int[] dates = [24, 800 + shift, 1576 + shift];
            for (int i = 0; i < dates.Length; i++)
            {
                int end = i + 1 < dates.Length ? dates[i + 1] - 1 : int.MaxValue;
                var westYard = Cell(10, 10);
                var eastYard = Cell(56, 29);
                legs.Add(new($"convoy-west-{i + 1}", west, dates[i], i % 2 == 0 ? eastYard : westYard, end));
                legs.Add(new($"convoy-east-{i + 1}", east, dates[i], i % 2 == 0 ? westYard : eastYard, end));
            }
            commands.AddRange(legs.Select((leg, i) => Move(leg, i + 4)));
        }
        var passage = Gate(grid, 23, road.End, mainStart, mainEnd) with { RotatedWidth = road.Rotate ? grid.Width * cellSize : 0 };
        return new(world, types, StandardSupplyTicks, passage, commands.ToArray(), legs.ToArray(),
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
        int mainStart, int mainEnd, (int Start, int End)? bypass = null, bool closeMain = false, bool rotate = false)
    {
        var blocked = new List<GridCell>();
        for (int y = 0; y < height; y++)
        for (int x = left; x < right; x++)
        {
            bool main = y >= mainStart && y < mainEnd && (!closeMain || x != left + 4);
            bool alternate = bypass is { } other && y >= other.Start && y < other.End;
            if (!main && !alternate) blocked.Add(rotate ? new(height - 1 - y, x) : new(x, y));
        }
        return rotate ? new(height, width, blocked, cellSize) : new(width, height, blocked, cellSize);
    }
}
