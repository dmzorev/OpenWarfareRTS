using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    private static Scenario Crossing(bool staggered, int workers, bool reverseJobs)
    {
        var grid = new NavigationGrid(57, 41);
        UnitDefinition[] types = [new("north-start", 100), new("south-start", 100)];
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var legs = new Leg[2];
        for (int group = 0; group < legs.Length; group++)
        {
            int startRow = group == 0 ? 10 : 28;
            var members = new EntityId[12];
            for (int i = 0; i < members.Length; i++)
                members[i] = world.AddInitialUnit(group, Center(grid, 5 + 2 * (i % 4), startRow + i / 4), 1);
            legs[group] = new(types[group].Id, members, staggered && group == 1 ? 145 : 1,
                Center(grid, 46, group == 0 ? 29 : 11));
        }
        return new(world, types, 480, Gate(grid, 25, 32, 16, 25),
            legs.Select((leg, i) => Move(leg, i + 1)).ToArray(), legs);
    }

    private static Scenario ParallelTraffic(int workers, bool reverseJobs)
    {
        var grid = new NavigationGrid(31, 15);
        UnitDefinition[] types = [new("north-lane", 100), new("south-lane", 100)];
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var legs = new Leg[types.Length];
        var commands = new WorldCommand[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            int y = Center(grid, 4, 7).Y + (i == 0 ? -300 : 300);
            var unit = world.AddInitialUnit(i, new(Center(grid, 4, 7).X, y), 1);
            var goal = new WorldPosition(Center(grid, 25, 7).X, y);
            legs[i] = new(types[i].Id, [unit], 1, goal);
            commands[i] = new(1, 0, i + 1, CommandKind.Move, unit, goal);
        }
        return new(world, types, 160, Gate(grid, 12, 18, 7, 8), commands, legs);
    }

    private static Scenario Merge(string name, int workers, bool reverseJobs)
    {
        var grid = Barrier(63, 38, 1024, 20, 35, 17, 18);
        UnitDefinition[] types = [new("side-flow", 100), new("main-flow", 100)];
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var side = new EntityId[4];
        for (int i = 0; i < side.Length; i++)
            side[i] = world.AddInitialUnit(0, Center(grid, 15 + i % 2, 23 + i / 2), 1);
        var legs = new List<Leg>();
        if (name != "merge-main-alone") legs.Add(new("side", side, 55, Center(grid, 52, 26)));
        if (name != "merge-minority-alone")
        {
            for (int wave = 0; wave < 5; wave++)
            {
                var members = new EntityId[8];
                for (int i = 0; i < members.Length; i++)
                    members[i] = world.AddInitialUnit(1, Center(grid, 9 + 3 * (wave % 3) + i % 2,
                        6 + 5 * (wave / 3) + i / 2), 1);
                legs.Add(new($"main-{wave + 1}", members, 1 + 25 * wave, Center(grid, 48 + 5 * (wave % 2), 5 + 5 * wave)));
            }
        }
        return new(world, types, 720, Gate(grid, 20, 35, 17, 18),
            legs.Select((leg, i) => Move(leg, i + 1)).ToArray(), legs.ToArray());
    }

    private static Scenario Exit(bool blocked, int workers, bool reverseJobs, bool mapBridge)
    {
        const int release = 260;
        var grid = Barrier(56, 34, 1536, 18, 37, 15, 16);
        var body = BodyShape.Box(320, 384);
        UnitDefinition[] types = [new("through-flow", 100, body: body), new("exit-actor", 100, body: body)];
        var world = CreateBridgeWorld(grid, ref types, workers, reverseJobs, mapBridge, 18, 37, 15, 16);
        var exitActor = world.AddInitialUnit(1, Center(grid, 42, 23), 1);
        var members = new EntityId[24];
        for (int i = 0; i < members.Length; i++)
            members[i] = world.AddInitialUnit(0, Center(grid, 5 + i % 6, 13 + i / 6), 1);
        var leg = new Leg("through", members, 72, Center(grid, 48, 15));
        var commands = new List<WorldCommand> { Move(leg, 2) };
        var legs = new List<Leg> { leg, leg with { Name = "through-before-release", Until = release - 1 } };
        if (blocked)
        {
            var parked = Center(grid, 33, 15);
            commands.Add(new(1, 0, 1, CommandKind.Move, exitActor, parked));
            commands.Add(new(release, 0, 3, CommandKind.Move, exitActor, Center(grid, 42, 23)));
            legs.Add(new("parked-at-exit", [exitActor], 1, parked, Until: release - 1));
        }
        return new(world, types, 720, Gate(grid, 18, 37, 15, 16), commands.ToArray(), legs.ToArray(),
            ExitBlocker: blocked ? exitActor : default);
    }

    private static Scenario Passing(string name, int workers, bool reverseJobs)
    {
        const int size = 1536;
        bool bay = name != "passing-no-bay";
        bool scripted = name == "passing-bay-scripted";
        var blocked = new List<GridCell>();
        for (int x = 10; x < 34; x++)
        for (int y = 0; y < 25; y++)
            if (y != 12 && !(bay && x is >= 20 and <= 23 && y is >= 10 and <= 11))
                blocked.Add(new(x, y));
        var grid = new NavigationGrid(44, 25, blocked, size);
        var body = BodyShape.Box(320, 384);
        UnitDefinition[] types = [new("eastbound", 100, body: body), new("westbound", 100, body: body)];
        var world = CreateWorld(grid, types, workers, reverseJobs);
        var east = world.AddInitialUnit(0, Center(grid, 13, 12), 1);
        var west = world.AddInitialUnit(1, Center(grid, 30, 12), 1);
        Leg[] legs =
        [
            new("eastbound", [east], 1, Center(grid, 38, 12)),
            new("westbound", [west], 1, Center(grid, 5, 12))
        ];

        WorldCommand[] commands = scripted ?
            [
                new(1, 0, 1, CommandKind.Move, east, Center(grid, 21, 10)),
                new(65, 0, 2, CommandKind.Move, west, legs[1].Goal),
                new(145, 0, 3, CommandKind.Move, east, legs[0].Goal)
            ] :
            [
                new(1, 0, 1, CommandKind.Move, east, legs[0].Goal),
                new(1, 0, 2, CommandKind.Move, west, legs[1].Goal)
            ];
        if (scripted)
        {
            legs[0] = legs[0] with { Tick = 145 };
            legs[1] = legs[1] with { Tick = 65 };
        }
        return new(world, types, 576, Gate(grid, 10, 34, 12, 13), commands, legs);
    }
}
