using System.Text.Json;
using System.Diagnostics;
using System.Security.Cryptography;
using DeclarativeContent;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Game;

try
{
    const string ContentRoot = "sandbox/content";
    var path = "";
    string? mapPath = null, startSetPath = null, aiConfig = null, aiProfile = null, modPath = null, compileMapPath = null;
    int? decorationSeed = null;
    LocalMapPlaytest? localPlaytest = null;
    bool fogRetentionBenchmark = false, fogGroupsBenchmark = false, fogBenchmark = false, fog = false, skirmishAi = false, ticksSpecified = false, aviation = false, navigationBaseline = false, navigationCompare = false, navigationZones = false, navigationCache = false;
    bool navigationPreparation = false;
    bool navigationLiveCompare = false, coarseCorridors = false, globalRoutes = false;
    const string L2CompareOption = "--navigation-l2-compare";
    string? navigationL2Compare = null;
    const string BattleOption = "--navigation-battle";
    string? navigationBattle = null;
    const string ForecastOption = "--navigation-local-forecast";
    string? navigationLocal = null;
    const string AdmissionOption = "--navigation-local-admission";
    int? passageBatch = null; // The bare flag uses the scenario's batch size.
    int forecastMinGroup = 0;
    uint? aiPlayer = null;
    bool simulate = false, benchmark = false, hasPath = false, navigation = false, reverseJobs = false, showcase = false, verifyPresentation = false, buildings = false, sizeBenchmark = false, production = false, ecsBenchmark = false, skirmish = false, bridges = false, transit = false;
    bool naval = false;
    int count = 10000, ticks = DiagnosticScenario.DefaultTicks, workers = 4;
    foreach (string argument in args)
    {
        if (argument == "--fog-retention-benchmark") fogRetentionBenchmark = true;
        else if (argument == "--fog-groups-benchmark") fogGroupsBenchmark = true;
        else if (argument == "--fog-benchmark") fogBenchmark = true;
        else if (argument == "--fog") { fog = simulate = true; }
        else if (argument == "--naval") { naval = simulate = true; mapPath = NavalScenario.MapPath; }
        else if (argument == "--aviation") { aviation = simulate = true; mapPath = AviationScenario.Map; }
        else if (argument == "--drones") { simulate = true; mapPath = MapScenario.DroneMap; }
        else if (argument == "--interception") { simulate = true; mapPath = InterceptionScenario.Map; }
        else if (argument == "--bridges") bridges = true;
        else if (argument == "--transit") transit = true;
        else if (argument == "--skirmish") { skirmish = simulate = true; }
        else if (argument == "--skirmish-ai") { skirmishAi = simulate = true; }
        else if (argument.StartsWith("--mod=", StringComparison.Ordinal) && argument.Length > 6) modPath = argument[6..];
        else if (argument.StartsWith("--ai-player=", StringComparison.Ordinal) && uint.TryParse(argument[12..], out uint player) && player is >= 1 and <= MapScenario.MaximumPlayers) aiPlayer = player;
        else if (argument.StartsWith("--ai-config=", StringComparison.Ordinal) && argument.Length > 12) aiConfig = argument[12..];
        else if (argument.StartsWith("--ai-profile=", StringComparison.Ordinal) && argument.Length > 13) aiProfile = argument[13..];
        else if (argument.StartsWith("--map=", StringComparison.Ordinal) && argument.Length > 6) { mapPath = argument[6..]; simulate = true; }
        else if (argument.StartsWith("--local-playtest=", StringComparison.Ordinal)) localPlaytest = LocalMapPlaytest.Read(argument[17..]);
        else if (argument.StartsWith("--compile-map=", StringComparison.Ordinal) && argument.Length > 14) compileMapPath = argument[14..];
        else if (argument.StartsWith("--decorate=", StringComparison.Ordinal))
            decorationSeed = int.TryParse(argument[11..], out int seed) && seed >= 0
                ? seed : throw new ArgumentException("--decorate=seed requires a nonnegative Int32 seed.");
        else if (argument.StartsWith("--start-set=", StringComparison.Ordinal) && argument.Length > 12) { startSetPath = argument[12..]; simulate = true; }
        else if (argument == "--ecs-benchmark") ecsBenchmark = true;
        else if (argument == "--navigation-baseline") navigationBaseline = true;
        else if (argument == "--navigation-compare") navigationCompare = true;
        else if (argument == "--navigation-preparation") navigationPreparation = true;
        else if (argument == "--navigation-live-compare") navigationLiveCompare = true;
        else if (argument == BattleOption) navigationBattle = "";
        else if (argument.StartsWith(BattleOption + "=", StringComparison.Ordinal)) navigationBattle = argument[(BattleOption.Length + 1)..];
        else if (argument == "--navigation-local") navigationLocal = "";
        else if (argument.StartsWith("--navigation-local=", StringComparison.Ordinal)) navigationLocal = argument[19..];
        else if (argument == AdmissionOption) passageBatch = 0;
        else if (argument.StartsWith(AdmissionOption + "=", StringComparison.Ordinal))
            passageBatch = int.TryParse(argument[(AdmissionOption.Length + 1)..], out int batch) && batch > 0
                ? batch : throw new ArgumentException($"{AdmissionOption} requires a positive batch size.");
        else if (argument == ForecastOption) forecastMinGroup = 5;
        else if (argument.StartsWith(ForecastOption + "=", StringComparison.Ordinal) &&
            int.TryParse(argument[(ForecastOption.Length + 1)..], out int forecastSize) && forecastSize is >= 1 and <= 1000000)
            forecastMinGroup = forecastSize;
        else if (argument == "--navigation-corridors") coarseCorridors = true;
        else if (argument == "--navigation-l2") globalRoutes = true;
        else if (argument == L2CompareOption) navigationL2Compare = "";
        else if (argument.StartsWith(L2CompareOption + "=", StringComparison.Ordinal)) navigationL2Compare = argument[(L2CompareOption.Length + 1)..];
        else if (argument == "--navigation-zones") navigationZones = true;
        else if (argument == "--navigation-cache") navigationCache = true;
        else if (argument == "--size-benchmark") sizeBenchmark = true;
        else if (argument == "--simulate") simulate = true;
        else if (argument == "--benchmark") { simulate = true; benchmark = true; }
        else if (argument == "--production") { simulate = true; buildings = true; production = true; }
        else if (argument == "--buildings") { simulate = true; buildings = true; }
        else if (argument == "--showcase") { simulate = true; showcase = true; }
        else if (argument == "--verify-presentation") { simulate = showcase = verifyPresentation = true; }
        else if (argument == "--navigation") { simulate = true; navigation = true; }
        else if (argument == "--reverse-jobs") reverseJobs = true;
        else if (argument.StartsWith("--count=", StringComparison.Ordinal) && int.TryParse(argument[8..], out int value) && value is >= 1 and <= 1000000) count = value;
        else if (argument.StartsWith("--ticks=", StringComparison.Ordinal) && int.TryParse(argument[8..], out value) && value is >= 1 and <= 1000000) { ticks = value; ticksSpecified = true; }
        else if (argument.StartsWith("--workers=", StringComparison.Ordinal) && int.TryParse(argument[10..], out value) && value is >= 1 and <= 64) workers = value;
        else if (!argument.StartsWith("--", StringComparison.Ordinal) && !hasPath) { path = argument; hasPath = true; }
        else throw new ArgumentException($"Usage: OpenWarfareRTS.Headless [units.yaml] [--mod=id|path] [--simulate|--benchmark|--fog-retention-benchmark|--ecs-benchmark|--size-benchmark|--navigation-baseline|--navigation-compare|--navigation-preparation|--navigation-live-compare|{L2CompareOption}[=case]|{BattleOption}[=case]|--navigation-local[=case]|--navigation-zones|--navigation-cache|--showcase|--verify-presentation|--buildings|--production|--bridges|--transit|--drones] [{ForecastOption}[=min-active-group]] [{AdmissionOption}[=batch-size]] [--navigation] [--navigation-l2] [--navigation-corridors] [--skirmish|--skirmish-ai|--naval|--map=path] [--ai-player=1..{MapScenario.MaximumPlayers}] [--ai-config=path] [--ai-profile=id] [--start-set=path] [--compile-map=output.ortmap.json [--decorate=seed]] [--workers=1..64] [--reverse-jobs] [--count=1..1000000] [--ticks=1..1000000]");
    }
    if (decorationSeed.HasValue && compileMapPath is null)
        throw new ArgumentException("--decorate=seed requires --compile-map=output.ortmap.json.");
    if (forecastMinGroup != 0 && navigationLocal is null)
        throw new ArgumentException($"{ForecastOption} requires --navigation-local.");
    if (passageBatch.HasValue && navigationLocal is null)
        throw new ArgumentException($"{AdmissionOption} requires --navigation-local.");
    if (navigationBattle is not null)
    {
        if (args.Any(arg => arg != BattleOption && arg is not ("--benchmark" or "--reverse-jobs") &&
            !arg.StartsWith(BattleOption + "=", StringComparison.Ordinal) && !arg.StartsWith("--workers=", StringComparison.Ordinal)))
            throw new ArgumentException($"{BattleOption} accepts only --workers and --reverse-jobs.");
        BattleNavigationBenchmark.Run(ContentRoot, navigationBattle, workers, reverseJobs);
        return 0;
    }
    if (navigationLocal is not null)
    {
        if (args.Any(arg => arg is not ("--navigation-local" or ForecastOption or AdmissionOption or "--benchmark" or "--reverse-jobs") &&
            !arg.StartsWith("--navigation-local=", StringComparison.Ordinal) &&
            !arg.StartsWith(ForecastOption + "=", StringComparison.Ordinal) &&
            !arg.StartsWith(AdmissionOption + "=", StringComparison.Ordinal) &&
            !arg.StartsWith("--ticks=", StringComparison.Ordinal) && !arg.StartsWith("--workers=", StringComparison.Ordinal)))
            throw new ArgumentException($"--navigation-local accepts only {ForecastOption}, {AdmissionOption}, --ticks, --workers and --reverse-jobs.");
        LocalNavigationBenchmark.Run(navigationLocal, ticksSpecified ? ticks : null, workers, reverseJobs, forecastMinGroup, passageBatch);
        return 0;
    }
    if (transit)
    {
        if (args.Any(arg => arg is not ("--transit" or "--reverse-jobs") && !arg.StartsWith("--workers=", StringComparison.Ordinal)))
            throw new ArgumentException("--transit accepts only --workers and --reverse-jobs.");
        var result = TransitScenario.Verify(workers, reverseJobs);
        Console.WriteLine(JsonSerializer.Serialize(new { normalTicks = result.Normal, boostedTicks = result.Boosted,
            fixedTicks = result.Fixed, portalTicks = result.Portal, tickPassTicks = result.TickPass, result.Hash }));
        return 0;
    }
    if (bridges)
    {
        if (args.Any(arg => arg is not ("--bridges" or "--reverse-jobs") && !arg.StartsWith("--workers=", StringComparison.Ordinal)))
            throw new ArgumentException("--bridges accepts only --workers and --reverse-jobs.");
        var detour = BridgeScenario.VerifyDetour(workers, reverseJobs);
        var collapse = BridgeScenario.VerifyCollapse(workers, reverseJobs);
        BridgeScenario.VerifyClearance(workers, reverseJobs);
        var timing = BridgeScenario.VerifyMovementBeforeCombat(workers, reverseJobs);
        var groupHash = BridgeScenario.VerifyGroup(workers, reverseJobs);
        var admissionX = BridgeScenario.VerifyAdmission(workers, reverseJobs, alongY: false);
        var admissionY = BridgeScenario.VerifyAdmission(workers, reverseJobs, alongY: true);
        BridgeScenario.VerifyBothBanks();
        BridgeScenario.VerifyDeckCombat();
        BridgeScenario.VerifyUnderpass();
        BridgeScenario.VerifyUnderpassCombat();
        Console.WriteLine(JsonSerializer.Serialize(new { detour, collapse, clearance = "passed",
            timing = new { timing.Fields, timing.Hash }, groupHash, admissionX, admissionY, bothBanks = "passed", deckCombat = "passed", underpass = "passed" }));
        return 0;
    }
    if (localPlaytest is not null && (mapPath is null || hasPath || startSetPath is not null || compileMapPath is not null ||
        fog || aviation || skirmish || skirmishAi))
        throw new ArgumentException("--local-playtest requires its compiled map and game manifest and uses its validated starting set.");
    if (skirmishAi && skirmish)
        throw new ArgumentException("Select either the scripted skirmish or the AI skirmish.");
    if (!skirmishAi && (aiConfig is not null || aiPlayer.HasValue || aiProfile is not null))
        throw new ArgumentException("--ai-player, --ai-config and --ai-profile require --skirmish-ai.");
    if (aviation && !ticksSpecified) ticks = AviationScenario.Ticks;
    if (verifyPresentation && !ticksSpecified) ticks = 12;
    if (skirmishAi && !ticksSpecified) ticks = SkirmishAiScenario.DefaultTicks;
    bool mapRequested = skirmish || skirmishAi || mapPath is not null || startSetPath is not null || compileMapPath is not null;
    if (mapRequested && (buildings || showcase || navigation || benchmark || ecsBenchmark || sizeBenchmark || skirmish && mapPath is not null))
        throw new ArgumentException("Select one map or diagnostic scenario.");
    if (fogRetentionBenchmark) { FogRetentionBenchmark.Run(count,ticks); return 0; }
    if (fogGroupsBenchmark) { FogGroupBenchmark.Run(count, ticks); return 0; }
    if (fogBenchmark) { FogBenchmark.Run(count, ticks); return 0; }
    if (ecsBenchmark) { EcsBenchmark.Run(count, ticks); return 0; }
    if (navigationBaseline) { NavigationBaselineBenchmark.Run(workers, reverseJobs, ticks, Console.Out); return 0; }
    if (navigationCompare) { NavigationBaselineBenchmark.Compare(ContentRoot, workers, reverseJobs, ticksSpecified ? ticks : 1024, Console.Out); return 0; }
    if (navigationPreparation) { NavigationBaselineBenchmark.ComparePreparation(ContentRoot, workers, reverseJobs, ticksSpecified ? ticks : 1024, Console.Out); return 0; }
    if (navigationLiveCompare) { NavigationBaselineBenchmark.CompareLiveRoutes(ContentRoot, workers, reverseJobs, ticksSpecified ? ticks : 1024, Console.Out); return 0; }
    if (navigationL2Compare is not null)
    {
        NavigationBaselineBenchmark.CompareGlobalRoutes(navigationL2Compare, workers, reverseJobs, ticksSpecified ? ticks : null, Console.Out);
        return 0;
    }
    if (navigationZones) { ZoneGraphBenchmark.Run(workers, reverseJobs, Console.Out); return 0; }
    if (navigationCache) { NavigationCacheBenchmark.Run(Console.Out); return 0; }
    if (sizeBenchmark) { SizeBenchmark.Run(count, ticks, workers, reverseJobs); return 0; }
    if (buildings && (showcase || navigation || benchmark)) throw new ArgumentException("Buildings is a separate fixture.");
    if (showcase && (navigation || benchmark)) throw new ArgumentException("Showcase is a presentation fixture; use navigation/benchmark separately.");
    if (hasPath && modPath is not null) throw new ArgumentException("Choose a legacy units file or --mod, not both.");
    if (globalRoutes && (!simulate || fog || !navigation && !mapRequested))
        throw new ArgumentException("--navigation-l2 requires --navigation or a map simulation.");
    if (coarseCorridors && (!simulate || fog || !navigation && !mapRequested))
        throw new ArgumentException("--navigation-corridors requires --navigation or a map simulation.");
    if (modPath is not null && modPath.StartsWith("res://", StringComparison.Ordinal))
        modPath = Path.Combine("sandbox", modPath[6..]);
    var manifest = hasPath ? null : GameContent.LoadManifest(ContentRoot, modPath);
    var settings = manifest?.Settings ?? GameSettings.Load([]);
    // Scripted scenarios and experimental navigation still own their specific rules.
    bool standardMap = simulate && mapRequested && compileMapPath is null && localPlaytest is null &&
        !skirmish && !skirmishAi && !naval && !aviation && !fog && !coarseCorridors && !globalRoutes &&
        mapPath != AviationScenario.Map && mapPath != InterceptionScenario.Map;
    var game = (standardMap || localPlaytest is not null) && manifest is not null ? GameBuilder.Standard("headless").Build(manifest) : null;
    UnitCatalog catalog;
    if (game is not null) catalog = game.Catalog;
    else if (manifest is not null)
        catalog = manifest.LoadUnits(fog ? manifest.Rules.Select(source => source with { Text = FogScenario.AddVision(source.Text) }) : null);
    else
    {
        // Preserve the positional units.yaml entry point for existing consumers.
        var terrainPath = Path.Combine(Path.GetDirectoryName(path)!, "terrain.yaml");
        var weaponPath = Path.Combine(Path.GetDirectoryName(path)!, "weapons.yaml");
        var armorPath = Path.Combine(Path.GetDirectoryName(path)!, "armor.yaml");
        var armor = File.Exists(armorPath) ? ArmorCatalog.Load([new(armorPath, File.ReadAllText(armorPath))]) : null;
        var sources = new List<ContentSource> { new(path, fog ? FogScenario.AddVision(File.ReadAllText(path)) : File.ReadAllText(path)) };
        if (buildings || mapRequested) { var buildingPath = Path.Combine(Path.GetDirectoryName(path)!, "buildings.yaml"); sources.Add(new(buildingPath, File.ReadAllText(buildingPath))); }
        var locomotion = File.Exists(terrainPath) ? LocomotionCatalog.Load([new(terrainPath, File.ReadAllText(terrainPath))]) : null;
        catalog = UnitCatalog.Load(sources, locomotion,
            File.Exists(weaponPath) ? WeaponCatalog.Load([new(weaponPath, File.ReadAllText(weaponPath))], armor, locomotion) : null, armor);
    }
    Console.WriteLine("OPENRTS_CONTENT:" + JsonSerializer.Serialize(catalog.Summary));
    ContentSource ReadMapSource(string file)
    {
        if (manifest is not null && !Path.IsPathRooted(file))
            return manifest.Files.Read(file.StartsWith("content/", StringComparison.Ordinal) ? file["content/".Length..] : file);
        string fullPath = Path.Combine("sandbox", file);
        return new(file, File.ReadAllText(fullPath));
    }
    if (compileMapPath is not null)
    {
        if (!compileMapPath.EndsWith(".ortmap.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Compiled map output must end with .ortmap.json; source files are not overwritten.");
        string inputPath = mapPath ?? settings.Match.DefaultMap;
        if (SceneMapBundle.IsPath(inputPath))
            throw new ArgumentException("Use the Godot scene-map build command to publish a scene map. Headless reads published bundles through --map.");
        var input = ReadMapSource(inputPath);
        string inputFile = Path.Combine(manifest is not null && !Path.IsPathRooted(inputPath) ? ContentRoot : "sandbox", input.Name);
        if (string.Equals(Path.GetFullPath(inputFile), Path.GetFullPath(compileMapPath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a separate compiled map output.");
        var compiled = MapCompiler.Load(input, catalog);
        if (decorationSeed is { } seed)
        {
            var palette = manifest?.ReadTerrainArtwork() is { } artwork ? TerrainArtwork.Load(artwork, catalog.Locomotion!) : null;
            var decorated = TerrainDecoration.Apply(compiled.Source, catalog, seed, artwork: palette);
            compiled = MapCompiler.Compile(decorated, catalog);
        }
        MapCompiler.Save(compiled, compileMapPath);
        Console.WriteLine("OPENRTS_MAP:" + JsonSerializer.Serialize(new { compiled.Map.Id, compiled.GameplayFingerprint,
            compiled.DataFingerprint, compiled.ContentFingerprint, Path = Path.GetFullPath(compileMapPath) }));
        return 0;
    }
    var prepared = localPlaytest?.Load(mapPath!, ReadMapSource, game!, manifest!);
    if (standardMap && game is not null)
    {
        var inputs = game.LoadMatch(mapPath ?? settings.Match.DefaultMap, startSetPath, ReadMapSource);
        prepared = game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, seed: 1) with
        {
            Authority = CommandAuthority.LocalSandbox
        }).Require();
    }
    if (prepared is not null && !coarseCorridors && !globalRoutes)
    {
        using var world = prepared.CreateWorld(workers);
        Console.WriteLine("OPENRTS_SIMULATION:" + JsonSerializer.Serialize(DiagnosticScenario.Run(world, ticks, [])));
        return 0;
    }
    if (simulate)
    {
        bool assetShowcase = showcase && !verifyPresentation && settings.Presentation.Camera == GameCamera.Isometric;
        bool interception = mapPath == InterceptionScenario.Map;
        var map = prepared is not null ? prepared.Placement
            : naval ? NavalScenario.Load(catalog, ReadMapSource(mapPath!))
            : mapPath == AviationScenario.Map ? AviationScenario.Load(catalog, ReadMapSource(mapPath))
            : interception ? InterceptionScenario.Load(catalog, ReadMapSource)
            : mapRequested ? MapScenario.Load(catalog, ReadMapSource, mapPath ?? settings.Match.DefaultMap, startSetPath, settings.Match.DefaultStartSet)
            : null;
        SimulationWorld Create() => fog ? FogScenario.Create(catalog) : map is not null
            ? map.CreateWorld(new() { UseCoarseCorridors = coarseCorridors, UseGlobalRoutes = globalRoutes,
                FogCellSize = interception ? 1024 : null, FogMode = naval ? FogMode.Visible : default },
                speedPerTick: settings.Simulation.SpeedPerTick, workers: workers, tickRate: settings.Simulation.TickRate)
            : buildings ? BuildingScenario.Create(catalog, workers) : assetShowcase ? AssetShowcaseScenario.Create(catalog)
            : showcase ? ShowcaseScenario.Create(catalog)
            : navigation ? NavigationScenario.Create(catalog, count, workers, reverseJobs, coarseCorridors, globalRoutes) : DiagnosticScenario.Create(catalog, count);
        using var world = Create();
        var commands = fog ? [] : skirmish && startSetPath is null ? SkirmishScenario.Commands(catalog) : aviation ? AviationScenario.Commands(catalog) :
            interception ? InterceptionScenario.Commands : map is not null || assetShowcase ? [] : production ? ProductionScenario.Commands(catalog) : buildings ? BuildingScenario.Commands(catalog) : showcase ? ShowcaseScenario.VerificationCommands(catalog) : navigation ? NavigationScenario.Commands(count, ticks) : benchmark
            ? new WorldCommand[] { new(1, 0, 1, CommandKind.MoveAll, Position: new(world.Width, world.Depth)) }
            : DiagnosticScenario.Commands(count, ticks);
        SimulationReport report;
        if (skirmishAi)
        {
            uint player = aiPlayer ?? 2;
            string config = aiConfig ?? (manifest is null ? Path.Combine(Path.GetDirectoryName(path)!, "skirmish-ai.yaml") : settings.Match.AiConfig);
            var aiSource = aiConfig is null && manifest is not null ? manifest.Files.Read(config) : new(config, File.ReadAllText(config));
            string matchPath = mapPath ?? settings.Match.DefaultMap;
            if (matchPath.StartsWith("content/", StringComparison.Ordinal)) matchPath = matchPath["content/".Length..];
            var profile = SkirmishAiCatalog.Load(aiSource, catalog, aiProfile ?? settings.Match.AiProfileFor(matchPath));
            var ai = SkirmishAiScenario.Create(catalog, profile, map!.Map, player);
            int issued = 0, attacks = 0, completedBuildings = 0, trained = 0, captured = 0, trucks = 0, upgradedMines = 0;
            EntityPose[] poses = [];
            report = SkirmishAiScenario.Run(world, ai, ticks, state =>
            {
                issued += state.AppliedCommands.Length;
                foreach (var command in state.AppliedCommands)
                    if (command.Kind == CommandKind.AttackMove) attacks++;
                foreach (var value in state.Events)
                {
                    if (value.Kind == WorldEventKind.OwnerChanged && value.Owner == player &&
                        catalog.Units[value.UnitType].Capturable is not null) captured++;
                    if (value.Kind is WorldEventKind.Produced or WorldEventKind.ConstructionCompleted)
                    {
                        Array.Resize(ref poses, state.Count);
                        state.CopyPoses(poses);
                        var id = value.Kind == WorldEventKind.Produced ? value.TargetEntity : value.Entity;
                        var unit = Array.Find(poses, p => p.Id == id && p.Presentation.Owner == player);
                        if (unit.Id == default) continue;
                        var definition = catalog.Units[unit.UnitType];
                        if (definition.Supply?.Role == SupplyRole.Mine && unit.Upgrade.Completed is not null) upgradedMines++;
                        else if (definition.Supply?.Role == SupplyRole.Truck) trucks++;
                        else if (definition.Footprint is not null && unit.Upgrade.Completed is null) completedBuildings++;
                        else if (profile.Sergeants.Any(rule => rule.Definition.Members.Any(member => member.Recipe.ProductType == unit.UnitType))) trained++;
                    }
                }
            });
            Console.WriteLine("OPENRTS_AI:" + JsonSerializer.Serialize(new
            {
                Player = player, Profile = profile.Id, SkirmishAi.PolicyVersion,
                ProfileFingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(profile))),
                Commands = issued, Attacks = attacks, Buildings = completedBuildings, Trained = trained, Captured = captured,
                SupplyTrucks = trucks, UpgradedMines = upgradedMines, BuildingCandidates = ai.BuildingCandidatesChecked,
                Diagnostics = ai.Diagnostics
            }));
        }
        else if (benchmark)
        {
            // Warm JIT on a separate world; measured ticks exclude initialization, snapshots and state hashing.
            using var warmup = Create();
            DiagnosticScenario.Run(warmup, 64, commands);
            var samples = new double[ticks];
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            int cursor = 0;
            long fieldsBuilt = 0, visitedCells = 0, localSearches = 0, yields = 0, groupTrees = 0, groupVisited = 0, exchanges = 0;
            double groupMilliseconds = 0;
            long? completedAtTick = null;
            long failedRoutes = 0;
            long lastOrderTick = commands.Length == 0 ? 0 : commands[^1].Tick;
            double buildsMilliseconds = 0;
            for (int i = 0; i < ticks; i++)
            {
                int start = cursor;
                while (cursor < commands.Length && commands[cursor].Tick == world.Tick + 1) cursor++;
                long before = Stopwatch.GetTimestamp();
                world.Step(commands.AsSpan(start, cursor - start));
                samples[i] = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                fieldsBuilt += world.NavigationBuiltFields;
                visitedCells += world.NavigationVisitedCells;
                buildsMilliseconds += world.NavigationBuildMilliseconds;
                localSearches += world.NavigationLocalSearches;
                yields += world.NavigationYields;
                groupTrees += world.GroupRouteBuilds; groupVisited += world.GroupRouteVisitedCells;
                groupMilliseconds += world.GroupRouteBuildMilliseconds;
                exchanges += world.NavigationGoalExchanges;
                foreach (var value in world.Events) if (value.Kind == WorldEventKind.NoRoute) failedRoutes++;
                if (completedAtTick is null && failedRoutes == 0 && world.Tick >= lastOrderTick && world.MovingCount == 0) completedAtTick = world.Tick;
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            double firstTickMilliseconds = samples[0];
            Array.Sort(samples);
            Console.WriteLine("OPENRTS_BENCHMARK:" + JsonSerializer.Serialize(new
            {
                Workload = navigation ? "world-space compact assignment, exact any-angle motion, swept circles, shared terrain routes and bounded local search, no combat/rendering" : "direct movement, no navigation/combat/rendering",
                TieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "runtime default",
                Count = count, Ticks = ticks, Workers = navigation ? workers : 1,
                MapWidthCells = world.Width / 1024, MapHeightCells = world.Depth / 1024,
                TickRate = world.TickRate, P50Milliseconds = samples[(ticks - 1) / 2],
                P95Milliseconds = samples[(int)Math.Ceiling(ticks * 0.95) - 1], AllocatedBytes = allocated,
                FirstTickMilliseconds = firstTickMilliseconds, MaximumTickMilliseconds = samples[^1],
                MovingAtEnd = world.MovingCount, WaitingAtEnd = world.NavigationWaitingCount,
                QueueWaitingAtEnd = world.NavigationQueueWaitingCount,
                FieldsBuilt = fieldsBuilt, VisitedCells = visitedCells, BuildsMilliseconds = buildsMilliseconds,
                GroupSlots = world.GroupSlotCount, LocalSearches = localSearches, Yields = yields,
                GroupTreesBuilt = groupTrees, GroupTreeVisitedCells = groupVisited, GroupRoutePreparationMilliseconds = groupMilliseconds,
                GoalExchanges = exchanges,
                GroupTranslatingAtEnd = world.GroupTranslating, CompletedAtTick = completedAtTick, FailedRoutes = failedRoutes
            }));
            report = world.Report();
        }
        else report = DiagnosticScenario.Run(world, ticks, commands);
        Console.WriteLine("OPENRTS_SIMULATION:" + JsonSerializer.Serialize(report));
    }
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ContentException or InvalidDataException or JsonException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
