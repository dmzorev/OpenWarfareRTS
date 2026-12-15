using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Game;

internal static class GameCompositionChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Game composition: built-in 3D base match and game manifest", BaseMatch);
        test("Game composition: 3D and isometric gunners share scatter and hit adjacent cells", Gunners);
        test("Game composition: authored 3D map with and without terrain fog", AuthoredMatch);
        test("Game composition: isometric recipe, swapped starts and independent restarts", Restart);
        test("Game composition: binding checks game, map, set and effective catalog", Identity);
        test("Game composition: binding ignores new defaults and uses no files", ChangedDefaults);
        test("Game composition: fixed slots, teams, diagnostics and cancellation", Validation);
        test("Game composition: M1, MapSource, compiled artifact and scene bundle", MapFormats);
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
        NavigationChecks.Check(glb.MaxHealth == sprite.MaxHealth && glb.Body == sprite.Body &&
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

    private static void BaseMatch()
    {
        var manifest = GameManifest.Load("sandbox3d/game.yaml");
        var files = manifest.Files;
        var armor = ArmorCatalog.Load([files.Read("armor.yaml")]);
        var manual = UnitCatalog.Load([files.Read("units.yaml"), files.Read("base-match-units.yaml")],
            LocomotionCatalog.Load([files.Read("terrain.yaml")]),
            WeaponCatalog.Load([files.Read("weapons.yaml")], armor), armor);
        var catalog = GameBuilder.Standard("sandbox3d").Build(manifest).Catalog;
        if (manual.Summary != catalog.Summary) throw new Exception("3D catalog drifted from LoadScenarioCatalog.");
        using var original = new BaseMatchScenario(manual).CreateWorld();
        using var migrated = new BaseMatchScenario(catalog).CreateWorld();
        var poses = Poses(original);
        var players = new PlayerPose[original.PlayerCount];
        original.CopyPlayers(players);
        if (players is not [{ Id: 0 }, { Id: 1, Name: "Синие", Credits: 0 }, { Id: 2, Name: "Красные", Credits: 0 }])
            throw new Exception("Unexpected players or credits in the built-in 3D match.");
        string[] initial = ["match-depot", "match-mine", "match-truck", "match-engineer", "rifleman"];
        var expected = new List<(uint Owner, string Type)>();
        foreach (uint player in new uint[] { 1, 2 })
            expected.AddRange(initial.Select(type => (player, type)));
        // Cover both the original base catalog and its revision with civilian buildings.
        if (manual.Units.Any(type => type.Id == "civilian-house"))
            expected.AddRange([(0, "civilian-house"), (0, "civilian-clinic"), (0, "civilian-house"), (0, "civilian-clinic")]);
        if (!poses.Select(p => (p.Presentation.Owner, manual.Units[p.UnitType].Id)).SequenceEqual(expected))
            throw new Exception("Unexpected spawn order, types or ownership in the built-in 3D match.");
        Compare(original, migrated, restricted: true);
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
            var scenario = new BaseMatchScenario(catalog, authored: start, simulation: manifest.Settings.Simulation) { Visibility = fog };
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
        using var bound = updated.Bind(inputs, recorded.Recipe).Require().CreateWorld();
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
        using var world = match.CreateWorld();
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
