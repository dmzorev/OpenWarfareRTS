using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class NavalChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Naval: engineers capture and build offshore oil platforms only in water", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var types = catalog.Units.ToList();
            int platform = types.FindIndex(unit => unit.Id == "offshore-oil-platform");
            int engineerType = types.FindIndex(unit => unit.Id == "construction-engineer");
            byte grass = catalog.Locomotion!.TerrainIndex("grass"), water = catalog.Locomotion.TerrainIndex("water");
            var grid = new NavigationGrid(32, 24, terrain: Enumerable.Range(0, 32 * 24).Select(i => i % 32 < 9 ? grass : water));
            using var world = new SimulationWorld(types, 32768, 24576, navigationGrid: grid, players: [new(1, "Blue", 5000)]);
            var engineer = world.AddInitialUnit(engineerType, Cell(5, 6), 1);
            var neutral = world.AddInitialUnit(platform, Cell(19, 6), 0);

            world.Step([new(1, 1, 1, CommandKind.CaptureTarget, engineer, TargetEntity: neutral)]);
            for (int i = 0; i < 510 && At(world, neutral).Presentation.Owner == 0; i++) world.Step();
            NavigationChecks.Check(At(world, neutral).Presentation.Owner == 1, "The engineer did not swim out and capture the platform.");
            for (int i = 0; i < 100; i++) world.Step();
            NavigationChecks.Check(Credits() == 5050, "The captured platform did not pay its owner.");

            foreach (var invalid in new[] { Cell(5, 15), Cell(9, 15) })
            {
                Build(invalid);
                NavigationChecks.Check(world.ConstructionProjectCount == 0 && world.Count == 2 && Credits() == 5050,
                    "A land or mixed-terrain platform site was accepted or charged.");
            }
            var site = Cell(20, 17);
            Build(site);
            for (int i = 0; i < 1000 && !Poses(world).Any(p => p.Current == site && p.UnitType == platform && !p.Construction.Active); i++) world.Step();
            NavigationChecks.Check(Poses(world).Any(p => p.Current == site && p.UnitType == platform && !p.Construction.Active && p.Presentation.Owner == 1),
                "The engineer did not finish the open-water platform.");

            void Build(WorldPosition point) => world.Step([new(world.Tick + 1, 1, 1, CommandKind.PlanConstruction, engineer, point, Action: "site-offshore-oil")]);
            long Credits()
            {
                var players = new PlayerPose[world.PlayerCount];
                world.CopyPlayers(players);
                return players.Single(p => p.Id == 1).Credits;
            }
        });

        test("Naval maps: starts, platforms and sea routes support five different match layouts", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var settings = manifest.Settings.Match;
            var platform = catalog.Units.Single(unit => unit.Id == "offshore-oil-platform");
            var ship = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            var tank = catalog.Units.Single(unit => unit.Id == "tank");
            int tankType = catalog.Units.ToList().IndexOf(tank);
            var mine = catalog.Units.Single(unit => unit.Id == "mine");
            var yard = catalog.Units.Single(unit => unit.Id == "naval-shipyard");
            var landingCraft = catalog.Units.Single(unit => unit.Id == "stern-ramp-shuttle");
            foreach (var (id, players, landRoute) in new[]
            {
                ("open-sea", 2, false), ("iron-archipelago", 4, false), ("broken-atoll", 2, false),
                ("twin-straits", 2, true), ("storm-bay", 2, true),
            })
            {
                var choice = settings.Maps.Single(choice => choice.Path == $"isometric/maps/{id}.mapsource.json");
                var input = manifest.Files.Read(choice.Path);
                var map = GameMap.Load(input, catalog);
                var source = MapSource.Read(input);
                var placements = source.Objects.Where(obj => obj.Type == platform.Id).ToArray();
                NavigationChecks.Check(map.Slots.Count == players && placements.Length >= players * 2 &&
                    placements.All(obj => obj.Owner == "neutral" && platform.Footprint!.AllowsConstruction(map.Grid, obj.Position, platform.Locomotor)),
                    $"{id}: missing starts or invalid offshore resources.");
                NavigationChecks.Check(source.Objects.Where(obj => obj.Type == mine.Id)
                    .All(obj => mine.Footprint!.AllowsConstruction(map.Grid, obj.Position, mine.Locomotor)),
                    $"{id}: a mine needs a flat dry site.");
                foreach (var startChoice in settings.StartingSets)
                {
                    var set = StartingSet.Load(manifest.Files.Read(startChoice.Path));
                    using var world = MapScenario.Prepare(map, set, map.Slots).CreateWorld();
                    NavigationChecks.Check(world.Count == source.Objects.Count + set.Units.Count * players,
                        $"{id}: the {set.Id} start did not place every actor.");
                }

                var grid = map.Grid;
                var seaGrid = map.WaterBridgeFloor ?? grid;
                var sea = new DestinationResolver(seaGrid, ship.Locomotor.WithBody(ship.Body));
                var setDefault = StartingSet.Load(manifest.Files.Read(settings.DefaultStartSet));
                var match = MapScenario.Prepare(map, setDefault, map.Slots);
                using var active = match.CreateWorld();
                var ground = new DestinationResolver(active.NavigationGrid!, tank.Locomotor.WithBody(tank.Body));
                var amphibious = new DestinationResolver(grid, landingCraft.Locomotor.WithBody(landingCraft.Body));
                var starts = map.Slots.Select(map.StartPosition).ToArray();
                var landAccess = starts.Select(start =>
                    Enumerable.Range(-4, 9).SelectMany(dx => Enumerable.Range(-4, 9).Select(dy => (dx, dy)))
                        .OrderBy(delta => delta.dx * delta.dx + delta.dy * delta.dy)
                        .Select(delta => start with { X = start.X + delta.dx * grid.CellSize, Y = start.Y + delta.dy * grid.CellSize })
                        .First(ground.CanStop)).ToArray();
                NavigationChecks.Check(grid.HasSlopedSurface && starts.All(start => start.Elevation > 0) &&
                    map.VisualIds.Contains("water-surface-shoal") && map.VisualIds.Contains("water-surface-trench"),
                    $"{id}: missing ramps, raised starts or seabed profiles.");
                int beaches = 0, cliffs = 0;
                (int X, int Y)[] directions = [(1, 0), (-1, 0), (0, 1), (0, -1)];
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        if (map.TerrainAt(x, y) != "water") continue;
                        int cell = grid.Index(new(x, y));
                        NavigationChecks.Check(seaGrid.SurfaceAt(cell).Elevation == 0,
                            $"{id}: the seabed profile changed navigable water height at ({x}, {y}).");
                        if (grid.SurfaceAt(cell).Elevation != 0) continue;
                        foreach (var (dx, dy) in directions)
                        {
                            int nx = x + dx, ny = y + dy;
                            if ((uint)nx >= grid.Width || (uint)ny >= grid.Height || map.TerrainAt(nx, ny) == "water") continue;
                            int bank = grid.Index(new(nx, ny));
                            if (grid.IsCliff(bank)) cliffs++;
                            else
                            {
                                int size = grid.CellSize, edgeX = Math.Max(x, nx) * size, edgeY = Math.Max(y, ny) * size;
                                NavigationChecks.Check(grid.SurfaceElevationAt(bank, edgeX, edgeY) == 0 &&
                                    grid.SurfaceElevationAt(bank, edgeX + Math.Abs(dy) * size, edgeY + Math.Abs(dx) * size) == 0,
                                    $"{id}: the landing at ({nx}, {ny}) steps across a height seam.");
                                beaches++;
                            }
                        }
                    }
                NavigationChecks.Check(beaches > 0 && cliffs > 0, $"{id}: missing beaches or cliffs.");
                var waterAccess = starts.Select(start => new CompactBuildingSiteSearch().Candidates(grid, start, yard)
                    .First(site => yard.Footprint!.AllowsConstruction(grid, site.Position, yard.Locomotor)).Position).ToArray();
                for (int i = 0; i < players; i++)
                {
                    NavigationChecks.Check(amphibious.CanReach(waterAccess[i], starts[i]), $"{id}: amphibious craft cannot reach start {map.Slots[i]}.");
                    for (int j = i + 1; j < players; j++)
                    {
                        NavigationChecks.Check(sea.CanReach(waterAccess[i], waterAccess[j]), $"{id}: heavy ships cannot travel between the starting coasts.");
                        NavigationChecks.Check(ground.CanReach(landAccess[i], landAccess[j]) == landRoute, $"{id}: wrong ground connectivity between starts.");
                    }
                }
                if (id == "broken-atoll")
                    NavigationChecks.Check(TerrainGeometry.Clear(seaGrid, Cell(50, 9), Cell(50, 47), ship.Body, ship.Locomotor),
                        "Heavy ships must fit through the gap between the islands.");
                if (id == "twin-straits")
                {
                    NavigationChecks.Check(match.Bridges.Count == 2, "The middle island needs two bridges.");
                    foreach (var (bridge, deck) in match.Bridges)
                    {
                        var north = Cell(deck.X + deck.Length / 2, deck.Y - 1);
                        var south = Cell(deck.X + deck.Length / 2, deck.Y + deck.Width);
                        NavigationChecks.Check(active.TryGetBridge(bridge, out bool open) && open &&
                            TerrainGeometry.Clear(seaGrid, north, south, ship.Body, ship.Locomotor),
                            "A bridge did not leave a navigable crossing below its deck.");
                    }
                }
                if (id == "storm-bay")
                {
                    var outerPlatforms = placements.Where(obj => obj.Id.StartsWith("outer-platform-", StringComparison.Ordinal)).ToArray();
                    NavigationChecks.Check(outerPlatforms.Length == 2 && outerPlatforms.All(obj =>
                        starts.Any(start => amphibious.CanReach(obj.Position, start))),
                        "A landing craft must be able to reach the outer platforms from land.");
                    var tunnels = Poses(active).Where(p => p.TransitEndpoint.Network == "bay-tunnels").ToArray();
                    NavigationChecks.Check(tunnels.Length == 2 && active.TransitLinks(tunnels[0].Id).Single().Endpoint == tunnels[1].Id,
                        "The two shore tunnel entrances must share a link.");
                    var entries = active.GlobalTransitLinks(unitType: tankType).Where(link => link.Network == "bay-tunnels").ToArray();
                    NavigationChecks.Check(entries.Length == 2 && entries.All(link =>
                        landAccess.Any(start => ground.CanReach(start, grid.Center(link.EntryCell)))),
                        "A tracked unit must be able to reach each tunnel from the road.");
                }
            }
        });

        test("Naval maps: a landing craft crosses from sea level to the plateau and back", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var match = MapScenario.Load(catalog, manifest.Files.Read, "isometric/maps/open-sea.mapsource.json");
            var grid = match.Map.Grid;
            int craftType = catalog.Units.ToList().FindIndex(unit => unit.Id == "stern-ramp-shuttle");
            var craft = catalog.Units[craftType];
            var water = Cell(37, 20);
            var crest = Cell(20, 20);
            crest = crest with { Elevation = grid.SurfaceElevationAt(crest) };
            NavigationChecks.Check(!TerrainGeometry.Clear(grid, Cell(40, 40), Cell(30, 40), craft.Body, craft.Locomotor),
                "A landing craft had a direct route through the cliff beside the ramp.");

            using var world = match.CreateWorld();
            var shuttle = world.AddInitialUnit(craftType, water, 1);
            Move(crest);
            Move(water);

            void Move(WorldPosition goal)
            {
                world.Step([new(world.Tick + 1, 1, 1, CommandKind.Move, shuttle, goal)]);
                bool climbed = false;
                for (int tick = 0; tick < 650; tick++)
                {
                    var position = At(world, shuttle).Current;
                    climbed |= position.Elevation > 0 && position.Elevation < crest.Elevation;
                    if (position == goal) break;
                    world.Step();
                }
                NavigationChecks.Check(climbed && At(world, shuttle).Current == goal, $"The craft did not follow the ramp to {goal}.");
            }
        });

        test("Naval maps: skirmish AI launches ships and attacks under fog and along a coast", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var settings = manifest.Settings.Match;
            var aiSource = manifest.Files.Read(settings.AiConfig);
            foreach (var (id, fog) in new[] { ("open-sea", FogMode.Hidden), ("storm-bay", FogMode.Visible) })
            {
                string path = $"isometric/maps/{id}.mapsource.json";
                var match = MapScenario.Load(catalog, manifest.Files.Read, path, defaultStartSetPath: settings.DefaultStartSet);
                var profile = SkirmishAiCatalog.Load(aiSource, catalog, settings.AiProfileFor(path));
                using var world = match.CreateWorld(mechanics: new() { FogCellSize = fog == FogMode.Hidden ? 1024 : null, FogMode = fog });
                var ai = SkirmishAiScenario.Create(catalog, profile, match.Map, 2);
                bool crossed = false;
                SkirmishAiScenario.Run(world, ai, 3000, state =>
                {
                    if (crossed || state.Tick % 25 != 0) return;
                    crossed = Poses(state).Any(p => p.Presentation.Owner == 2 && p.Current.X < world.Width / 2 &&
                        p.Order.Kind == UnitActionKind.AttackMove && catalog.Units[p.UnitType].Locomotor.Id is "naval-corvette" or "naval-frigate" or "naval-destroyer");
                });
                NavigationChecks.Check(crossed, $"{id}: the fleet never advanced across the sea. {ai.Diagnostics}");
            }
        });

        test("Naval: lake patrols hold a stable course at the edge of guard range", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            using var world = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath)).CreateWorld();
            var lead = Poses(world).First(p => p.Presentation.Owner == 2 &&
                catalog.Units[p.UnitType].Id == "faceted-corvette");
            world.Step([new(1, 2, 1, CommandKind.Patrol, lead.Id, new(49 * 1024 + 512, 46 * 1024 + 512))]);
            var latestSteps = new Dictionary<EntityId, (long Tick, WorldPosition Start)>();
            int reversals = 0, turns = 0;
            for (int tick = 0; tick < 160; tick++)
            {
                world.Step();
                foreach (var pose in Poses(world))
                {
                    var unit = catalog.Units[pose.UnitType];
                    var drive = unit.Locomotor.Drive;
                    int rate = pose.Previous == pose.Current && drive.HasValue
                        ? drive.Value.PivotTurnRate : drive?.TurnRate ?? unit.Definition.Spatial!.TurnRate;
                    if (rate == 0 && !drive.HasValue) continue;
                    var a = pose.Presentation.PreviousBodyFacing;
                    var b = pose.Presentation.BodyFacing;
                    int turn = Math.Abs(((AirMovement.Heading(b.X, b.Y) - AirMovement.Heading(a.X, a.Y) + 512) & 1023) - 512);
                    NavigationChecks.Check(turn <= rate, "A hull exceeded its configured turn rate.");
                    if (turn != 0) turns++;
                    if (pose.Previous == pose.Current) continue;
                    if (unit.Id == "faceted-corvette" && latestSteps.TryGetValue(pose.Id, out var step) &&
                        step.Tick + 1 == world.Tick && step.Start == pose.Current) reversals++;
                    latestSteps[pose.Id] = (world.Tick, pose.Previous);
                }
            }
            NavigationChecks.Check(turns > 0 && reversals < 4,
                $"Expected active patrols without the pursuit/return cycle, got {reversals} immediate reversals.");
        });

        test("Naval: lake fleet, water-only movement, amphibious landing and shipyard launch", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            manifest.LoadModels().ValidateUnits(catalog);
            var fleet = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath));
            using var world = fleet.CreateWorld();
            var initial = Poses(world).Where(p => p.Presentation.Owner == 1)
                .ToDictionary(p => catalog.Units[p.UnitType].Id, StringComparer.Ordinal);
            NavigationChecks.Check(initial.Count == 19 && initial.ContainsKey("cascade-cruiser") &&
                initial.ContainsKey("naval-engineering-catamaran") && initial.ContainsKey("offshore-oil-platform"),
                "The lake fixture is missing a fleet actor or the offshore platform.");
            NavigationChecks.Check(Poses(world).Count(p => p.Presentation.Owner == 2) == 6, "The lake fixture is missing hostile patrols.");
            var ship = initial["escort-corvette"];
            var ferry = initial["bow-ramp-ferry"];
            var shuttle = initial["stern-ramp-shuttle"];
            var yard = initial["naval-shipyard"];
            var catamaran = initial["naval-engineering-catamaran"];
            var yardType = catalog.Units[yard.UnitType];
            NavigationChecks.Check(yardType.Footprint is { Width: 4, Height: 4 } &&
                yardType.Products.Select(p => p.Unit).ToHashSet().SetEquals([
                    "stern-ramp-shuttle", "naval-kamikaze", "escort-corvette", "escort-frigate",
                    "faceted-frigate", "bastion-destroyer", "low-profile-submarine", "naval-engineering-catamaran", "cascade-cruiser"
                ]), "The scaled yard has the wrong footprint or build list.");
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
                new(1, 1, 3, CommandKind.EnqueueTask, yard.Id, Action: "engineer"),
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
            var launched = Poses(world).Where(p => p.UnitType == catamaran.UnitType && p.Id != catamaran.Id).ToArray();
            NavigationChecks.Check(Poses(world).Single(p => p.Id == shuttle.Id).Current == shuttleGoal,
                "The stern-ramp shuttle did not move from the lake onto the bank.");
            NavigationChecks.Check(launched.Length == 1 && grid.TerrainAt(launched[0].Current) == water,
                "The shipyard did not launch its queued engineering catamaran onto water.");

            var cruiser = initial["cascade-cruiser"];
            world.Step([new(world.Tick + 1, 1, 6, CommandKind.EnqueueTask, yard.Id, Action: "cruiser")]);
            EntityPose? newCruiser = null;
            for (int i = 0; i < 800 && newCruiser is null; i++)
            {
                world.Step();
                newCruiser = Poses(world).Where(p => p.UnitType == cruiser.UnitType && p.Id != cruiser.Id)
                    .Select(p => (EntityPose?)p).FirstOrDefault();
            }
            NavigationChecks.Check(newCruiser is { } built && grid.TerrainAt(built.Current) == water,
                "The shipyard did not launch a newly built Cascade onto water.");
        });

        test("Naval: engineering catamaran builds, repairs, captures and installs equipment with its drone", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            int Type(string id) => catalog.Units.ToList().FindIndex(unit => unit.Id == id);
            int catamaran = Type("naval-engineering-catamaran");
            int droneType = Type("naval-engineering-drone");
            int platform = Type("offshore-oil-platform");
            int destroyer = Type("bastion-destroyer");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            byte grass = catalog.Locomotion.TerrainIndex("grass");
            using var world = new SimulationWorld(catalog.Units, 32768, 24576,
                navigationGrid: new(32, 24, terrain: Enumerable.Range(0, 32 * 24)
                    .Select(i => i % 32 < 9 ? grass : water)), players: [new(1, "Blue", 10000)]);
            var host = world.AddInitialUnit(catamaran, Cell(13, 8), 1);
            var neutral = world.AddInitialUnit(platform, Cell(19, 8), 0);
            var ship = world.AddInitialMapUnit(destroyer, Cell(18, 14), 1, false, initialHealth: 580);

            world.Step();
            var drone = Poses(world).Single(p => p.DroneController == host && p.UnitType == droneType).Id;
            uint docked = catalog.Units[catamaran].StateMask("drone-docked");
            CheckDocked();
            int sequence = 0;
            void Order(CommandKind kind, EntityId target = default, string? action = null, WorldPosition at = default,
                EntityId actor = default) =>
                world.Step([new(world.Tick + 1, 1, ++sequence, kind, actor == default ? host : actor, at,
                    TargetEntity: target, Action: action)]);

            Order(CommandKind.CaptureTarget, neutral);
            Wait(() => At(world, neutral).Capture.Progress > 0, "capture progress");
            CheckWorking();
            Wait(() => At(world, neutral).Presentation.Owner == 1, "capture completion");

            Order(CommandKind.UseAbility, ship, "repair");
            Wait(() => world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == drone),
                "a repair beam from the drone");
            CheckWorking();
            Wait(() => At(world, ship).Health > 650, "repair progress");

            Order(CommandKind.StartUpgrade, ship, "bastion-sonar", actor: ship);
            Wait(() => At(world, ship).Upgrade.Work > 0, "automatically assigned upgrade progress");
            CheckWorking();
            Wait(() => catalog.Units[destroyer].HasEquipment("bastion-sonar", At(world, ship).Upgrade),
                "upgrade completion");

            var site = Cell(19, 19);
            Order(CommandKind.PlanConstruction, action: "site-offshore-oil", at: site);
            Wait(() => Poses(world).Any(p => p.UnitType == platform && p.Current == site && p.Construction.Work > 0),
                "platform construction progress");
            CheckWorking();
            Wait(() => Poses(world).Any(p => p.UnitType == platform && p.Current == site && !p.Construction.Active),
                "platform construction completion");
            Wait(() => At(world, drone).Carrier == host, "drone recovery");
            CheckDocked();

            void CheckDocked() => NavigationChecks.Check(At(world, drone).Carrier == host &&
                (At(world, host).Presentation.States & docked) != 0, "The parked drone pose was missing.");
            void CheckWorking() => NavigationChecks.Check(At(world, drone) is { Flight.Airborne: true, Carrier.Value: 0 } &&
                (At(world, host).Presentation.States & docked) == 0, "Work advanced without a launched drone.");
            void Wait(Func<bool> done, string description)
            {
                for (int i = 0; i < 1450 && !done(); i++) world.Step();
                NavigationChecks.Check(done(), $"The catamaran did not reach {description}: {At(world, host).Order} / {At(world, drone).Order}");
            }
        });

        test("Naval: a catamaran reaches remote drone jobs through a narrow channel", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            int hull = Type("naval-engineering-catamaran"), ship = Type("bastion-destroyer"), plant = Type("power-plant");
            int engineer = Type("construction-engineer");
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var site = new WorldPosition(8192, 8192);
            foreach (var (kind, auto) in new[]
            {
                (CommandKind.StartUpgrade, false), (CommandKind.StartUpgrade, true),
                (CommandKind.RepairTarget, false), (CommandKind.CaptureTarget, false),
                (CommandKind.PlanConstruction, false), (CommandKind.PlanConstruction, true)
            })
            {
                bool onWater = kind is CommandKind.StartUpgrade or CommandKind.RepairTarget;
                var start = Cell(auto ? 15 : 22, 10);
                SimulationWorld Create()
                {
                    var terrain = Enumerable.Range(0, 32 * 24).Select(cell =>
                        cell / 32 == 10 || onWater && cell % 32 is 7 or 8 && cell / 32 is 7 or 8 ? water : grass);
                    var world = new SimulationWorld(catalog.Units, 32768, 24576,
                        navigationGrid: new(32, 24, terrain: terrain), players: [new(1, "Blue", 10000)]);
                    world.AddInitialUnit(hull, start, 1);
                    if (kind == CommandKind.PlanConstruction && auto)
                        world.AddInitialUnit(engineer, Cell(7, 4), 1);
                    else if (kind != CommandKind.PlanConstruction)
                        world.AddInitialMapUnit(onWater ? ship : plant, site,
                            kind == CommandKind.CaptureTarget ? 0u : 1u, false,
                            initialHealth: kind == CommandKind.RepairTarget ? 580 : null);
                    return world;
                }

                using var world = Create();
                EntityId host = new(1), target = new(2);
                var commandTarget = kind == CommandKind.PlanConstruction ? default : target;
                string? action = kind == CommandKind.StartUpgrade ? "bastion-sonar" :
                    kind == CommandKind.PlanConstruction ? "site-power" : null;
                var order = new WorldCommand(1, 1, 1, kind, auto ? target : host, site,
                    TargetEntity: commandTarget, Action: action);
                if (auto && kind == CommandKind.PlanConstruction)
                    world.Step([order, new(1, 1, 2, CommandKind.SetAutoCast, target, Action: "build", Enabled: false),
                        new(1, 1, 3, CommandKind.Stop, target)]);
                else world.Step([order]);
                for (int tick = 0; tick < 100 && At(world, host).Current == start; tick++) world.Step();
                NavigationChecks.Check(At(world, host).Current != start, $"{kind} (auto={auto}) did not move toward the work area.");
                using var recovered = kind == CommandKind.StartUpgrade && !auto
                    ? SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create) : null;

                bool progressed = false;
                for (int tick = 0; tick < 800 && !progressed; tick++)
                {
                    world.Step();
                    recovered?.Step();
                    var worker = At(world, host);
                    NavigationChecks.Check(world.NavigationGrid!.TerrainAt(worker.Current) == water, "The catamaran left the channel.");
                    progressed = kind switch
                    {
                        CommandKind.StartUpgrade => At(world, target).Upgrade.Work > 0,
                        CommandKind.RepairTarget => At(world, target).Health > 580,
                        CommandKind.CaptureTarget => At(world, target).Capture.Progress > 0,
                        _ => Poses(world).Any(p => p.UnitType == plant && p.Current == site && p.Construction.Work > 0)
                    };
                }
                NavigationChecks.Check(progressed && Poses(world).Any(p => p.DroneController == host && p.Flight.Airborne),
                    $"{kind} (auto={auto}) did not make progress with a launched drone.");
                if (recovered is not null) NavigationChecks.Check(world.Report() == recovered.Report(), "Drone approach changed after restore.");
            }
            int Type(string id) => catalog.Units.ToList().FindIndex(unit => unit.Id == id);
        });

        test("Naval: catamaran AttackMove and Defend delegate repairs and honor stances and cancellation", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            int hull = catalog.Units.ToList().FindIndex(unit => unit.Id == "naval-engineering-catamaran");
            int ship = catalog.Units.ToList().FindIndex(unit => unit.Id == "stern-ramp-shuttle");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            EntityId host = new(1), ward = new(2);
            var start = Cell(5, 10);
            var destination = Cell(22, 10);
            const int damaged = 310;
            SimulationWorld Create()
            {
                var world = new SimulationWorld(catalog.Units, 28672, 20480,
                    navigationGrid: new(28, 20, terrain: Enumerable.Repeat(water, 560)), players: [new(1, "Blue")]);
                world.AddInitialUnit(hull, start, 1);
                world.AddInitialMapUnit(ship, Cell(13, 9), 1, false, initialHealth: damaged);
                return world;
            }

            foreach (var stance in Enum.GetValues<UnitStance>())
            {
                using var world = Create();
                world.Step([new(1, 1, 1, CommandKind.SetStance, host, Amount: (int)stance),
                    new(1, 1, 2, CommandKind.AttackMove, host, destination)]);
                bool droneRepaired = false;
                for (int i = 0; i < 470 && At(world, host).Current != destination; i++)
                {
                    world.Step();
                    foreach (var e in world.Events)
                        if (e.Kind == WorldEventKind.WeaponFired && e.TargetEntity == ward)
                        {
                            NavigationChecks.Check(At(world, e.Entity).DroneController == host, "The carrier performed a repair itself.");
                            droneRepaired = true;
                        }
                }
                NavigationChecks.Check(At(world, host).Current == destination && At(world, host).Stance == stance &&
                    droneRepaired == (stance != UnitStance.HoldFire),
                    $"AttackMove did not reach its destination or respect {stance}.");
            }

            foreach (var command in new[] { CommandKind.Defend, CommandKind.Follow })
            {
                using var world = Create();
                world.Step([new(1, 1, 1, CommandKind.SetStance, host, Amount: (int)UnitStance.HoldFire),
                    new(1, 1, 2, command, host, TargetEntity: ward)]);
                for (int i = 0; i < 290; i++) world.Step();
                var guard = At(world, host);
                NavigationChecks.Check(guard.Order.Kind == (command == CommandKind.Defend ? UnitActionKind.Defend : UnitActionKind.Follow) &&
                    guard.Current != start && (At(world, ward).Health > damaged) == (command == CommandKind.Defend),
                    $"{command} did not preserve the expected ward repair behavior in Hold Fire.");
            }

            using var patrol = Create();
            patrol.Step([new(1, 1, 1, CommandKind.Patrol, host, Cell(9, 10))]);
            bool turnedBack = false;
            for (int i = 0; i < 250; i++)
            {
                patrol.Step();
                turnedBack |= At(patrol, host).Order.Destination == start && At(patrol, host).Current.X > start.X;
            }
            NavigationChecks.Check(turnedBack && At(patrol, ward).Health == damaged, "Patrol did not repeat its route.");

            using var stopped = Create();
            stopped.Step([new(1, 1, 1, CommandKind.SetAutoCast, host, Action: "repair", Enabled: false),
                new(1, 1, 2, CommandKind.RepairTarget, host, TargetEntity: ward)]);
            for (int i = 0; i < 160 && At(stopped, ward).Health == damaged; i++) stopped.Step();
            NavigationChecks.Check(At(stopped, ward).Health > damaged, "A direct repair was blocked with autocast disabled.");
            stopped.Step([new(stopped.Tick + 1, 1, 3, CommandKind.Stop, host)]);
            int health = At(stopped, ward).Health;
            var position = At(stopped, host).Current;
            stopped.Step([new(stopped.Tick + 1, 1, 4, CommandKind.HoldPosition, host)]);
            for (int i = 0; i < 125; i++) stopped.Step();
            NavigationChecks.Check(At(stopped, ward).Health == health && At(stopped, host).Current == position &&
                Poses(stopped).Single(p => p.DroneController == host).Carrier == host,
                "Stop/Hold Position left a drone working or moved its carrier.");
        });

        test("Naval: Bastion equipment groups persist and can coexist", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var bastion = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var engineer = catalog.Units.Single(unit => unit.Id == "engineer");
            SimulationWorld Create()
            {
                var world = new SimulationWorld([bastion, engineer], 20480, 20480,
                    navigationGrid: new(20, 20, terrain: Enumerable.Repeat(water, 400)),
                    players: [new(1, "Blue", 10000)]);
                world.AddInitialUnit(0, Cell(10, 10), 1);
                world.AddInitialUnit(1, Cell(8, 10), 1);
                return world;
            }

            using var world = Create();
            EntityId ship = new(1);
            int main = bastion.Weapons.ToList().FindIndex(mount => mount.Id == "main");
            int laser = bastion.Weapons.ToList().FindIndex(mount => mount.Id == "laser");
            NavigationChecks.Check(bastion.MountEnabled(main, At(world, ship).Upgrade) &&
                !bastion.MountEnabled(laser, At(world, ship).Upgrade), "Artillery must be the stock turret.");
            EntityId builder = new(2);
            world.Step([
                new(1, 1, 1, CommandKind.SetAutoCast, builder, Action: "build", Enabled: false),
                new(1, 1, 2, CommandKind.StartUpgrade, ship, TargetEntity: ship, Action: "bastion-laser")
            ]);
            for (int i = 0; i < 160; i++) world.Step();
            NavigationChecks.Check(At(world, ship).Upgrade is { Project: "bastion-laser", Work: 0 },
                "The ship fitted equipment without an engineer.");
            world.Step([new(world.Tick + 1, 1, 3, CommandKind.StartUpgrade, builder, TargetEntity: ship, Action: "bastion-laser")]);
            for (int i = 0; i < 160; i++) world.Step();
            world.Step([new(world.Tick + 1, 1, 4, CommandKind.SetAutoCast, builder, Action: "build", Enabled: true)]);
            int sequence = 4;
            void Install(string name)
            {
                world.Step([new(world.Tick + 1, 1, ++sequence, CommandKind.StartUpgrade, ship, TargetEntity: ship, Action: name)]);
                for (int i = 0; i < 160; i++) world.Step();
            }
            Install("bastion-cic");
            Install("bastion-sonar");
            Install("bastion-missiles");
            var pose = At(world, ship);
            NavigationChecks.Check(bastion.HasEquipment("bastion-laser", pose.Upgrade) &&
                bastion.HasEquipment("bastion-cic", pose.Upgrade) && bastion.HasEquipment("bastion-sonar", pose.Upgrade) &&
                !bastion.HasEquipment("bastion-missiles", pose.Upgrade) &&
                !bastion.MountEnabled(main, pose.Upgrade) && bastion.MountEnabled(laser, pose.Upgrade),
                "Equipment choices did not coexist or an alternative displaced an occupied group.");
            using var recovered = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            recovered.Step(); world.Step();
            NavigationChecks.Check(recovered.Report() == world.Report() && At(recovered,ship).Upgrade == pose.Upgrade,
                "The installed equipment did not survive restoring a snapshot.");
        });

        test("Naval: CIC increases the firing rate of the fitted turret", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var bastion = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            var engineer = catalog.Units.Single(unit => unit.Id == "engineer");
            var target = new UnitDefinition("cooldown-target", 10000, locomotor: bastion.Locomotor, movable: false);
            byte water = catalog.Locomotion!.TerrainIndex("water");
            long ShotInterval(bool cic)
            {
                using var world = new SimulationWorld([bastion, target, engineer], 20480, 20480,
                    navigationGrid: new(20, 20, terrain: Enumerable.Repeat(water, 400)),
                    players: [new(1, "Blue", 10000), new(2, "Red")]);
                var ship = world.AddInitialUnit(0, Cell(10,10), 1);
                var builder = world.AddInitialUnit(2, Cell(8,10), 1);
                world.Step([new(1, 1, 1, CommandKind.StartUpgrade, builder, TargetEntity: ship, Action: "bastion-laser")]);
                for (int i = 0; i < 145; i++) world.Step();
                if (cic)
                {
                    world.Step([new(world.Tick + 1, 1, 2, CommandKind.StartUpgrade, builder,
                        TargetEntity: ship, Action: "bastion-cic")]);
                    for (int i = 0; i < 130; i++) world.Step();
                }
                world.Step([new(world.Tick+1, 0, 1, CommandKind.Spawn, Position: Cell(10, 6), UnitType: 1, Owner: 2)]);
                world.Step([new(world.Tick+1, 1, 3, CommandKind.AttackTarget, ship, TargetEntity: new(3))]);
                long first = -1;
                for (int i = 0; i < 140; i++)
                {
                    world.Step();
                    foreach (var e in world.Events)
                    {
                        if (e.Kind != WorldEventKind.WeaponFired || e.Entity != ship) continue;
                        if (first >= 0) return e.Tick - first;
                        first = e.Tick;
                    }
                }
                throw new InvalidOperationException("The fitted laser did not fire twice.");
            }
            long stock = ShotInterval(false), upgraded = ShotInterval(true);
            NavigationChecks.Check(stock == 24 && upgraded == 16,
                $"Expected 24/16 ticks between shots with and without CIC, got {stock}/{upgraded}.");
        });

        test("Naval: Bastion alternates both artillery barrels and fitted missile blocks", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var bastion = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            var engineer = catalog.Units.Single(unit => unit.Id == "engineer");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var origin = Cell(10, 12);
            foreach (string mountId in new[] { "main", "missile" })
            {
                using var world = new SimulationWorld([bastion, engineer], 24576, 24576,
                    navigationGrid: new(24, 24, terrain: Enumerable.Repeat(water, 576)),
                    players: [new(1, "Blue", 10000)]);
                var ship = world.AddInitialUnit(0, origin, 1);
                var builder = world.AddInitialUnit(1, Cell(8, 12), 1);
                if (mountId == "missile")
                {
                    world.Step([new(1, 1, 1, CommandKind.StartUpgrade, builder, TargetEntity: ship, Action: "bastion-missiles")]);
                    for (int i = 0; i < 145; i++) world.Step();
                }
                world.Step([new(world.Tick + 1, 1, 2, CommandKind.ForceFire, ship, Position: Cell(10, 5))]);
                var shots = new List<WorldEvent>();
                for (int i = 0; i < 170 && shots.Count < 4; i++)
                {
                    foreach (var shot in world.Events)
                        if (shot.Kind == WorldEventKind.WeaponFired && shot.Entity == ship) shots.Add(shot);
                    world.Step();
                }
                NavigationChecks.Check(shots.Count == 4, "Bastion did not fire twice with each outlet.");
                var mount = bastion.Weapons[shots[0].Mount];
                NavigationChecks.Check(mount.Id == mountId && mount.OutletCycle == OutletCycle.PerShot &&
                    shots.Select((shot, i) => shot.Mount == shots[0].Mount &&
                        shot.Animation == bastion.AnimationIndex(mount.OutletAnimation(i % 2))).All(valid => valid),
                    "Bastion selected a wrong weapon or firing clip.");
                if (mountId == "main")
                    NavigationChecks.Check(shots[0].Animation != shots[1].Animation, "Artillery must alternate its barrel recoil clips.");
                var positions = shots.Select(shot => shot.SourcePosition).ToArray();
                NavigationChecks.Check(positions[0].X < origin.X && positions[1].X > origin.X &&
                    positions[0] == positions[2] && positions[1] == positions[3] && positions[0].Y == positions[1].Y &&
                    positions.All(point => point.Y < origin.Y && point.Elevation > origin.Elevation),
                    $"Bastion did not alternate the sides of its bow mount: {string.Join(", ", positions)}");
            }
        });

        test("Naval: Cascade cycles four launch outlets, animations and upgrade variants after restore", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var cruiser = catalog.Units.Single(unit => unit.Id == "cascade-cruiser");
            var engineer = catalog.Units.Single(unit => unit.Id == "engineer");
            var model = manifest.LoadModels().Models["cascade-cruiser"];
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var center = Cell(9, 9);
            var aim = Cell(19, 9);
            EntityId ship = new(1), builder = new(2);
            string[] slots = ["forward-port", "forward-starboard", "aft-port", "aft-starboard"];

            SimulationWorld Create()
            {
                var world = new SimulationWorld([cruiser, engineer], 32768, 24576,
                    navigationGrid: new(32, 24, terrain: Enumerable.Repeat(water, 768)),
                    players: [new(1, "Blue", 10000)]);
                world.AddInitialUnit(0, center, 1);
                world.AddInitialUnit(1, Cell(7, 9), 1);
                return world;
            }

            foreach (string fit in new[] { "ballistic", "salvo", "cruise" })
            {
                using var world = Create();
                int shotsPerOutlet = fit switch { "salvo" => 4, "cruise" => 2, _ => 1 };
                long clipStart = 0;
                if (fit != "ballistic") Upgrade("cascade-" + fit);
                Upgrade("cascade-radar");
                NavigationChecks.Check(model.Parts.Single(part => part.Id == "radar-head").Spin != 0 &&
                      model.Parts.Single(part => part.Id == "mast").HiddenWhen!.Contains("cascade-radar"),
                      "The radar should replace the mast and rotate.");
                Fire(world);
                CheckShot(NextShot(world), 0);
                using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                for (int i = 1; i <= shotsPerOutlet * slots.Length; i++)
                {
                    var shot = NextShot(world);
                    CheckShot(shot, i);
                    NavigationChecks.Check(shot == NextShot(restored) && world.Report() == restored.Report(),
                        "A restored cruiser changed its next outlet or its shot.");
                }

                void Upgrade(string action)
                {
                    world.Step([new(world.Tick + 1, 1, world.Tick + 1, CommandKind.StartUpgrade, builder, TargetEntity: ship, Action: action)]);
                    uint state = cruiser.StateMask(action);
                    for (int i = 0; i < 250 && (At(world, ship).Presentation.States & state) == 0; i++) world.Step();
                    NavigationChecks.Check((At(world, ship).Presentation.States & state) != 0, $"The engineer did not install {action}.");
                }

                void CheckShot(WorldEvent shot, int shotIndex)
                {
                    int index = (shotIndex / shotsPerOutlet) % slots.Length;
                    var mount = cruiser.Weapons[shot.Mount];
                    var selection = mount.Outlets![index];
                    // The hull stays north while the weapon aims east.
                    NavigationChecks.Check(mount.Id == fit && shot.Animation == cruiser.AnimationIndex("fire-" + slots[index]) &&
                          shot.SourcePosition == new WorldPosition(center.X + selection.Right, center.Y - selection.Forward, selection.Height),
                          $"Unexpected outlet for {fit} at index {index}: {shot}");
                    NavigationChecks.Check(model.Animations["fire-" + slots[index]].Parts.Contains(fit + "-" + slots[index]),
                          "The shot clip does not select the matching physical section.");
                    if (shotIndex % shotsPerOutlet == 0) clipStart = shot.Tick;
                    var channels = new WeaponPose[world.WeaponCount];
                    world.CopyWeaponPoses(channels);
                    var channel = channels.Single(p => p.Entity == ship && p.Mount == shot.Mount);
                    NavigationChecks.Check(channel.Animation.StartTick == clipStart && channel.Animation.IsActive(shot.Tick),
                        "A section restarted or closed its animation between shots of the same burst.");
                    var projectiles = new ProjectilePose[world.ProjectileCount];
                    world.CopyProjectilePoses(projectiles);
                    NavigationChecks.Check(projectiles.Any(p => p.Mount == shot.Mount && p.Previous == shot.SourcePosition),
                          "The projectile did not originate at the selected outlet.");
                }
            }

            void Fire(SimulationWorld world) =>
                world.Step([new(world.Tick + 1, 1, world.Tick + 1, CommandKind.ForceFire, ship, Position: aim)]);
            WorldEvent NextShot(SimulationWorld world)
            {
                for (int i = 0; i < 250; i++)
                {
                    world.Step();
                    foreach (var value in world.Events)
                        if (value.Kind == WorldEventKind.WeaponFired && value.Entity == ship) return value;
                }
                throw new InvalidOperationException("The cruiser did not fire.");
            }
        });

        test("Naval: Cascade cruise rockets climb vertically, level off without dipping and hit the target", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var cruiser = catalog.Units.Single(unit => unit.Id == "cascade-cruiser");
            var mount = cruiser.Weapons.Single(weapon => weapon.Id == "cruise");
            var weapon = mount.Weapon;
            NavigationChecks.Check(weapon.Homing && weapon.Trajectory == ProjectileTrajectory.Cruise && weapon.VerticalLaunchTicks > 0,
                "The live cruise loadout must home after a vertical launch.");
            var launcher = new UnitDefinition("launch-fixture", 1000, cruiser.Animations, weapons: [mount], movable: false);
            using var world = new SimulationWorld([launcher, new("target", 1000, movable: false)], 32768, 24576);
            var ship = world.AddInitialUnit(0, Cell(6, 9), 1);
            var target = world.AddInitialUnit(1, Cell(20, 9), 2);
            world.Step([new(1, 1, 1, CommandKind.AttackTarget, ship, TargetEntity: target)]);
            for (int tick = 0; tick < weapon.WindupTicks + 5 && world.ProjectileCount == 0; tick++) world.Step();
            NavigationChecks.Check(world.ProjectileCount == 1, "The first cruise rocket was not launched.");
            var shot = new ProjectilePose[1];
            world.CopyProjectilePoses(shot);
            var first = shot[0];
            var last = first.Current;
            int shelf = last.Elevation + weapon.TrajectoryHeight;
            bool level = false;
            WorldEvent impact = default;
            for (int age = 1; age <= 100 && impact.ProjectileId == 0; age++)
            {
                world.Step();
                impact = world.Events.ToArray().FirstOrDefault(e => e.Kind == WorldEventKind.ProjectileImpact &&
                    e.ProjectileId == first.Id);
                var projectiles = new ProjectilePose[world.ProjectileCount];
                world.CopyProjectilePoses(projectiles);
                var flight = projectiles.FirstOrDefault(p => p.Id == first.Id);
                if (flight.Id == 0) break;
                var current = flight.Current;
                if (age <= weapon.VerticalLaunchTicks)
                    NavigationChecks.Check(current.X == first.Current.X && current.Y == first.Current.Y &&
                        current.Elevation > last.Elevation, "A cruise rocket moved horizontally during its vertical launch.");
                else if (!level)
                {
                    NavigationChecks.Check(current.X > last.X && current.Elevation >= last.Elevation,
                        "A cruise rocket turned away from the target or dipped before levelling off.");
                    level = last.Elevation == shelf && current.Elevation == shelf;
                }
                last = current;
            }
            NavigationChecks.Check(level && impact.ProjectileId == first.Id && At(world, target).Health < 1000,
                $"Cruise rocket did not level off and damage the target. Leveled: {level}, last: {last}, impact: {impact}.");
        });

        test("Naval: a moving Bastion flight deck services tiltrotors after fitting", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var bastion = catalog.Units.Single(unit => unit.Id == "bastion-destroyer");
            var rotor = catalog.Units.Single(unit => unit.Id == "missile-tiltrotor");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var engineer = catalog.Units.Single(unit => unit.Id == "engineer");
            var target = new UnitDefinition("service-target", 10000, locomotor: bastion.Locomotor, movable: false);
            using var world = new SimulationWorld([bastion, rotor, target, engineer], 24576, 24576,
                navigationGrid: new(24, 24, terrain: Enumerable.Repeat(water, 576)),
                players: [new(1, "Blue", 10000), new(2, "Red")]);
            var ship = world.AddInitialUnit(0, Cell(9,9), 1);
            var aircraft = world.AddInitialUnit(1, Cell(9, 14) with { Elevation = 3584 }, 1);
            var enemy = world.AddInitialUnit(2, Cell(9, 11), 2);
            var builder = world.AddInitialUnit(3, Cell(7, 9), 1);
            world.Step([new(1, 1, 1, CommandKind.ReturnToBase, aircraft, TargetEntity: ship)]);
            NavigationChecks.Check(At(world, aircraft).Flight.Airbase == default, "The bare hull accepted an aircraft.");
            world.Step([
                new(2, 1, 2, CommandKind.StartUpgrade, builder, TargetEntity: ship, Action: "bastion-helipad"),
                new(2, 1, 3, CommandKind.AttackTarget, aircraft, TargetEntity: enemy)
            ]);
            for (int i = 0; i < 118; i++) world.Step();
            int remaining = At(world,aircraft).Ammo[0].Remaining;
            NavigationChecks.Check(remaining < rotor.Ammo!.Pools[0].Capacity, "The tiltrotor did not expend ammunition before returning.");
            world.Step([
                new(world.Tick + 1, 1, 4, CommandKind.Move, ship, Cell(12,9)),
                new(world.Tick + 1, 1, 5, CommandKind.ReturnToBase, aircraft, TargetEntity: ship)
            ]);
            bool contacted = false, reloaded = false;
            for (int i = 0; i < 180; i++)
            {
                world.Step();
                var pose = At(world,aircraft);
                contacted |= pose.Flight.Airbase == ship && pose.Current.Elevation == 280;
                reloaded |= contacted && pose.Ammo[0].Remaining > remaining;
            }
            NavigationChecks.Check(contacted && reloaded, $"The upgraded carrier did not service the tiltrotor: {At(world, aircraft).Flight}, {At(world, aircraft).Current}.");
        });

        test("Naval: ships cross all suspension spans below independent road decks", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var fleet = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath), withOpposition: false);
            int Type(string name) => catalog.Units.ToList().FindIndex(unit => unit.Id == name);
            var spans = fleet.Bridges.Select((bridge, index) =>
            {
                var (id, deck) = bridge;
                var center = new WorldPosition(deck.X * 1024 + deck.Columns * 512, deck.Y * 1024 + deck.Rows * 512);
                var across = deck.AlongY ? new WorldPosition(6144, 0) : new(0, 6144);
                return (id, center, across, type: Type(index == 0 ? "faceted-destroyer" : "escort-corvette"));
            }).ToArray();
            NavigationChecks.Check(spans.Length == 4 && fleet.Bridges.All(bridge => fleet.Map.HasWaterUnderpass(bridge.Deck)),
                "The four lake bridges need open floors.");

            SimulationWorld Create(out EntityId[] ships, out EntityId tank)
            {
                var result = fleet.CreateWorld();
                ships = spans.Select(span => result.AddInitialUnit(span.type,
                    span.center with { X = span.center.X - span.across.X, Y = span.center.Y - span.across.Y }, 1)).ToArray();
                tank = result.AddInitialUnit(Type("tank"), spans[0].center with { Elevation = 4096 }, 1);
                return result;
            }
            static EntityPose At(SimulationWorld world, EntityId id) => Poses(world).Single(pose => pose.Id == id);
            using var world = Create(out var ships, out var tank);
            world.Step(ships.Select((ship, i) => new WorldCommand(1, 1, i + 1, CommandKind.Move, ship, spans[i].center)).ToArray());
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(out _, out _));
            // These orders include turning across the initial heading before entering the underpass.
            for (int tick = 0; tick < 160 && world.MovingCount > 0; tick++)
            {
                world.Step(); restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report(), "Restoring the simultaneous lower routes changed the simulation.");
            }
            for (int i = 0; i < spans.Length; i++)
                NavigationChecks.Check(At(world, ships[i]).Current == spans[i].center && At(world, ships[i]).UnderBridge &&
                    world.BridgeSupportOf(ships[i]) == default, "A ship could not stop beneath its span on the water surface.");
            NavigationChecks.Check(At(world, tank).Current == (spans[0].center with { Elevation = 4096 }) &&
                world.BridgeSupportOf(tank) == spans[0].id, "The destroyer interfered with the deck occupant.");

            byte water = catalog.Locomotion!.TerrainIndex("water");
            restored.Step([new(restored.Tick + 1, 0, 1, CommandKind.Destroy, Entity: ships[0])]);
            var shipLoss = restored.Events.ToArray().Single(e => e.Kind == WorldEventKind.Destroyed && e.Entity == ships[0]);
            NavigationChecks.Check(shipLoss.Destruction is { UnderBridge: true, DropToElevation: null } shipMotion &&
                shipMotion.SupportTerrain == water, "A ship destroyed below the bridge lost its lower water surface.");

            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Destroy, Entity: spans[0].id)]);
            NavigationChecks.Check(!Poses(world).Any(pose => pose.Id == tank) && !At(world, ships[0]).UnderBridge &&
                At(world, ships[0]).Current == spans[0].center && At(world, ships[0]).Health > 0 &&
                ships.Skip(1).All(ship => At(world, ship).UnderBridge), "A bridge collapse affected the wrong route.");
            var tankLoss = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.Destroyed && e.Entity == tank);
            NavigationChecks.Check(tankLoss.Destruction is { Airborne: false, DropToElevation: 0 } tankMotion &&
                tankMotion.SupportTerrain == water, "A deck casualty should fall from deck height to the water below.");
            var goals = spans.Select((span, i) =>
            {
                // The second ship stops just past the edge with part of its hull still below the deck.
                int distance = i == 1 ? 2560 : 6144;
                return span.center with
                {
                    X = span.center.X + Math.Sign(span.across.X) * distance,
                    Y = span.center.Y + Math.Sign(span.across.Y) * distance
                };
            }).ToArray();
            world.Step(ships.Select((ship, i) => new WorldCommand(world.Tick + 1, 1, i + 5, CommandKind.Move, ship, goals[i])).ToArray());
            for (int tick = 0; tick < 100; tick++) world.Step();
            for (int i = 0; i < spans.Length; i++)
            {
                var pose = At(world, ships[i]);
                NavigationChecks.Check(pose.Current == goals[i] && !pose.UnderBridge,
                    $"Ship at span {spans[i].id.Value} reached {pose.Current} instead of {goals[i]} after leaving. {pose.Order}.");
            }
        });

        test("Naval: a diving submarine evades optics and radar, fires torpedoes and is tracked by sonar", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var submarine = catalog.Units.Single(unit => unit.Id == "low-profile-submarine");
            var corvette = catalog.Units.Single(unit => unit.Id == "faceted-corvette");
            var destroyer = catalog.Units.Single(unit => unit.Id == "faceted-destroyer");
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var radar = new UnitDefinition("radar-test", 100, locomotor: submarine.Locomotor, body: BodyShape.None, visionRadius: 8192,
                sensors: new(detectors: [new("radar", "radar.ground", 8192),
                    new("optical", "visual", 8192, SensorDisplay.Model, ["stealth"])]));
            SimulationWorld Create()
            {
                var world = SimulationWorld.CreateWithMechanics(new() { FogMode = FogMode.Visible },
                    [submarine, corvette, destroyer, radar], 20480, 20480,
                    navigationGrid: new(20, 20, terrain: Enumerable.Repeat(water, 400)),
                    players: [new(1, "Blue"), new(2, "Red"), new(3, "Green")]);
                world.AddInitialUnit(0, Cell(6, 6), 1);
                world.AddInitialUnit(1, Cell(11, 6), 2);
                world.AddInitialUnit(2, Cell(6, 13), 3);
                world.AddInitialUnit(3, Cell(9, 4), 2);
                world.RestrictCommandsToPlayers();
                return world;
            }

            EntityId sub = new(1), ship = new(2), sonar = new(3);
            using var world = Create();
            world.SynchronizeVisibility();
            NavigationChecks.Check(world.IsVisible(2, sub), "The surfaced submarine should be visible to the corvette.");
            world.Step([
                new(1, 1, 1, CommandKind.Move, sub, Cell(9, 6)),
                new(1, 1, 2, CommandKind.UseAbility, sub, Action: "submerge"),
                new(1, 1, 3, CommandKind.SetStance, sub, Amount: (int)UnitStance.HoldFire),
                new(1, 2, 1, CommandKind.SetStance, ship, Amount: (int)UnitStance.HoldFire),
                new(1, 3, 1, CommandKind.SetStance, sonar, Amount: (int)UnitStance.HoldFire)
            ]);
            NavigationChecks.Check(At(world, sub).Submergence is { PreviousDepth: 0, Depth: > 0 and < 1 } &&
                world.IsVisible(2, sub) && At(world, sub).Order.Kind == UnitActionKind.Move,
                "The dive should start at the surface and keep the movement order.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            int duration = submarine.Abilities.Single(a => a.Kind == AbilityKind.Submerge).DurationTicks;
            for (int i = 1; i < duration; i++)
            {
                world.Step(); restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report(), "An in-progress dive diverged after restoring a snapshot.");
            }
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using (var blue = frames.AcquireLatest(1)!)
            using (var red = frames.AcquireLatest(2)!)
            using (var green = frames.AcquireLatest(3)!)
            {
                NavigationChecks.Check(!world.IsVisible(2, sub) && !red.Poses.ToArray().Any(p => p.Id == sub) &&
                    red.Contacts.ToArray().All(c => c.Knowledge.Position != At(world, sub).Current), "Optical or radar detection leaked the submerged submarine.");
                NavigationChecks.Check(world.IsVisible(3, sub) && green.Poses.ToArray().Any(p => p.Id == sub && p.Cloaked &&
                    (p.Presentation.States & submarine.StateMask("submerged")) != 0), "The destroyer did not report the submarine.");
                NavigationChecks.Check(blue.Poses.ToArray().Any(p => p.Id == sub && p.Cloaked && p.Order.Kind == UnitActionKind.Move),
                    "Diving hid the friendly submarine or replaced its move order.");
            }
            NavigationChecks.Check(restored.IsVisible(3, sub) && !restored.IsVisible(2, sub), "Restoring changed sonar or concealment.");
            WorldCommand[] engage =
            [
                new(world.Tick + 1, 1, 4, CommandKind.AttackTarget, sub, TargetEntity: ship),
                new(world.Tick + 1, 3, 2, CommandKind.SetStance, sonar, Amount: (int)UnitStance.Defensive)
            ];
            world.Step(engage); restored.Step(engage);
            bool torpedoHit = false, aswFired = false, launchDepthChecked = false;
            for (int i = 0; i < 35; i++)
            {
                world.Step(); restored.Step();
                if (!launchDepthChecked)
                {
                    var shots = new ProjectilePose[world.ProjectileCount];
                    world.CopyProjectilePoses(shots);
                    if (shots.FirstOrDefault(p => p.Departure.Source == sub) is { Id: > 0 } launched)
                    {
                        NavigationChecks.Check(launched.LaunchSubmergence == byte.MaxValue,
                            "The torpedo should remember the submarine's full dive at launch.");
                        using var withTorpedo = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                        withTorpedo.CopyProjectilePoses(shots);
                        NavigationChecks.Check(shots.Any(p => p.Id == launched.Id && p.LaunchSubmergence == byte.MaxValue),
                            "Restoring a torpedo dropped its submerged launch depth.");
                        launchDepthChecked = true;
                    }
                }
                torpedoHit |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.ProjectileImpact && e.Entity == sub && e.TargetEntity == ship && e.ProjectileId != 0);
                aswFired |= world.Events.ToArray().Any(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == sonar && e.TargetEntity == sub &&
                    destroyer.Weapons[e.Mount].Weapon.Id == "naval-asw-torpedo");
                NavigationChecks.Check(world.Report() == restored.Report(), "Diving and torpedo flight diverged after restoring a snapshot.");
            }
            NavigationChecks.Check(launchDepthChecked && torpedoHit && aswFired && At(world, ship).Health < corvette.MaxHealth &&
                At(world, sub).Health == submarine.MaxHealth - 86,
                $"Expected only torpedo hits against the submarine. Patrol hit: {torpedoHit}, ASW fired: {aswFired}, submarine HP: {At(world, sub).Health}, corvette HP: {At(world, ship).Health}.");
            world.Step([new(world.Tick + 1, 1, 8, CommandKind.UseAbility, sub, Action: "active-sonar")]);
            NavigationChecks.Check(At(world, sub).Submergence.Depth == 1 && world.IsVisible(2, sub) && !At(world, sub).Cloaked,
                "Active sonar must expose a submerged boat without changing its depth.");
            using (var ping = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create))
                NavigationChecks.Check(ping.IsVisible(2, sub) && ping.Report() == world.Report(), "An active sonar toggle was lost on restore.");
            world.Step([new(world.Tick + 1, 2, 2, CommandKind.AttackTarget, ship, TargetEntity: sub)]);
            NavigationChecks.Check(At(world, ship).Order.Kind != UnitActionKind.Attack, "A regular cannon could target the revealed submerged boat.");
            world.Step([new(world.Tick + 1, 1, 9, CommandKind.UseAbility, sub, Action: "active-sonar")]);
            NavigationChecks.Check(!world.IsVisible(2, sub), "Switching sonar off failed to restore concealment.");
            world.Step([new(world.Tick + 1, 1, 5, CommandKind.UseAbility, sub, Action: "submerge")]);
            var rising = At(world, sub).Submergence;
            NavigationChecks.Check(rising is { PreviousDepth: 1, Depth: > 0 and < 1 } && !world.IsVisible(2, sub),
                "Surfacing should start at full depth and retain concealment while still below the threshold.");
            world.Step([new(world.Tick + 1, 1, 6, CommandKind.UseAbility, sub, Action: "submerge")]);
            NavigationChecks.Check(At(world, sub).Submergence is { Depth: 1, Diving: true } reversed &&
                reversed.PreviousDepth == rising.Depth, "Reversing a transition skipped depth.");
            world.Step([new(world.Tick + 1, 1, 7, CommandKind.UseAbility, sub, Action: "submerge")]);
            for (int i = 1; i < duration; i++) world.Step();
            NavigationChecks.Check(At(world, sub).Submergence.Depth == 0 && world.IsVisible(2, sub) && !At(world, sub).Cloaked,
                "Completing the ascent did not restore optical detection.");
        });

        test("Naval: ballistic missiles launch straight up and Bastion shells reach a high shore", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var sub = catalog.Units.Single(u => u.Id == "low-profile-submarine");
            var bastion = catalog.Units.Single(u => u.Id == "bastion-destroyer");
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var grid = new NavigationGrid(24, 16, terrain: Enumerable.Range(0, 384).Select(i => i % 24 >= 12 ? grass : water),
                surface: Enumerable.Range(0, 384).Select(i => new SurfaceSample(i % 24 >= 12 ? 3072 : 0)));
            var target = new UnitDefinition("hill-target", 1000, movable: false, locomotor: catalog.Locomotion.Profiles["tracked"],
                body: BodyShape.Circle(320));
            SimulationWorld Create()
            {
                var world = new SimulationWorld([sub, bastion, target], 24576, 16384, navigationGrid: grid);
                world.AddInitialUnit(0, Cell(5, 5), 1);
                world.AddInitialUnit(1, Cell(5, 9), 1);
                world.AddInitialUnit(2, Cell(15, 7) with { Elevation = 3072 }, 2);
                return world;
            }

            using var world = Create();
            world.Step([
                new(1, 1, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(3)),
                new(1, 1, 2, CommandKind.AttackTarget, new(2), TargetEntity: new(3))
            ]);
            ProjectilePose Missile()
            {
                var shots = new ProjectilePose[world.ProjectileCount];
                world.CopyProjectilePoses(shots);
                return shots.FirstOrDefault(x => x.UnitType == 0);
            }
            while (Missile() == default && world.Tick < 90) world.Step();
            var launched = Missile();
            NavigationChecks.Check(launched != default && launched.Current.X == Cell(5, 5).X && launched.Current.Y == Cell(5, 5).Y,
                "The submarine missile did not launch from above the hull.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
            var prior = launched.Current;
            for (int i = 0; i < sub.Weapons[1].Weapon.VerticalLaunchTicks; i++)
            {
                world.Step(); restored.Step();
                var current = Missile().Current;
                NavigationChecks.Check(current.X == prior.X && current.Y == prior.Y && current.Elevation > prior.Elevation,
                    "The missile changed horizontal position during the launch leg.");
                NavigationChecks.Check(world.Report() == restored.Report(), "The restored launch changed the ballistic path.");
                prior = current;
            }
            world.Step();
            NavigationChecks.Check(Missile().Current.X > prior.X, "The missile never turned toward its destination.");
            long artilleryHits = 0;
            while (world.Tick < 120)
            {
                world.Step();
                artilleryHits += world.Events.ToArray().Count(e => e.Kind == WorldEventKind.ProjectileImpact &&
                    e.Entity == new EntityId(2) && e.Position.Elevation >= 3072 && e.Position.X > 12 * 1024);
            }
            NavigationChecks.Check(artilleryHits >= 2 && At(world, new(3)).Health < target.MaxHealth,
                $"Expected two Bastion shells to reach the high shore, got {artilleryHits}.");
        });

        test("Naval: minelayer deploys exact water points and private mines lose targets without sharing sonar", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var types = new[] { "faceted-frigate", "naval-mine", "sensor-buoy", "low-profile-submarine" }
                .Select(id => catalog.Units.Single(u => u.Id == id)).ToArray();
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var grid = new NavigationGrid(24, 24, terrain: Enumerable.Range(0, 576).Select(i => i % 24 == 0 ? grass : water));
            EntityId layer = new(1), firstVictim = new(2), secondVictim = new(3);
            SimulationWorld Create()
            {
                var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                    types, 24576, 24576, navigationGrid: grid, players: [new(1, "Blue", 150), new(2, "Red")]);
                world.AddInitialUnit(0, Cell(4, 10), 1);
                world.AddInitialUnit(3, Cell(15, 10), 2);
                world.AddInitialUnit(3, Cell(18, 12), 2);
                world.RestrictCommandsToPlayers();
                return world;
            }
            using var world = Create();
            var minePoint = Cell(9, 10);
            long sequence = 10;
            void Step(params WorldCommand[] commands) => world.Step(commands);
            WorldCommand Command(uint owner, CommandKind kind, EntityId entity, WorldPosition point = default,
                string? action = null, int amount = 1) => new(world.Tick + 1, owner, ++sequence, kind, entity, point, Action: action, Amount: amount);
            EntityPose Find(int type) => Poses(world).FirstOrDefault(p => p.UnitType == type);
            long Credits()
            {
                var players = new PlayerPose[world.PlayerCount];
                world.CopyPlayers(players);
                return players.Single(p => p.Id == 1).Credits;
            }

            Step(Command(1, CommandKind.UseAbility, layer, Cell(0, 10), "deploy-mine"),
                Command(2, CommandKind.UseAbility, firstVictim, action: "submerge"),
                Command(2, CommandKind.UseAbility, secondVictim, action: "submerge"),
                Command(2, CommandKind.SetStance, firstVictim, amount: (int)UnitStance.HoldFire),
                Command(2, CommandKind.SetStance, secondVictim, amount: (int)UnitStance.HoldFire),
                Command(1, CommandKind.SetStance, layer, amount: (int)UnitStance.HoldFire));
            NavigationChecks.Check(Find(1) == default && Credits() == 150, "A dry deployment was accepted or charged.");
            Step(Command(1, CommandKind.UseAbility, layer, minePoint, "deploy-mine"));
            NavigationChecks.Check(Credits() == 150 && Find(1) == default, "The charge was taken before arrival.");
            using (var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create))
            {
                for (int i = 0; i < 95 && Find(1) == default; i++)
                {
                    Step(); restored.Step();
                    NavigationChecks.Check(world.Report() == restored.Report(), "The restored deployment changed arrival or payment.");
                }
            }
            var mine = Find(1);
            NavigationChecks.Check(mine.Id != default && mine.Current == minePoint && Credits() == 100 &&
                world.IsVisible(1, mine.Id) && !world.IsVisible(2, mine.Id) &&
                !world.VisionSources.ToArray().Any(v => v.Id == mine.Id),
                "A successful deployment must create an owner-visible sonar-only mine with no player vision.");
            Step(Command(1, CommandKind.Move, mine.Id, Cell(7, 9)),
                Command(1, CommandKind.Move, layer, Cell(4, 21)));
            for (int i = 0; i < 250 && At(world, layer).Current != Cell(4, 21); i++) Step();
            Step(Command(2, CommandKind.Move, firstVictim, Cell(10, 10)));
            for (int i = 0; i < 100 && At(world, mine.Id).Current == minePoint; i++) Step();
            NavigationChecks.Check(At(world, mine.Id).Current.X > minePoint.X && !world.IsVisible(1, firstVictim),
                "The mine failed to chase a submerged foe privately or accepted a player move.");
            Step(Command(0, CommandKind.Destroy, firstVictim));
            var stopped = At(world, mine.Id).Current;
            for (int i = 0; i < 10; i++) Step();
            NavigationChecks.Check(At(world, mine.Id).Current == stopped, "The mine did not stay after losing its target.");
            Step(Command(2, CommandKind.Move, secondVictim, Cell(10, 10)));
            for (int i = 0; i < 200 && Find(1) != default; i++) Step();
            NavigationChecks.Check(Find(1) == default && At(world, secondVictim).Health == types[3].MaxHealth - 150,
                $"The mine failed to detonate against the submerged boat. HP: {At(world, secondVictim).Health}.");
            NavigationChecks.Check(!world.IsVisible(1, secondVictim), "The mine leaked a submerged target after detonation.");

            var buoyPoint = Cell(8, 10);
            Step(Command(1, CommandKind.UseAbility, layer, buoyPoint, "deploy-buoy"));
            for (int i = 0; i < 250 && Find(2) == default; i++) Step();
            var buoy = Find(2);
            NavigationChecks.Check(buoy.Id != default && buoy.Current == buoyPoint && Credits() == 50 &&
                world.IsVisible(1, secondVictim) && world.VisionSources.ToArray().Any(v => v.Id == buoy.Id) &&
                !types[2].Movable && types[2].Weapons.Count == 0,
                "The deployed buoy should be stationary, unarmed and supply both sight and sonar.");
        });

        test("Naval: mines attack amphibious vehicles only in water and ignore friendly hulls", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var mine = catalog.Units.Single(u => u.Id == "naval-mine");
            var amphibian = catalog.Units.Single(u => u.Id == "apc-mg");
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var grid = new NavigationGrid(20, 20, terrain: Enumerable.Range(0, 400).Select(i => i % 20 < 8 ? grass : water));
            using var world = new SimulationWorld([mine, amphibian], 20480, 20480, navigationGrid: grid);
            var device = world.AddInitialUnit(0, Cell(9, 10), 1);
            var friendly = world.AddInitialUnit(1, Cell(10, 10), 1);
            var enemy = world.AddInitialUnit(1, Cell(7, 10), 2);
            world.Step([
                new(1, 1, 1, CommandKind.SetStance, friendly, Amount: (int)UnitStance.HoldFire),
                new(1, 2, 1, CommandKind.SetStance, enemy, Amount: (int)UnitStance.HoldFire)
            ]);
            for (int i = 0; i < 20; i++) world.Step();
            NavigationChecks.Check(At(world, device).Current == Cell(9, 10) &&
                At(world, friendly).Health == amphibian.MaxHealth && At(world, enemy).Health == amphibian.MaxHealth,
                "The mine reacted to a beached enemy or a friendly amphibian.");
            world.Step([new(world.Tick + 1, 2, 2, CommandKind.Move, enemy, Cell(9, 10))]);
            for (int i = 0; i < 95 && Poses(world).Any(p => p.Id == device); i++) world.Step();
            NavigationChecks.Check(!Poses(world).Any(p => p.Id == device) &&
                At(world, enemy).Health == amphibian.MaxHealth - 150 && At(world, friendly).Health == amphibian.MaxHealth,
                "The mine did not detonate against the swimming amphibian or its blast damaged an ally.");
        });

        test("Naval: bow tubes align the ship, depart straight ahead and bend toward the target", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            byte water = catalog.Locomotion!.TerrainIndex("water");
            var grid = new NavigationGrid(20, 20, terrain: Enumerable.Repeat(water, 400));
            var engineer = catalog.Units.Single(unit => unit.Id == "engineer");
            foreach (string shipType in new[] { "low-profile-submarine", "faceted-frigate" })
            {
                var ship = catalog.Units.Single(u => u.Id == shipType);
                var target = new UnitDefinition("water-target", 10000, locomotor: ship.Locomotor, movable: false);
                var launch = Cell(8, 8);
                var aim = Cell(13, 7);
                var shipId = new EntityId(1);
                var targetId = new EntityId(2);
                var mountIndex = ship.Weapons.ToList().FindIndex(m => m.Weapon.BowLaunch);
                SimulationWorld Create()
                {
                    var world = new SimulationWorld([ship, target, engineer], 20480, 20480, navigationGrid: grid,
                        players: [new(1, "Blue", 4000), new(2, "Red")]);
                    world.AddInitialUnit(0, launch, 1);
                    world.AddInitialUnit(1, aim, 2);
                    if (shipType == "faceted-frigate") world.AddInitialUnit(2, Cell(6, 8), 1);
                    return world;
                }

                using var world = Create();
                if (shipType == "faceted-frigate")
                {
                    world.Step([new(1, 1, 1, CommandKind.StartUpgrade, new(3), TargetEntity: shipId, Action: "torpedo-pods")]);
                    for (int i = 0; i < 130; i++) world.Step();
                }
                else
                {
                    world.Step([new(1, 1, 1, CommandKind.UseAbility, shipId, Action: "submerge")]);
                    for (int i = 0; i < 24; i++) world.Step();
                }

                ProjectilePose Torpedo(SimulationWorld simulation)
                {
                    var shots = new ProjectilePose[simulation.ProjectileCount];
                    simulation.CopyProjectilePoses(shots);
                    return shots.FirstOrDefault(p => p.Mount == mountIndex);
                }
                NavigationChecks.Check(Torpedo(world) == default, $"{shipType} launched outside the bow arc without turning.");
                world.Step([new(world.Tick + 1, 1, 2, CommandKind.AttackTarget, shipId, TargetEntity: targetId)]);
                for (int i = 0; i < 85 && Torpedo(world) == default; i++) world.Step();
                var born = Torpedo(world);
                NavigationChecks.Check(born.Id > 0 && born.Current != launch, $"{shipType} did not launch from the bow.");
                var bow = born.Departure.BodyFacing;
                int Heading(int x, int y) => AirMovement.Heading(x, y);
                int HeadingError(int heading, int goal) => Math.Abs(((goal - heading + 512) & 1023) - 512);
                int bowHeading = Heading(bow.X, bow.Y);
                int aimHeading = Heading(aim.X - launch.X, aim.Y - launch.Y);
                int muzzleArc = ship.Weapons[mountIndex].Outlets is { Count: > 0 } ? 128 : 2;
                NavigationChecks.Check(HeadingError(bowHeading, aimHeading) <= 128 &&
                    HeadingError(Heading(born.Current.X - launch.X, born.Current.Y - launch.Y), bowHeading) <= muzzleArc,
                    $"{shipType} launched from outside its forward arc instead of aligning its hull.");
                world.Step();
                var straight = Torpedo(world);
                int straightHeading = Heading(straight.Current.X - born.Current.X, straight.Current.Y - born.Current.Y);
                NavigationChecks.Check(straight.Id == born.Id && HeadingError(straightHeading, bowHeading) <= 2,
                    $"{shipType}'s first torpedo segment was not parallel to the hull.");
                using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                world.Step(); restored.Step();
                var turning = Torpedo(world);
                int turnedHeading = Heading(turning.Current.X - straight.Current.X, turning.Current.Y - straight.Current.Y);
                NavigationChecks.Check(turning.Id == born.Id && turning == Torpedo(restored) &&
                    HeadingError(turnedHeading, aimHeading) < HeadingError(straightHeading, aimHeading),
                    $"{shipType}'s torpedo did not bend toward the target or changed course after restore.");
            }
        });

        test("Naval: a bow tube ignores a closer flank contact in favour of a target ahead", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var sub = catalog.Units.Single(u => u.Id == "low-profile-submarine");
            var target = new UnitDefinition("water-target", 10000, locomotor: sub.Locomotor, movable: false);
            byte water = catalog.Locomotion!.TerrainIndex("water");
            using var world = new SimulationWorld([sub, target], 16384, 16384,
                navigationGrid: new(16, 16, terrain: Enumerable.Repeat(water, 256)));
            var id = world.AddInitialUnit(0, Cell(8, 8), 1);
            world.AddInitialUnit(1, Cell(10, 8), 2);
            var forward = world.AddInitialUnit(1, Cell(8, 3), 2);
            world.Step([
                new(1, 1, 1, CommandKind.UseAbility, id, Action: "submerge"),
                new(1, 1, 2, CommandKind.SetStance, id, Amount: (int)UnitStance.HoldFire)
            ]);
            for (int i = 0; i < 24; i++) world.Step();
            world.Step([new(world.Tick + 1, 1, 3, CommandKind.SetStance, id, Amount: (int)UnitStance.Defensive)]);
            for (int i = 0; i < 20 && world.ProjectileCount == 0; i++) world.Step();
            NavigationChecks.Check(world.Events.ToArray().Any(e =>
                e.Kind == WorldEventKind.WeaponFired && e.Entity == id && e.TargetEntity == forward),
                "A flank contact prevented the torpedo from choosing a valid target ahead.");
        });

        test("Naval: torpedoes cannot cross land or hit an amphibian after it beaches", () =>
        {
            var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
            var submarine = catalog.Units.Single(unit => unit.Id == "low-profile-submarine");
            var ferry = catalog.Units.Single(unit => unit.Id == "bow-ramp-ferry");
            byte water = catalog.Locomotion!.TerrainIndex("water"), grass = catalog.Locomotion.TerrainIndex("grass");
            var terrain = Enumerable.Range(0, 400).Select(cell => cell % 20 is >= 12 and <= 13 ? grass : water);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogMode = FogMode.Visible },
                [submarine, ferry], 20480, 20480, navigationGrid: new(20, 20, terrain: terrain),
                players: [new(1, "Blue"), new(2, "Red")]);
            var sub = world.AddInitialUnit(0, Cell(8, 8), 1);
            var dry = world.AddInitialUnit(1, Cell(12, 6), 2);
            var acrossLand = world.AddInitialUnit(1, Cell(14, 8), 2);
            world.Step([new(1, 1, 1, CommandKind.UseAbility, sub, Action: "submerge")]);
            for (int i = 0; i < 12; i++)
            {
                world.Step();
                NavigationChecks.Check(world.ProjectileCount == 0, "A dry or land-separated target drew torpedo fire.");
            }
            world.Step([new(world.Tick + 1, 1, 2, CommandKind.ForceFire, sub, TargetEntity: dry)]);
            NavigationChecks.Check(world.ProjectileCount == 0 && At(world, dry).Health == ferry.MaxHealth, "Force fire bypassed the torpedo terrain restriction.");

            var launchPoint = new WorldPosition(12 * 1024 - 64, Cell(11, 8).Y);
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: launchPoint, UnitType: 1, Owner: 2)]);
            var runner = Poses(world).Single(p => p.Presentation.Owner == 2 && p.Id != dry && p.Id != acrossLand).Id;
            world.Step([new(world.Tick + 1, 1, 3, CommandKind.AttackTarget, sub, TargetEntity: runner)]);
            for (int i = 0; i < 45 && world.ProjectileCount == 0; i++) world.Step();
            NavigationChecks.Check(world.ProjectileCount == 1, "The submarine did not launch after aligning with the amphibian.");
            world.Step([new(world.Tick + 1, 2, 1, CommandKind.Move, runner, Cell(13, 8))]);
            for (int i = 0; i < 15; i++) world.Step();
            NavigationChecks.Check(At(world, runner).Current.X >= 12 * 1024 && At(world, runner).Health == ferry.MaxHealth &&
                At(world, acrossLand).Health == ferry.MaxHealth, "A torpedo damaged a beached amphibian or reached the far side of the bank.");
        });
    }

    private static WorldPosition Cell(int x, int y) => new(x * 1024 + 512, y * 1024 + 512);
    private static EntityPose At(SimulationWorld world, EntityId id) => Poses(world).Single(p => p.Id == id);
}
