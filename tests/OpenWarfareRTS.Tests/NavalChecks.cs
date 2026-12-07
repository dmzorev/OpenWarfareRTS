using OpenWarfareRTS.Core;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class NavalChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Naval: lake fleet, water-only movement, amphibious landing and shipyard launch", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            manifest.LoadModels().ValidateUnits(catalog);
            var fleet = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath));
            using var world = fleet.CreateWorld();
            var initial = Poses(world).Where(p => p.Presentation.Owner == 1)
                .ToDictionary(p => catalog.Units[p.UnitType].Id, StringComparer.Ordinal);
            NavigationChecks.Check(initial.Count == 9, "The lake fixture is missing a ship or the shipyard.");
            var ship = initial["escort-corvette"];
            var ferry = initial["bow-ramp-ferry"];
            var shuttle = initial["stern-ramp-shuttle"];
            var yard = initial["naval-shipyard"];
            var yardType = catalog.Units[yard.UnitType];
            var grid = fleet.Map.Grid;
            byte water = catalog.Locomotion!.TerrainIndex("water");

            WorldPosition Cell(int x, int y) => grid.Center(grid.Index(new(x, y)));
            var dry = Cell(34, 30);
            var shuttleGoal = Cell(34, 32);
            var lake = Cell(52, 36);
            NavigationChecks.Check(yardType.Footprint!.AllowsConstruction(grid, yard.Current, yardType.Locomotor) &&
                !yardType.Footprint.AllowsConstruction(grid, new(24 * 1024, 17 * 1024), yardType.Locomotor),
                "A shipyard must be buildable on water and rejected on land.");
            var shipType = catalog.Units[ship.UnitType];
            NavigationChecks.Check(shipType.Locomotor.RuleAt(grid, lake).CanStop &&
                !shipType.Locomotor.RuleAt(grid, dry).Traverse,
                "The naval profile must stop on water and reject land.");

            world.Step([
                new(1, 1, 1, CommandKind.Move, ship.Id, Position: lake),
                new(1, 1, 2, CommandKind.Move, ferry.Id, Position: dry),
                new(1, 1, 3, CommandKind.EnqueueTask, yard.Id, Action: "escort"),
                new(1, 1, 4, CommandKind.Move, shuttle.Id, Position: shuttleGoal),
            ]);
            NavigationChecks.Check((Poses(world).Single(p => p.Id == yard.Id).Presentation.States & yardType.StateMask("working")) != 0,
                "The shipyard did not enter its working pose while producing a ship.");
            for (int i = 0; i < 145; i++) world.Step();
            NavigationChecks.Check(Poses(world).Single(p => p.Id == ship.Id).Current == lake, "The corvette did not reach its water goal.");
            NavigationChecks.Check(Poses(world).Single(p => p.Id == ferry.Id).Current == dry, "The ferry did not move from the lake onto the bank.");

            world.Step([new(world.Tick + 1, 1, 5, CommandKind.Move, ship.Id, Position: dry)]);
            for (int i = 0; i < 220; i++)
            {
                world.Step();
                NavigationChecks.Check(grid.TerrainAt(Poses(world).Single(p => p.Id == ship.Id).Current) == water,
                    "The corvette entered land when given a land target.");
            }
            var launched = Poses(world).Where(p => p.UnitType == ship.UnitType && p.Id != ship.Id).ToArray();
            NavigationChecks.Check(Poses(world).Single(p => p.Id == shuttle.Id).Current == shuttleGoal,
                "The stern-ramp shuttle did not move from the lake onto the bank.");
            NavigationChecks.Check(launched.Length == 1 && grid.TerrainAt(launched[0].Current) == water,
                "The shipyard did not launch its queued corvette onto water.");
        });
    }
}
