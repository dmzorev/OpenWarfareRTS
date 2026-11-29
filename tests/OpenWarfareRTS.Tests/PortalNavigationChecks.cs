using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Navigation;
using static NavigationChecks;

internal static class PortalNavigationChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("PORTAL navigation: creation, destruction and ownership change global route state", () =>
        {
            const int size = 1024;
            var wall = Enumerable.Range(0, 18).Where(y => y < 15).Select(y => new GridCell(11, y)).ToArray();
            var grid = new NavigationGrid(28, 18, wall);
            var portal = new TransitDefinition("player-portals", TransitKind.Portal, TransitSpeedMode.Fixed, 8192);
            var footprint = new FootprintDefinition(2, 2,
                [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))]);
            UnitDefinition[] types =
            [
                new("scout", 100),
                new("gate", 100, ["idle"], movable: false, footprint: footprint, transit: portal)
            ];
            using var world = new SimulationWorld(types, 28 * size, 18 * size, speedPerTick: 1024,
                navigationGrid: grid, players: [new(1, "Blue"), new(2, "Red")]);
            var entry = world.AddInitialUnit(1, new(5 * size, 4 * size), 1);
            var scout = world.AddInitialUnit(0, new(5 * size, 8 * size), 1);
            var enemy = world.AddInitialUnit(0, new(5 * size, 10 * size), 2);
            var goal = new WorldPosition(23 * size, 8 * size);
            world.Step([Move(1, 1, scout, goal)]);
            Run(world, 2);
            NavigationChecks.Check(!Pose(world, scout).Transit.Active, "One portal endpoint was enough to transit");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Stop, scout)]);

            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: new(18 * size, 4 * size),
                UnitType: 1, Owner: 1)]);
            var exit = Poses(world).Single(p => p.UnitType == 1 && p.Presentation.Owner == 1 && p.Id != entry).Id;
            NavigationChecks.Check(world.TransitLinks(entry).Select(link => link.Endpoint).Contains(exit),
                "A dynamically created portal did not join the player's network");
            var globalLinks = world.GlobalTransitLinks(1, 0);
            NavigationChecks.Check(globalLinks.Length == 2 && globalLinks.All(link => link.Owner == 1) &&
                globalLinks.Any(link => link.EntryCell != link.ExitCell),
                "The live transit network did not produce global owner links");
            NavigationChecks.Check(world.GlobalTransitLinks(2).Length == 0, "Enemy global link view was not filtered");
            var global = ZoneGraph.Build(world.NavigationGrid!, NavigationBaselineScenario.Infantry.Locomotor,
                NavigationSizeClass.HalfCell, transitPortals: globalLinks.Select(link => link with { Cost = 1 }).ToArray(), owner: 1);
            var startCell = world.NavigationGrid!.CellAt(new(5 * size, 8 * size));
            var goalCell = world.NavigationGrid.CellAt(new(23 * size, 8 * size));
            bool globalFound = global.TryRoute(startCell, goalCell, out long globalCost, out _, out _);
            NavigationChecks.Check(globalFound && global.TransitHits > 0,
                "Live transit links were not usable in the global graph: " + globalCost);
            world.Step([new(world.Tick + 1, 0, 2, CommandKind.Stop, scout), Move(world.Tick + 1, 3, scout, goal)]);
            for (int i = 0; i < 30 && !Pose(world, scout).Transit.Active; i++) world.Step();
            NavigationChecks.Check(Pose(world, scout).Transit.Active,
                "The player's dynamically created portal was not selected");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Move, enemy, goal)]);
            Run(world, 40);
            NavigationChecks.Check(!Pose(world, enemy).Transit.Active, "An enemy used another player's portal");

            world.Step([new(world.Tick + 1, 0, 4, CommandKind.Destroy, exit)]);
            NavigationChecks.Check(world.TransitLinks(entry).Length == 0, "Destroyed portal stayed in the network");
            Run(world, 40);
            NavigationChecks.Check(!Pose(world, scout).Transit.Active, "A destroyed exit still completed the transit");

            world.Step([new(world.Tick + 1, 0, 5, CommandKind.Spawn, Position: new(18 * size, 4 * size),
                UnitType: 1, Owner: 1)]);
            var repaired = Poses(world).Single(p => p.UnitType == 1 && p.Presentation.Owner == 1 && p.Id != entry && p.Id != exit).Id;
            NavigationChecks.Check(world.TransitLinks(entry).Select(link => link.Endpoint).Contains(repaired),
                "A recreated portal did not rejoin the network");
            world.Step([new(world.Tick + 1, 0, 2, CommandKind.Stop, scout), Move(world.Tick + 1, 3, scout, goal)]);
            Run(world, 80);
            NavigationChecks.Check(Pose(world, scout).Current == goal, "Recreated portal did not restore the route");
        });
    }

    private static WorldCommand Move(long tick, int sequence, EntityId id, WorldPosition goal) =>
        new(tick, 0, sequence, CommandKind.Move, id, goal);

    private static void Run(SimulationWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++) world.Step();
    }

    private static EntityPose Pose(SimulationWorld world, EntityId id) =>
        Poses(world).Single(p => p.Id == id);
}
