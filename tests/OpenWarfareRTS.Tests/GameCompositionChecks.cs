using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Game;

internal static partial class GameCompositionChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Game composition: YAML lobby factions and production", Factions);
        test("Faction: per-seat starts, map profiles, closed seats and random resolution", FactionStarts);
        test("Faction: all skirmish starts, replay without AI files and changed sets", FactionFiles);
        test("Faction: producing variants and losing requirements", FactionProduction);
        test("Game composition: canonical MatchRecipe bytes and strict decoding", Codec);
        test("Game composition: built-in 3D base match and game manifest", BaseMatch);
        test("Game composition: built-in 3D AI commands and replay", WatershedOpponent);
        test("Game composition: 3D and isometric gunners share scatter and hit adjacent cells", Gunners);
        test("Game composition: both barracks train Graphite heavy infantry", Flamethrowers);
        test("Game composition: exosuit AttackMove engages on the way in both sandboxes", ExosuitAttackMove);
        test("Game composition: rigger builds, repairs and fights in both sandboxes", Riggers);
        test("Game composition: exosuit plasma replaces only the selected operator's turret", TurretOperators);
        test("Game composition: authored 3D map with and without terrain fog", AuthoredMatch);
        test("Game composition: authored 3D rally follows the start across restarts", AuthoredOpponent);
        test("Game composition: isometric recipe, swapped starts and independent restarts", Restart);
        test("Game composition: binding checks game, map, set and effective catalog", Identity);
        test("Game composition: binding ignores new defaults and uses no files", ChangedDefaults);
        test("Game composition: fixed slots, teams, diagnostics and cancellation", Validation);
        test("Game composition: compiled map, custom set and seat assignment", CompiledInputs);
        test("Game composition: M1, MapSource, compiled artifact and scene bundle", MapFormats);
    }

    private static void Factions()
    {
        var game = GameBuilder.Standard("iso").Build(LiveContent.Manifest("isometric/game.yaml"));
        var inputs = game.LoadDefaultMatch().WithDefaultBotProfile();
        var lobby = game.Lobby;
        NavigationChecks.Check(lobby.FactionFor(0) == "standard" && lobby.FactionFor(1) == "classic" &&
            lobby.LocalAi && lobby.InputDelay == 6, "Missing lobby defaults.");
        var request = new MatchRequest
        {
            Seed = 1, Seats = [Seat.Human(1, inputs.Map.Slots[0]) with { FactionId = "standard" },
                Seat.Bot(2, inputs.Map.Slots[1]) with { FactionId = "classic" }]
        };
        var match = game.Prepare(inputs, request).Require();
        var recipe = MatchRecipe.Read(match.Recipe.Write());
        var bound = game.Bind(inputs, recipe).Require();
        NavigationChecks.Check(recipe.Seats[1].Faction?.Id == "classic" && recipe.Digest == match.Recipe.Digest,
            "Faction missing in recipe.");
        var units = inputs.Map.Catalog.Units.ToList();
        foreach (var id in new[] { "barracks", "factory" })
        {
            int original = units.FindIndex(u => u.Id == id);
            int variant = bound.Buildings.Resolve(2, original);
            NavigationChecks.Check(bound.Buildings.Resolve(1, original) == original && units[variant].Id == "classic-" + id &&
                units[original].Build == units[variant].Build &&
                inputs.Map.Catalog.Presentations[original].Model != inputs.Map.Catalog.Presentations[variant].Model,
                "Invalid faction building " + id);
        }
        using var a = bound.CreateWorld();
        using var b = match.CreateWorld();
        var ai = bound.CreateBot(2);
        var other = match.CreateBot(2);
        for (int i = 0; i < 30; i++) { a.Step(ai.Plan(a)); b.Step(other.Plan(b)); }
        NavigationChecks.Check(a.Report() == b.Report(), "Faction AI diverged after binding.");
        byte[] snapshot = a.CaptureSnapshot();
        using var resumed = SimulationWorld.RestoreSnapshot(snapshot, () => bound.CreateWorld());
        NavigationChecks.Check(resumed.Report() == a.Report(), "Faction snapshot mismatch.");
        var different = game.Prepare(inputs, request with
        {
            Seats = [request.Seats[0], request.Seats[1] with { FactionId = "standard" }]
        }).Require();
        NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => different.CreateWorld()));
        Error(game.Prepare(inputs, request with { Seats = [request.Seats[0] with { FactionId = "missing" }] }),
            "seat.faction.invalid");
        Error(game.Prepare(inputs, request with { Seats = [request.Seats[0], Seat.Closed(2) with { FactionId = "classic" }] }),
            "seat.faction.invalid");
    }

    private static void Gunners()
    {
        var catalog = GameBuilder.Standard("sandbox3d").Build(GameManifest.Load("sandbox3d/game.yaml")).Catalog;
        var iso = GameManifest.Load(TestContent.Files, "isometric/game.yaml").LoadUnits();
        var units = catalog.Units;
        int Index(string id) => Enumerable.Range(0, units.Count).Single(i => units[i].Id == id);
        var glb = units[Index("match-gunner")];
        var sprite = iso.Units.Single(u => u.Id == "heavy-gunner");
        var a = glb.Weapons.Single().Weapon;
        var b = sprite.Weapons.Single().Weapon;
        NavigationChecks.Check(glb.Body == BodyShape.Circle(230) && sprite.Body == BodyShape.Circle(460),
            "The gunner should use the collision radius of its own sandbox.");
        NavigationChecks.Check(glb.MaxHealth == sprite.MaxHealth &&
            sprite.Passenger?.Slots == 2 && glb.Passenger?.Slots == 2 &&
            a.Range == b.Range && a.SplashRadius == b.SplashRadius && a.ScatterRadius == b.ScatterRadius &&
            a.Damage == b.Damage && a.Burst == b.Burst && a.BurstIntervalTicks == b.BurstIntervalTicks &&
            a.WindupTicks == b.WindupTicks && a.CooldownTicks == b.CooldownTicks && a.AnimationTicks == b.AnimationTicks,
            "The two sandbox gunners disagree on rules.");
        const int cell = WorldPosition.UnitsPerCell;
        using var world = new SimulationWorld(units, 14 * cell, 14 * cell);
        var source = world.AddInitialUnit(Index("match-gunner"), new(6 * cell, 10 * cell), 1);
        int target = Index("target-tank");
        foreach (int x in new[] { 5, 7 })
            world.AddInitialUnit(target, new(x * cell, 6 * cell), 2);
        world.Step([new WorldCommand(1, 0, 1, CommandKind.ForceFire, source, new(6 * cell, 6 * cell))]);
        while (world.Tick < 70) world.Step();
        var damage = Poses(world).Where(p => p.UnitType == target).Select(p => units[target].MaxHealth - p.Health).ToArray();
        NavigationChecks.Check(damage.Length == 2 && damage.All(d => d > 0),
            $"Expected both adjacent cells to take damage, got [{string.Join(", ", damage)}].");
    }

    private static void Flamethrowers()
    {
        Check(GameManifest.Load(TestContent.Files, "isometric/game.yaml").LoadUnits(), "barracks", "flamethrower", "heavy-gunner");
        Check(GameManifest.Load("sandbox3d/game.yaml").LoadUnits(), "match-barracks", "match-flamethrower", "match-gunner");

        static void Check(UnitCatalog catalog, string barracks, string id, string gunner)
        {
            const int cell = WorldPosition.UnitsPerCell;
            var units = catalog.Units.ToList();
            int building = units.FindIndex(u => u.Id == barracks);
            int type = units.FindIndex(u => u.Id == id);
            var heavy = units.Single(u => u.Id == gunner);
            var weapon = units[type].Weapons.Single().Weapon;
            NavigationChecks.Check(units[type].Passenger?.Slots == 2 && units[type].Body == heavy.Body &&
                weapon.SplashRadius > 0 && weapon.Range < heavy.Weapons.Single().Weapon.Range,
                $"{id} should be heavy infantry with short-range area damage.");
            using var world = new SimulationWorld(units, 16 * cell, 16 * cell, navigationGrid: new(16, 16),
                players: [new(1, "Blue", 5000)]);
            var producer = world.AddInitialUnit(building, new(7 * cell + cell / 2, 6 * cell), 1);
            var product = units[building].Products.Single(p => p.Unit == id);
            world.Step([new(1, 1, 1, CommandKind.EnqueueTask, producer, Action: product.Id)]);
            while (world.Count == 1 && world.Tick < 100) world.Step();
            NavigationChecks.Check(Poses(world).Any(p => p.UnitType == type), $"{barracks} failed to train {id}.");
        }
    }

    private static void ExosuitAttackMove()
    {
        Check(GameManifest.Load(TestContent.Files, "isometric/game.yaml").LoadUnits(), "heavy-gunner", "flamethrower", "turret-operator", "supply-truck");
        Check(GameManifest.Load("sandbox3d/game.yaml").LoadUnits(), "match-gunner", "match-flamethrower", "match-operator", "target-tank");

        static void Check(UnitCatalog catalog, string gunner, string flame, string trooper, string target)
        {
            const int cell = WorldPosition.UnitsPerCell;
            var units = catalog.Units.ToList();
            foreach (var (id, weapon) in new[] { (gunner, "heavy-gunner"), (flame, "flamethrower"), (trooper, "exo-lance"), (trooper, "exo-plasma") })
            {
                int type = units.FindIndex(u => u.Id == id);
                using var world = new SimulationWorld(units, 24 * cell, 16 * cell, players: [new(1, "Blue", 1000), new(2, "Red", 0)]);
                var source = world.AddInitialUnit(type, new(2 * cell, 8 * cell), 1);
                world.AddInitialUnit(units.FindIndex(u => u.Id == target), new(13 * cell, 10 * cell), 2);
                if (weapon == "exo-plasma")
                {
                    var upgrade = units[type].Upgrades.Single(u => u.Id == "plasma");
                    world.Step([new(1, 0, 1, CommandKind.StartUpgrade, source, TargetEntity: source, Action: upgrade.Id)]);
                    while (world.Tick < upgrade.Ticks) world.Step();
                }
                long start = world.Tick + 1;
                world.Step([new(start, 0, 2, CommandKind.AttackMove, source, new(21 * cell, 8 * cell))]);
                bool engaged = false;
                while (world.Tick < start + 350 && !engaged)
                {
                    world.Step();
                    foreach (var e in world.Events)
                        if (e.Entity == source && e.Kind == WorldEventKind.WeaponFired)
                            engaged = units[type].Weapons[e.Mount].Weapon.Id == weapon && e.SourcePosition.X < 13 * cell;
                }
                NavigationChecks.Check(engaged, $"{id} should fire {weapon} before passing the enemy on AttackMove.");
            }
        }
    }

    private static void Riggers()
    {
        Check(LiveContent.Manifest("isometric/game.yaml"), "rigger", "barracks", "construction-engineer", "supply-truck", "site-power");
        Check(GameManifest.Load("sandbox3d/game.yaml"), "match-rigger", "match-barracks", "match-engineer", "match-truck", "site-power-plant");

        static void Check(GameManifest game, string id, string barracks, string engineer, string target, string recipe)
        {
            const int cell = WorldPosition.UnitsPerCell;
            var catalog = game.LoadUnits();
            if (id == "rigger") game.LoadModels().ValidateUnits(catalog);
            var units = catalog.Units.ToList();
            int Type(string name) => units.FindIndex(u => u.Id == name);
            var unit = units[Type(id)];
            var original = units[Type(engineer)];
            NavigationChecks.Check(units[Type(barracks)].Products.Any(p => p.Unit == id) &&
                unit.Passenger?.Slots == 2 && unit.ConstructionRange == original.ConstructionRange &&
                original.Products.All(p => unit.Products.Any(q => q.Id == p.Id)) &&
                original.Abilities.All(a => unit.Abilities.Any(b => b.Id == a.Id && b.Kind == a.Kind)),
                $"{id} should be trainable and retain the engineer's actions.");
            using (var repair = new SimulationWorld(units, 12 * cell, 12 * cell, navigationGrid: new(12, 12),
                players: [new(1, "Blue", 5000)]))
            {
                repair.AddInitialUnit(Type(unit.Products.Single(p => p.Id == recipe).Unit), new(2 * cell, 2 * cell), 1);
                var producer = repair.AddInitialUnit(Type(barracks), new(5 * cell + cell / 2, 4 * cell), 1);
                var product = units[Type(barracks)].Products.Single(p => p.Unit == id);
                var truck = repair.AddInitialMapUnit(Type(target), new(8 * cell, 8 * cell), 1, false, initialHealth: 50);
                repair.Step([new(1, 1, 1, CommandKind.EnqueueTask, producer, Action: product.Id)]);
                while (repair.Count == 3 && repair.Tick < 400) repair.Step();
                var helper = Poses(repair).Single(p => p.UnitType == Type(id)).Id;
                repair.Step([new(repair.Tick + 1, 1, 2, CommandKind.RepairTarget, helper, TargetEntity: truck)]);
                for (int i = 0; i < 100; i++) repair.Step();
                NavigationChecks.Check(Poses(repair).Single(p => p.Id == truck).Health > 50, $"{id} did not repair its ally.");
            }
            using var world = new SimulationWorld(units, 24 * cell, 16 * cell, navigationGrid: new(24, 16),
                players: [new(1, "Blue", 5000), new(2, "Red", 0)]);
            var actor = world.AddInitialUnit(Type(id), new(3 * cell, 8 * cell), 1);
            var enemy = world.AddInitialUnit(Type(target), new(14 * cell, 10 * cell), 2);
            world.Step([new(1, 1, 1, CommandKind.PlanConstruction, actor, new(6 * cell, 8 * cell), Action: recipe)]);
            while (world.Tick < 700 && (world.Count == 2 || Poses(world).Any(p => p.Construction.Active))) world.Step();
            NavigationChecks.Check(world.Count == 3 && !Poses(world).Any(p => p.Construction.Active), $"{id} did not finish building.");
            world.Step([new(world.Tick + 1, 1, 2, CommandKind.AttackMove, actor, new(21 * cell, 9 * cell))]);
            long limit = world.Tick + 350;
            while (world.Tick < limit)
            {
                world.Step();
                foreach (var e in world.Events)
                    if (e.Entity == actor && e.Kind == WorldEventKind.WeaponFired &&
                        unit.Weapons[e.Mount].Weapon.Id == "rigger-carbine" && e.SourcePosition.X < 14 * cell)
                        return;
            }
            throw new InvalidOperationException($"{id} failed to fire during AttackMove at {enemy}.");
        }
    }

    private static void TurretOperators()
    {
        Check(GameManifest.Load("sandbox3d/game.yaml").LoadUnits(), "match-operator", "match-barracks");
        Check(GameManifest.Load(TestContent.Files, "isometric/game.yaml").LoadUnits(), "turret-operator", "barracks");

        static void Check(UnitCatalog catalog, string id, string producer)
        {
            const int cell = WorldPosition.UnitsPerCell;
            var units = catalog.Units;
            int index = units.ToList().FindIndex(u => u.Id == id);
            var type = units[index];
            var upgrade = type.Upgrades.Single(u => u.Id == "plasma");
            var lance = type.Weapons.Single(m => m.Weapon.Id == "exo-lance").Weapon;
            var plasma = type.Weapons.Single(m => m.Weapon.Id == "exo-plasma").Weapon;
            NavigationChecks.Check(units.Single(u => u.Id == producer).Products.Any(p => p.Unit == id)
                && type.Passenger?.Slots == 2 && lance.SplashRadius == 0 && plasma.SplashRadius > cell &&
                lance.Modifier("Mechanical") > plasma.Modifier("Mechanical") &&
                plasma.Modifier("Living") > lance.Modifier("Living") &&
                plasma.Modifier("Building") > lance.Modifier("Building"), "Wrong turret roles or production.");
            using var world = new SimulationWorld(units, 24 * cell, 24 * cell, players: [new(1, "Test", upgrade.Cost)]);
            var left = world.AddInitialUnit(index, new(6 * cell, 8 * cell), 1);
            var right = world.AddInitialUnit(index, new(16 * cell, 8 * cell), 1);
            world.Step([new WorldCommand(1, 0, 1, CommandKind.StartUpgrade, right, TargetEntity: right, Action: upgrade.Id)]);
            while (world.Tick < upgrade.Ticks) world.Step();
            var poses = Poses(world);
            NavigationChecks.Check(poses[0].Upgrade.Completed is null && poses[1].Upgrade.Completed == upgrade.Id &&
                poses[1].Id == right && poses[1].Presentation.Owner == 1 && poses[1].UnitType == index && poses[1].Health == type.MaxHealth,
                "The per-unit upgrade must preserve its owner, unit and health.");
            long order = world.Tick + 1;
            world.Step([new WorldCommand(order, 0, 2, CommandKind.ForceFire, left, new(6 * cell, 13 * cell)),
                        new WorldCommand(order, 0, 3, CommandKind.ForceFire, right, new(16 * cell, 13 * cell))]);
            var shots = new List<string>();
            while (world.Tick < order + 48)
            {
                world.Step();
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.WeaponFired)
                    {
                        string weapon = type.Weapons[e.Mount].Weapon.Id;
                        NavigationChecks.Check(weapon == (e.Entity == left ? lance.Id : plasma.Id), "Wrong active turret.");
                        shots.Add(weapon);
                    }
            }
            NavigationChecks.Check(shots.Count == 2 && shots.Distinct().Count() == 2, "Expected exactly one shot per operator.");
        }
    }

    // Independent pre-migration factory for the built-in scenario, including its original navigation grid.
    private static SimulationWorld OriginalWatershed(UnitCatalog catalog, bool verification)
    {
        const int Cell = WorldPosition.UnitsPerCell, Width = 64, Depth = 44;
        var grid = MakeGrid(catalog.Locomotion!.TerrainIndex("construction-slope"));
        (string Type, float X, float Y)[] start =
        [
            ("match-depot", 10.5f, 13), ("match-mine", 6.5f, 8.5f),
            ("match-truck", 10, 8.5f), ("match-engineer", 13, 11), ("rifleman", 14.5f, 9.5f)
        ];

        WorldPosition Point(uint player, float westX, float westY)
        {
            int x = (int)(westX * Cell), y = (int)(westY * Cell);
            var point = player == 1 ? new WorldPosition(x, y) : new(Width * Cell - x, Depth * Cell - y);
            return point with { Elevation = grid.SurfaceElevationAt(point) };
        }

        var world = SimulationWorld.CreateWithMechanics(new()
        {
            FogMode = FogMode.Hidden, FogCellSize = Cell, TerrainOccludesFog = true,
            TerrainOccludesVision = true, DownhillVision = true
        }, catalog.Units, Width * Cell, Depth * Cell, navigationGrid: grid, players: [new(1, "Синие"), new(2, "Красные")]);
        try
        {
            world.RestrictCommandsToPlayers();
            var types = catalog.Units.Select((type, index) => (type.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
            for (uint player = 1; player <= 2; player++)
                foreach (var (type, x, y) in start)
                {
                    int index = types[type];
                    world.AddInitialMapUnit(index, Point(player, x, y), player, isStart: true,
                        quarterTurns: catalog.Units[index].Footprint is null ? 0 : player == 1 ? 0 : 2,
                        initialHealth: verification && type == "match-truck" ? catalog.Units[index].MaxHealth / 2 : null);
                }
            // Flat ground along both approaches to the ridge, outside the starting yards.
            for (uint side = 1; side <= 2; side++)
            {
                world.AddInitialMapUnit(types["civilian-house"], Point(side, 15.5f, 20.5f), 0, false);
                world.AddInitialMapUnit(types["civilian-clinic"], Point(side, 32, 13), 0, false);
            }
            if (verification)
                world.AddInitialMapUnit(types["match-power-plant"], Point(1, 47, 8), 2, isStart: false);
            return world;
        }
        catch { world.Dispose(); throw; }

        static NavigationGrid MakeGrid(byte constructionSlope)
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

    private static void BaseMatch()
    {
        var manifest = GameManifest.Load("sandbox3d/game.yaml");
        var files = manifest.Files;
        var armor = ArmorCatalog.Load([files.Read("armor.yaml")]);
        var manual = UnitCatalog.Load([files.Read("units.yaml"), files.Read("base-match-units.yaml")],
            LocomotionCatalog.Load([files.Read("terrain.yaml")]),
            WeaponCatalog.Load([files.Read("weapons.yaml")], armor), armor);
        var game = GameBuilder.Standard("sandbox3d").Build(manifest);
        var catalog = game.Catalog;
        if (manual.Summary != catalog.Summary) throw new Exception("3D catalog drifted from LoadScenarioCatalog.");
        using var original = OriginalWatershed(manual, false);
        var scenario = BaseMatchScenario.Watershed(game, manifest);
        var match = scenario.Prepare();
        var recipe = match.Recipe;
        NavigationChecks.Check(recipe.MapId == "watershed" && recipe.StartSetId == "watershed" &&
            recipe.Seats is [{ WorldName: "Синие", StartId: "blue" }, { WorldName: "Красные", StartId: "red" }] &&
            recipe.Authority == CommandAuthority.Players, "Built-in recipe lost player identity.");
        using var migrated = match.CreateWorld();
        var poses = Poses(original);
        var players = new PlayerPose[original.PlayerCount];
        original.CopyPlayers(players);
        if (players is not [{ Id: 0 }, { Id: 1, Name: "Синие", Credits: 0 }, { Id: 2, Name: "Красные", Credits: 0 }])
            throw new Exception("Unexpected players or credits in the built-in 3D match.");
        string[] initial = ["match-depot", "match-mine", "match-truck", "match-engineer", "rifleman"];
        var expected = new List<(uint Owner, string Type)>();
        foreach (uint player in new uint[] { 1, 2 })
            expected.AddRange(initial.Select(type => (player, type)));
        expected.AddRange([(0, "civilian-house"), (0, "civilian-clinic"), (0, "civilian-house"), (0, "civilian-clinic")]);
        if (!poses.Select(p => (p.Presentation.Owner, manual.Units[p.UnitType].Id)).SequenceEqual(expected))
            throw new Exception("Unexpected spawn order, types or ownership in the built-in 3D match.");
        Compare(original, migrated, restricted: true);
        using var fixture = OriginalWatershed(manual, true);
        using var hud = BaseMatchScenario.Watershed(game, manifest, verification: true).CreateWorld();
        Compare(fixture, hud, restricted: true);

        Error(game.Prepare(scenario.Inputs, new()
        {
            Seed = 1, Seats = [Seat.Human(1, "blue") with { WorldName = " " }]
        }), "seat.name.invalid");
        var yaml = files.Read("start-sets/watershed.yaml");
        var straight = StartingSet.Load(new(yaml.Name, yaml.Text.Replace(", reverseQuarterTurns: 2", "")));
        NavigationChecks.Check(straight.Fingerprint != recipe.StartSetFingerprint, "Reverse rotation was not hashed.");
        var explicitZero = StartingSet.Load(new(yaml.Name, yaml.Text.Replace("reverseQuarterTurns: 2", "reverseQuarterTurns: 0")));
        NavigationChecks.Check(straight.Fingerprint == explicitZero.Fingerprint, "Zero rotation changed the set fingerprint.");
        var invalid = StartingSet.Load(new(yaml.Name, yaml.Text.Replace("type: match-depot", "type: match-truck")));
        NavigationChecks.Reject<DeclarativeContent.ContentException>(() =>
            scenario.Map.Prepare(new Dictionary<string, PlayerDefinition> { ["red"] = new(2, "Red") }, invalid));
        NavigationChecks.Reject<DeclarativeContent.ContentException>(() =>
            StartingSet.Load(new(yaml.Name, yaml.Text.Replace("reverseQuarterTurns: 2", "reverseQuarterTurns: 4"))));
    }

    private static void WatershedOpponent()
    {
        var manifest = GameManifest.Load("sandbox3d/game.yaml");
        var game = GameBuilder.Standard("sandbox3d").Build(manifest);
        var scenario = BaseMatchScenario.Watershed(game, manifest);
        var opponent = BaseMatchScenario.Watershed(game, manifest, withBot: true).Prepare();
        var bot = opponent.Recipe.Seats[1].Bot!;
        NavigationChecks.Check(bot.Start.Center == scenario.Base(2) && bot.Start.Rally == scenario.Point(2, 20, 12) &&
            bot.Start.Objective == scenario.Base(1), "Watershed AI route changed.");
        using var session = opponent.StartLocal(new(Realtime: false, EndTick: 650));
        var report = session.Completion.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        var orders = session.GetCommandLog();
        using var legacy = OriginalWatershed(game.Catalog, false);
        var planner = new SkirmishAi(2, SkirmishAiCatalog.Load(manifest.Files.Read("base-match-ai.yaml"), game.Catalog, "ridge-skirmish"),
            game.Catalog.Units, new(53 * 1024, 32 * 1024), new(44 * 1024, 32 * 1024), new(11 * 1024, 12 * 1024));
        int offset = 0;
        while (legacy.Tick < 650)
        {
            var commands = planner.Plan(legacy);
            foreach (var command in commands)
            {
                NavigationChecks.Check(offset < orders.Length, $"Missing bot command at tick {legacy.Tick + 1}.");
                var actual = orders[offset++];
                NavigationChecks.Check(command == actual with { Recipients = command.Recipients } &&
                    (command.Recipients?.Ids.ToArray() ?? []).SequenceEqual(actual.Recipients?.Ids.ToArray() ?? []),
                    $"Watershed bot commands changed at tick {legacy.Tick + 1}.");
            }
            legacy.Step(commands);
        }
        NavigationChecks.Check(offset == orders.Length && legacy.Report() == report, "Watershed AI simulation changed.");
        using var replay = game.Bind(scenario.Inputs, opponent.Recipe).Require().CreateWorld(workers: 4);
        NavigationChecks.Check(orders.Length > 0 && DiagnosticScenario.Run(replay, 650, orders) == report,
            "Watershed replay diverged without the AI profile.");
    }

    private static void AuthoredMatch()
    {
        // Small projection with the RidgePass starts. No dependency on a Godot import or cached bundles.
        var manifest = GameManifest.Load("sandbox3d/game.yaml");
        var game = GameBuilder.Standard("sandbox3d").Build(manifest);
        var catalog = game.Catalog;
        var layer = new MapLayer(["ground"], new int[36 * 24]);
        var source = new MapSource("ridge-test", true, 36, 24, layer, layer,
            [new("west", new(5632, 12288)), new("east", new(31232, 12288), true)],
            [new("ridge-mine", "match-mine", new(18944, 12800), "neutral")],
            surface: new MapSurfaceCell[36 * 24]);
        var compiled = MapCompiler.Compile(source, catalog);
        var start = MapScenario.PrepareDefault(compiled.Map, manifest.Files.Read, null, manifest.Settings.Match.DefaultStartSet);
        var inputs = game.FromCompiled(compiled, StartingSet.Load(manifest.Files.Read(manifest.Settings.Match.DefaultStartSet)));
        foreach (var fog in new[] { FogMode.Visible, FogMode.Hidden })
        {
            var scenario = new BaseMatchScenario(game, inputs, false) { Visibility = fog };
            using var original = scenario.CreateWorld();
            bool hidden = fog == FogMode.Hidden;
            using var reference = start.CreateWorld(new GameplayMechanics {
                FogMode = fog, FogCellSize = hidden ? 1024 : null, TerrainOccludesVision = hidden,
                TerrainOccludesFog = hidden, DownhillVision = hidden }, workers: 4);
            var poses = Poses(original);
            if (poses[0].Current.X != 31232 || poses[0].Presentation.Owner != 1 ||
                poses[4].Current.X != 5632 || poses[4].Presentation.Owner != 2 || (original.Fog != null) != hidden)
                throw new Exception("3D starts must be assigned in ordinal slot order with the selected fog.");
            Compare(original, reference, restricted: false);
            var prepared = game.Prepare(inputs, new()
            {
                Seed = 1, Seats = [Seat.Human(1, "east"), Seat.Human(2, "west")],
                Fog = fog, Authority = CommandAuthority.LocalSandbox,
                Vision = new(TerrainOccludesVision: true, TerrainOccludesFog: true, DownhillVision: true)
            }).Require();
            using var expected = scenario.CreateWorld();
            using var actual = game.Bind(inputs, prepared.Recipe).Require().CreateWorld(4);
            Compare(expected, actual, restricted: false);
        }
    }

    private static void AuthoredOpponent()
    {
        var manifest = GameManifest.Load("sandbox3d/game.yaml");
        var game = GameBuilder.Standard("sandbox3d").Build(manifest);
        var layer = new MapLayer(["ground"], new int[48 * 32]);
        var source = new MapSource("ridge-duel", true, 48, 32, layer, layer,
            [new("west", new(10752, 9216)), new("east", new(38400, 23552), true)],
            [new("scout", "rifleman", new(24064, 15872), "neutral", HealthVariant: new("guide", 180))],
            surface: Enumerable.Repeat(new MapSurfaceCell(512), 48 * 32).ToArray());
        var compiled = MapCompiler.Compile(source, game.Catalog);
        var set = StartingSet.Load(manifest.Files.Read(manifest.Settings.Match.DefaultStartSet));
        var inputs = game.FromCompiled(compiled, set);
        var west = new WorldPosition(16896, 17920, 512);
        var withBot = inputs.WithRally("west", west with { Elevation = 999 }).WithDefaultBotProfile();
        var scenario = new BaseMatchScenario(game, withBot, true)
        {
            Visibility = FogMode.Explored, DownhillVision = false, ColoredRadar = true,
            RadarStyle = ContactDisplayStyle.IdentifiedModels
        };
        var match = scenario.Prepare();
        var recipe = match.Recipe;
        var bot = recipe.Seats[1].Bot!;
        NavigationChecks.Check(recipe.Authority == CommandAuthority.LocalSandbox &&
            recipe.Fog == FogMode.Explored && recipe.Vision is { DownhillVision: false, TerrainOccludesVision: true,
                TerrainOccludesFog: true, ColoredRadar: true, RadarStyle: ContactDisplayStyle.IdentifiedModels } &&
            bot.ProfileId == "ridge-skirmish" && bot.Start.Rally == west && bot.Start.Center == scenario.Base(2) &&
            bot.Start.Objective == scenario.Base(1), "Authored start, elevation, permissions or fog changed.");
        using var world = match.CreateWorld();
        NavigationChecks.Check(compiled.Map.Catalog.Units[Poses(world).Single(p => p.Presentation.Owner == 0).UnitType].MaxHealth == 180,
            "The 3D match lost its local health variant.");

        var swapped = new MatchRequest { Seed = 1, Seats = [Seat.Human(1, "west"), Seat.Bot(2, "east")] };
        Error(game.Prepare(withBot, swapped), "ai.rally.missing");
        Error(game.Prepare(withBot, swapped with
        {
            Seats = [Seat.Human(1, "east", team: 1), Seat.Bot(2, "west", team: 1)]
        }), "ai.rally.invalid");
        NavigationChecks.Reject<ArgumentException>(() => inputs.WithRally("other", west));
        NavigationChecks.Reject<ArgumentOutOfRangeException>(() => inputs.WithRally("west", new(-1, 0)));
        var east = new WorldPosition(32256, 12800, 512);
        var both = withBot.WithRally("east", east);
        var reversed = game.Prepare(both, swapped).Require().Recipe.Seats[1].Bot!.Start;
        NavigationChecks.Check(reversed.Rally == east && reversed.Center == scenario.Base(1) &&
            reversed.Objective == scenario.Base(2), "The marker followed the player instead of the start.");

        scenario.Visibility = FogMode.Visible;
        var changed = scenario.Prepare();
        NavigationChecks.Check(!changed.Recipe.Vision.TerrainOccludesFog && changed.Recipe.Vision.ColoredRadar &&
            changed.Recipe.Vision.RadarStyle == recipe.Vision.RadarStyle && recipe.Fog == FogMode.Explored,
            "Changing menu settings mutated an existing match or reset radar.");
        var bound = game.Bind(withBot.WithRally("west", east), recipe).Require();
        using var first = match.StartLocal(new(Realtime: false, EndTick: 100));
        using var second = bound.StartLocal(new(Workers: 4, Realtime: false, EndTick: 100));
        var report = first.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        var restarted = second.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        var log = first.GetCommandLog();
        NavigationChecks.Check(bound.Recipe.Seats[1].Bot!.Start.Rally == west && report == restarted &&
            log.Length > 0 && log.SequenceEqual(second.GetCommandLog()), "The bot reused state or re-read a changed marker.");
        using var playback = game.Bind(inputs, MatchRecipe.Read(recipe.Write())).Require().CreateWorld();
        NavigationChecks.Check(DiagnosticScenario.Run(playback, 100, log) == report, "Playback required a scene or a planner.");
    }

    private static void Codec()
    {
        var manifest = GameManifest.Load("sandbox3d/game.yaml");
        var game = GameBuilder.Standard("игра").Build(manifest);
        var inputs = BaseMatchScenario.Watershed(game, manifest, withBot: true).Inputs;
        var seats = new[] { Seat.Human(1, inputs.Map.Slots[0], 4) with { WorldName = "Синий" },
            Seat.Bot(2, inputs.Map.Slots[1]), Seat.Closed(3), Seat.Closed(4), Seat.Closed(5),
            Seat.Closed(6), Seat.Closed(7), Seat.Closed(8) };
        var request = new MatchRequest { Seed = ulong.MaxValue, Seats = seats, Fog = FogMode.Explored,
            Vision = new(512, 7, true, true, true, true, ContactDisplayStyle.IdentifiedModels) };
        var prepared = game.Prepare(inputs, request).Require();
        var bytes = prepared.Recipe.Write();
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        MatchRecipe recipe;
        try
        {
            var alternate = (System.Globalization.CultureInfo)culture.Clone();
            alternate.NumberFormat.NumberGroupSeparator = "_";
            alternate.NumberFormat.NegativeSign = "−";
            System.Globalization.CultureInfo.CurrentCulture = alternate;
            recipe = MatchRecipe.Read(bytes);
            NavigationChecks.Check(bytes.SequenceEqual(recipe.Write()), "Recipe changed with culture.");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
        var reversed = game.Prepare(inputs, request with { Seats = seats.Reverse().ToArray() }).Require();
        NavigationChecks.Check(bytes.SequenceEqual(reversed.Recipe.Write()) && recipe.Digest == prepared.Recipe.Digest &&
            recipe.Seats.SequenceEqual(prepared.Recipe.Seats) && recipe.Vision == request.Vision, "Unstable canonical recipe.");
        using var a = prepared.CreateWorld();
        using var b = game.Bind(inputs, recipe).Require().CreateWorld();
        NavigationChecks.Check(a.Report() == b.Report(), "Initial state differs after decoding.");
        var utf8 = System.Text.Encoding.UTF8;
        string data = utf8.GetString(bytes);
        foreach (string changed in new[] { data + " ", data[..^1], data.Insert(1, "\"unknown\":1,"),
            data.Insert(1, "\"version\":1,"), data.Replace("\"version\":1", "\"version\":2"),
            data.Replace("\"player\":2", "\"player\":1"), data.Replace("identified", "invalid") })
            NavigationChecks.Reject<InvalidDataException>(() => MatchRecipe.Read(utf8.GetBytes(changed)));
        NavigationChecks.Reject<InvalidDataException>(() => MatchRecipe.Read(new byte[MatchRecipe.MaximumBytes + 1]));
        var center = recipe.Seats[1].Bot!.Start.Center;
        var tampered = data.Replace($"\"center\":[{center.X},", "\"center\":[0,");
        Error(game.Bind(inputs, MatchRecipe.Read(utf8.GetBytes(tampered))), "ai.route.invalid");
    }

    private static void Restart()
    {
        var manifest = TestContent.Manifest("isometric/game.yaml");
        var game = GameBuilder.Standard("iso").Build(manifest);
        var inputs = game.LoadDefaultMatch();
        Seat[] seats = [Seat.Human(2, "blue"), Seat.Human(1, "red")];
        var match = game.Prepare(inputs, new()
        {
            Seed = ulong.MaxValue, Seats = seats, TickRate = 30, SpeedPerTick = 144, Fog = FogMode.Hidden,
            Vision = new(FogVisibilityHoldTicks: 7, ColoredRadar: true)
        }).Require();
        seats[0] = Seat.Closed(2);
        var recipe = match.Recipe;
        NavigationChecks.Check(recipe.Seats is [{ PlayerId: 1, StartId: "red", WorldName: "Синий" },
            { PlayerId: 2, StartId: "blue", WorldName: "Красный" }], "Recipe retained UI state or lost player IDs.");
        using var first = match.CreateWorld();
        var initial = first.Report();
        first.Step([new WorldCommand(1, 1, 1, CommandKind.Move, new(5), new(40960, 28672))]);
        NavigationChecks.Check(first.Tick == 1 && first.Events.Length == 0, "Owner order rejected.");
        first.Step([new WorldCommand(2, 1, 2, CommandKind.Move, new(2), new(40960, 28672))]);
        NavigationChecks.Check(first.Events is [{ Kind: WorldEventKind.CommandDenied }], "Foreign order accepted.");

        var other = GameBuilder.Standard("iso").Build(manifest);
        var rebound = other.Bind(other.LoadDefaultMatch(), recipe).Require();
        using var replay = rebound.CreateWorld(4);
        using var second = match.CreateWorld();
        NavigationChecks.Check(second.Report() == initial && replay.Report() == initial && first.Tick == 2, "World state leaked across starts.");
        Compare(second, replay, restricted: true);
        using var reference = inputs.Map.Prepare(new Dictionary<string, PlayerDefinition>
        {
            ["red"] = new(1, "Синий"), ["blue"] = new(2, "Красный")
        }, inputs.StartSet, ulong.MaxValue).CreateWorld(new GameplayMechanics
        {
            FogMode = FogMode.Hidden, FogCellSize = 1024, FogVisibilityHoldTicks = 7, ColoredRadar = true
        }, speedPerTick: 144, tickRate: 30, restrictPlayerCommands: true);
        using var actual = rebound.CreateWorld();
        Compare(reference, actual, restricted: true);
    }

    private static void Identity()
    {
        var manifest = TestContent.Manifest("isometric/game.yaml");
        var game = GameBuilder.Standard("iso").Build(manifest);
        var inputs = game.LoadDefaultMatch();
        var request = new MatchRequest { Seed = 1, Seats = [Seat.Human(1, "blue"), Seat.Human(2, "red")] };
        var recipe = game.Prepare(inputs, request).Require().Recipe;
        Error(GameBuilder.Standard("other").Build(manifest).Bind(inputs, recipe), "game.mismatch");
        var other = GameBuilder.Standard("iso").Build(TestContent.Manifest("topdown/game.yaml"));
        Error(other.Bind(other.LoadDefaultMatch(), recipe), "content.mismatch");
        Error(game.Prepare(other.LoadDefaultMatch(), request), "content.mismatch");
        var source = MapSource.FromM1(manifest.Files.Read(manifest.Settings.Match.DefaultMap), game.Catalog);
        var compiled = MapCompiler.Compile(source, game.Catalog);
        NavigationChecks.Reject<ArgumentException>(() => other.FromCompiled(compiled, inputs.StartSet));
        NavigationChecks.Reject<ArgumentException>(() => game.FromCompiled(compiled));
        var set = manifest.Files.Read(manifest.Settings.Match.DefaultStartSet);
        MatchInputs WithSet(string text) => game.FromCompiled(compiled, StartingSet.Load(set with { Text = text }));
        Error(game.Bind(WithSet(set.Text.Replace("id: supply", "id: custom")), recipe), "set.mismatch");
        Error(game.Bind(WithSet(set.Text.Replace("5000", "5001")), recipe), "set.fingerprint.mismatch");
        MatchInputs WithMap(string id, IReadOnlyList<MapSlotSource> slots) => game.FromCompiled(MapCompiler.Compile(
            new(id, true, source.Width, source.Height, source.Terrain, source.Visual, slots, source.Objects), game.Catalog), inputs.StartSet);
        Error(game.Bind(WithMap("other", source.Slots), recipe), "map.mismatch");
        var changed = source.Slots.ToArray();
        changed[0] = changed[0] with { Reverse = !changed[0].Reverse };
        Error(game.Bind(WithMap(source.Id, changed), recipe), "map.gameplay.mismatch");

        var layer = new MapLayer(["grass"], new int[144]);
        MatchInputs Variant(int hp) => game.FromCompiled(MapCompiler.Compile(new("variant", false, 12, 12, layer, layer,
            [new("blue"), new("red")], [new("elite", "rifleman", new(5120, 1024), "blue", HealthVariant: new("elite", hp))]), game.Catalog));
        var original = Variant(180);
        var variant = game.Prepare(original, request).Require();
        Error(game.Bind(Variant(181), variant.Recipe), "content.effective.mismatch");
        using var world = variant.CreateWorld();
        NavigationChecks.Check(original.Map.Catalog.Units[Poses(world).Single().UnitType].MaxHealth == 180, "Lost map-local unit type.");
    }

    private static void ChangedDefaults()
    {
        var files = new Dictionary<string, string>
        {
            ["game.yaml"] = "Version: 1\nTitle: Example\nRules: [units.yaml]\nTerrain: [terrain.yaml]\nSettings: [settings.yaml]",
            ["units.yaml"] = "scout: {Health: {HP: 100}}",
            ["terrain.yaml"] = "grass: {Terrain: {Default: true}}\nfoot: {Locomotor: {Terrain: {grass: {}}}}",
            ["settings.yaml"] = "Simulation: {TickRate: 30, SpeedPerTick: 150}"
        };
        var provider = new ContentFiles(path => files[path], _ => null);
        var original = GameBuilder.Standard("example").Build(GameManifest.Load(provider));
        files["settings.yaml"] = "Simulation: {TickRate: 40, SpeedPerTick: 200}";
        var updated = GameBuilder.Standard("example").Build(GameManifest.Load(provider));
        files.Clear();
        var ground = new MapLayer(["grass"], new int[96]);
        var source = new MapSource("fixture", false, 12, 8, ground, ground, [new("north")],
            [new("first", "scout", new(1536, 1536), "north")]);
        var inputs = original.FromCompiled(MapCompiler.Compile(source, original.Catalog));
        var request = new MatchRequest { Seed = 42, Seats = [Seat.Human(1, "north")] };
        var recorded = original.Prepare(inputs, request).Require();
        using var fresh = updated.Prepare(inputs, request).Require().CreateWorld();
        using var bound = updated.Bind(inputs, MatchRecipe.Read(recorded.Recipe.Write())).Require().CreateWorld();
        NavigationChecks.Check(fresh.TickRate == 40 && fresh.SpeedPerTick == 200 && bound.TickRate == 30 &&
            bound.SpeedPerTick == 150, "Bind reapplied new defaults.");
        using var expected = recorded.CreateWorld();
        Compare(expected, bound, restricted: true);
    }

    private static void Validation()
    {
        var manifest = TestContent.Manifest("topdown/game.yaml");
        var builder = GameBuilder.Standard("test");
        var stop = new CancellationToken(canceled: true);
        NavigationChecks.Reject<OperationCanceledException>(() => builder.Build(manifest, stop));
        var game = builder.Build(manifest);
        NavigationChecks.Reject<InvalidOperationException>(() => builder.Build(manifest));
        var inputs = game.LoadMatch("test/maps/fixture.yaml");
        NavigationChecks.Reject<ArgumentException>(() => game.LoadMatch("test/maps/fixture.yaml", manifest.Settings.Match.DefaultStartSet));
        var request = new MatchRequest { Seed = 1, Seats = [Seat.Human(1, "blue", 1), Seat.Closed(2), Seat.Human(3, "red", 1)] };
        var match = game.Prepare(inputs, request).Require();
        using var world = game.Bind(inputs, MatchRecipe.Read(match.Recipe.Write())).Require().CreateWorld();
        NavigationChecks.Check(world.AreAllied(1, 3) && Poses(world)[1].Presentation.Owner == 3 && match.Recipe.StartSetId == null,
            "Missing fixed slot, team or player renumbered.");
        MatchResult Seats(params Seat[] seats) => game.Prepare(inputs, request with { Seats = seats });
        Error(Seats(Seat.Human(1, "blue")), "seat.start.missing");
        Error(Seats(Seat.Human(1, "blue"), Seat.Human(1, "red")), "seat.duplicate");
        Error(Seats(Seat.Human(1, "blue"), Seat.Human(2, "blue")), "seat.start.duplicate");
        Error(Seats(Seat.Human(1, "unknown")), "seat.start.unknown");
        Error(Seats(Seat.Human(0, "blue")), "seat.invalid");
        Error(game.Prepare(inputs, request with { TickRate = 0 }), "tick-rate.invalid");
        Error(game.Prepare(inputs, request with { SpeedPerTick = 1025 }), "speed.invalid");
        Error(game.Prepare(inputs, request with { Vision = new(FogCellSize: 0) }), "vision.invalid");
        Error(game.Prepare(game.LoadDefaultMatch(), request with { Seats = [Seat.Closed(1)] }), "seat.start.missing");
        NavigationChecks.Reject<OperationCanceledException>(() => game.LoadDefaultMatch(stop));
        NavigationChecks.Reject<OperationCanceledException>(() => game.Prepare(inputs, request, stop));
        NavigationChecks.Reject<OperationCanceledException>(() => game.Bind(inputs, match.Recipe, stop));
        NavigationChecks.Reject<OperationCanceledException>(() => match.CreateWorld(stop: stop));
    }

    private static void Error(MatchResult result, string code)
    {
        NavigationChecks.Check(result.Value is null && result.Diagnostics.Single().Code == code, $"Expected {code}, got {result.Diagnostics.FirstOrDefault()}.");
        NavigationChecks.Reject<InvalidDataException>(() => result.Require());
    }

    private static void CompiledInputs()
    {
        var manifest = TestContent.Manifest("isometric/game.yaml");
        var game = GameBuilder.Standard("test").Build(manifest);
        var settings = manifest.Settings.Match;
        var compiled = MapCompiler.Load(manifest.Files.Read(settings.DefaultMap), game.Catalog);
        var normal = game.LoadCompiledMatch(compiled, settings.DefaultMap);
        var defaults = MatchRequest.ForMap(normal.Map, 17);
        NavigationChecks.Check(defaults.Seed == 17 && defaults.Authority == CommandAuthority.Players &&
            defaults.Seats.Select(s => s.StartId).SequenceEqual(normal.Map.Slots) &&
            defaults.Seats.All(s => !s.IsBot) && normal.StartSet!.Fingerprint == game.LoadDefaultMatch().StartSet!.Fingerprint,
            "The default request must preserve the manifest set, map order and player authority.");

        var set = manifest.Files.Read(settings.DefaultStartSet);
        var custom = game.LoadCompiledMatch(compiled, settings.DefaultMap, "other.yaml", name =>
            name == "other.yaml" ? set with { Text = set.Text.Replace("id: supply", "id: alternate") }
                : throw new InvalidOperationException(name));
        var request = MatchRequest.ForMap(custom.Map, 17, (id, start) =>
            id == 1 ? Seat.Closed(id) : Seat.Human(id, start, 2));
        var recipe = game.Prepare(custom, request).Require().Recipe;
        NavigationChecks.Check(recipe.StartSetId == "alternate" && recipe.Seats[0].StartId is null &&
            recipe.Seats[1] is { PlayerId: 2, Team: 2 } && recipe.Seats[1].StartId == custom.Map.Slots[1],
            "A custom set or the player numbering was lost.");
        NavigationChecks.Reject<OperationCanceledException>(() =>
            game.LoadCompiledMatch(compiled, settings.DefaultMap, read: _ => throw new Exception(), stop: new(true)));
    }

    private static void MapFormats()
    {
        var manifest = TestContent.Manifest("topdown/game.yaml");
        var game = GameBuilder.Standard("topdown").Build(manifest);
        var source = manifest.Files.Read("test/maps/fixture.yaml");
        var compiled = MapCompiler.Load(source, game.Catalog);
        var scene = new SceneMapBundle(1, "res://map.tscn", "res://game.yaml",
            SceneMapBundle.DataName(compiled.DataFingerprint, game.ContentFingerprint), compiled.DataFingerprint,
            game.ContentFingerprint, new() { ["res://map.tscn"] = new string('A', 64) });
        var files = new Dictionary<string, string>
        {
            [source.Name] = source.Text, ["fixed.mapsource.json"] = compiled.Source.Write(),
            ["maps/" + scene.Data] = compiled.Write(), ["maps/fixed.scenemap.json"] = scene.Write()
        };
        var legacy = MapScenario.PrepareDefault(compiled.Map, manifest.Files.Read, null, null);
        foreach (var path in files.Keys)
        {
            var inputs = game.LoadMatch(path, null, name => new(name, files[name]));
            var prepared = game.Prepare(inputs, new()
            {
                Seed = 1, Seats = [Seat.Human(1, "blue"), Seat.Human(2, "red")], Authority = CommandAuthority.LocalSandbox
            }).Require();
            using var expected = legacy.CreateWorld();
            using var actual = prepared.CreateWorld(4);
            Compare(expected, actual, restricted: false);
        }
    }

    private static EntityPose[] Poses(SimulationWorld world)
    {
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        return poses;
    }

    private static void Compare(SimulationWorld original, SimulationWorld candidate, bool restricted)
    {
        if (original.PlayerCommandsRestricted != restricted || candidate.PlayerCommandsRestricted != restricted)
            throw new Exception("Unexpected command authority.");
        for (int tick = 0; tick <= 8; tick++)
        {
            if (tick > 0) { original.Step(); candidate.Step(); }
            if (original.Report() != candidate.Report() || !Poses(original).SequenceEqual(Poses(candidate)))
                throw new Exception($"World or poses differ at tick {tick}: {original.Report()} / {candidate.Report()}");
        }
    }
}
