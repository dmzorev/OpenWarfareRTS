using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

internal static class BattleNavigationBenchmark
{
    private const int Cell = WorldPosition.UnitsPerCell;
    private const int SyntheticAttackTick = 41;
    private const int SkirmishAttackTick = 4001;
    private static readonly string[] QuickCases = ["unreachable", "crowd", "detour"];

    public static void Run(string contentRoot, string selected, int workers, bool reverseJobs)
    {
        if (selected.Length != 0 && selected != "skirmish" && !QuickCases.Contains(selected))
            throw new ArgumentException("Choose unreachable, crowd, detour or skirmish.");
        if (selected == "skirmish" && reverseJobs)
            throw new ArgumentException("--reverse-jobs is available for the three synthetic battle cases.");

        var manifest = GameContent.LoadManifest(contentRoot, "isometric");
        var catalog = manifest.LoadUnits();
        if (selected == "skirmish")
        {
            RunSkirmish(manifest, catalog, workers);
            return;
        }

        foreach (string name in selected.Length == 0 ? QuickCases : [selected])
            RunSynthetic(manifest.Settings.Simulation, catalog, name, workers, reverseJobs);
    }

    private static void RunSynthetic(SimulationSettings settings, UnitCatalog catalog, string name, int workers, bool reverseJobs)
    {
        const int size = 72;
        bool split = name == "unreachable";
        bool wall = name == "detour";
        var blocked = split ? Enumerable.Range(0, size) : wall ? Enumerable.Range(26, 20) : [];
        var grid = new NavigationGrid(size, size, blocked.Select(y => new GridCell(36, y)));
        using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = Cell, FogMode = FogMode.Hidden },
            catalog.Units, size * Cell, size * Cell, tickRate: settings.TickRate, speedPerTick: settings.SpeedPerTick,
            navigationGrid: grid, navigationWorkers: workers, reverseNavigationJobs: reverseJobs,
            players: [new(1, "Blue"), new(2, "Red")]);

        int side = name == "crowd" ? 400 : 100;
        int columns = (int)Math.Sqrt(side);
        int rifle = Unit(catalog, "rifleman"), tank = Unit(catalog, "tank");
        var blue = new HashSet<EntityId>();
        for (int i = 0; i < side; i++)
        {
            int x = i / columns, y = 33 - columns / 2 + i % columns;
            int type = i % 5 == 0 ? tank : rifle;
            blue.Add(world.AddInitialUnit(type, Point((split ? 34 : 25) - x, y), 1));
            world.AddInitialUnit(type, Point(39 + x, y), 2);
        }
        AddBuilding("power-plant", 46, 22);
        if (!split)
        {
            AddBuilding("headquarters", 46, 14);
            AddBuilding("headquarters", 46, 49);
            AddBuilding("headquarters", 50, 14);
            AddBuilding("headquarters", 50, 49);
        }

        Measure(world, catalog, name, workers, reverseJobs, split ? 160 : 300,
            split ? 0 : SyntheticAttackTick, Point(wall ? 34 : 43, 35), blue);

        WorldPosition Point(int x, int y) => grid.Center(y * size + x);

        void AddBuilding(string id, int x, int y)
        {
            int type = Unit(catalog, id);
            var footprint = catalog.Units[type].Footprint!;
            world.AddInitialUnit(type, new(x * Cell + footprint.HalfWidth % Cell, y * Cell + footprint.HalfHeight % Cell), 2);
        }
    }

    private static void RunSkirmish(GameManifest manifest, UnitCatalog catalog, int workers)
    {
        var settings = manifest.Settings;
        var match = MapScenario.Load(catalog, manifest.Files.Read, settings.Match.DefaultMap, defaultStartSetPath: settings.Match.DefaultStartSet);
        var profile = SkirmishAiCatalog.Load(manifest.Files.Read(settings.Match.AiConfig), catalog, settings.Match.AiProfile);
        var ai = SkirmishAiScenario.Create(catalog, profile, match.Map, 2);
        using var world = match.CreateWorld(new() { FogCellSize = Cell, FogMode = FogMode.Hidden },
            speedPerTick: settings.Simulation.SpeedPerTick, workers: workers, tickRate: settings.Simulation.TickRate);

        var start = match.Map.StartPosition(match.Map.Slots[0]);
        var candidates = from y in Enumerable.Range(-13, 27)
                         from x in Enumerable.Range(-13, 27)
                         orderby x * x + y * y
                         select new WorldPosition(start.X + x * Cell, start.Y + y * Cell);
        int rifle = Unit(catalog, "rifleman");
        var blue = new HashSet<EntityId>();
        foreach (var point in candidates)
        {
            if (point.X < Cell || point.X >= world.Width - Cell || point.Y < Cell || point.Y >= world.Depth - Cell) continue;
            try { blue.Add(world.AddInitialUnit(rifle, point, 1)); }
            catch (ArgumentException) { continue; } // The live map may have terrain or actors in a candidate slot.
            if (blue.Count == 144) break;
        }
        if (blue.Count != 144) throw new InvalidOperationException("The skirmish fixture could not place all 144 reinforcements.");

        Measure(world, catalog, "skirmish", workers, false, 5000, SkirmishAttackTick,
            match.Map.StartPosition(match.Map.Slots[1]), blue, ai);
    }

    private static void Measure(SimulationWorld world, UnitCatalog catalog, string name, int workers, bool reverseJobs,
        int ticks, int attackTick, WorldPosition goal, HashSet<EntityId> attackers, SkirmishAi? ai = null)
    {
        world.MeasureNavigationTick = true;
        var frames = new FrameExchange();
        frames.TryPublish(world);
        int initialCount = world.Count, orderedUnits = 0;
        var samples = new List<TickSample>(ticks - 1);
        for (int tick = 1; tick <= ticks; tick++)
        {
            long start = Stopwatch.GetTimestamp();
            var commands = ai?.Plan(world) ?? [];
            double aiMs = ai is null ? 0 : ElapsedMs(start);
            if (tick == attackTick)
            {
                var poses = new EntityPose[world.Count];
                world.CopyPoses(poses);
                var living = poses.Where(p => attackers.Contains(p.Id) && p.Presentation.Owner == 1).Select(p => p.Id).ToArray();
                if (living.Length == 0) throw new InvalidOperationException("The attacking group is empty.");
                orderedUnits = living.Length;
                commands = [new(tick, 1, 1, CommandKind.AttackMove, Position: goal, Recipients: new(living)), ..commands];
            }

            start = Stopwatch.GetTimestamp();
            world.Step(commands);
            double stepMs = ElapsedMs(start);
            int shots = 0, adjusted = 0, noRoute = 0;
            foreach (var entry in world.Events)
            {
                if (entry.Kind == WorldEventKind.InvalidOrder)
                    throw new InvalidOperationException($"Invalid fixture order for {entry.Entity} at tick {tick}.");
                if (entry.Kind == WorldEventKind.WeaponFired) shots++;
                if (entry.Kind == WorldEventKind.DestinationAdjusted) adjusted++;
                if (entry.Kind == WorldEventKind.NoRoute) noRoute++;
            }

            start = Stopwatch.GetTimestamp();
            frames.TryPublish(world);
            double publishMs = ElapsedMs(start);
            start = Stopwatch.GetTimestamp();
            using var frame = frames.AcquireLatest(1)!;
            double viewMs = ElapsedMs(start);
            // Step 1 captures the initial state hash in addition to the tick itself.
            if (tick == 1) continue;
            samples.Add(new(tick, stepMs, aiMs, Ms(world.NavigationDestinationTicks), Ms(world.NavigationPhaseTicks),
                world.NavigationBuildMilliseconds, Ms(world.NavigationCombatTicks), publishMs, viewMs,
                world.NavigationDestinationQueries, adjusted, noRoute, world.NavigationBuiltFields,
                world.NavigationLocalSearches, world.NavigationMovementDiagnostics.NavigationReusedLocalFailures, world.NavigationWaitingCount, shots));
        }

        int splitAt = attackTick == 0 ? 41 : attackTick;
        var after = samples.Where(x => x.Tick >= splitAt && x.Tick != attackTick).ToArray();
        if (attackTick == 0 ? samples.Any(x => x.Shots > 0) : after.All(x => x.Shots == 0))
            throw new InvalidOperationException($"The {name} fixture produced unexpected combat activity.");

        long hashStart = Stopwatch.GetTimestamp();
        var report = world.Report();
        double hashMs = ElapsedMs(hashStart);
        double budget = 1000d / world.TickRate;
        var order = attackTick == 0 ? null : samples.Single(x => x.Tick == attackTick);
        var before = samples.Where(x => x.Tick >= Math.Max(2, splitAt - 1000) && x.Tick < splitAt).ToArray();
        Console.WriteLine("OPENRTS_NAVIGATION_BATTLE:" + JsonSerializer.Serialize(new
        {
            Case = name, Workers = workers, ReverseJobs = reverseJobs, Ticks = ticks,
            InitialCount = initialCount, OrderedUnits = orderedUnits, world.TickRate, BudgetMs = budget,
            ContentFingerprint = catalog.Summary.Fingerprint, report.StateHash, HashMs = hashMs, AttackOrder = order,
            Windows = new[]
            {
                Summarize(attackTick == 0 ? "contact" : "before-order", before, budget),
                Summarize(attackTick == 0 ? "settled" : "after-order", after, budget)
            }
        }));
    }

    private static object Summarize(string stage, TickSample[] samples, double budget) => new
    {
        Stage = stage, FromTick = samples[0].Tick, ToTick = samples[^1].Tick,
        StepP95Ms = P95(samples, x => x.StepMs), AiP95Ms = P95(samples, x => x.AiMs),
        DestinationP95Ms = P95(samples, x => x.DestinationMs), NavigationP95Ms = P95(samples, x => x.NavigationMs),
        FieldBuildP95Ms = P95(samples, x => x.FieldBuildMs), CombatP95Ms = P95(samples, x => x.CombatMs),
        PublishP95Ms = P95(samples, x => x.PublishMs), ViewP95Ms = P95(samples, x => x.ViewMs),
        OverBudget = samples.Count(x => x.StepMs + x.AiMs + x.PublishMs > budget),
        DestinationQueries = samples.Sum(x => x.DestinationQueries), Adjusted = samples.Sum(x => x.Adjusted),
        NoRoute = samples.Sum(x => x.NoRoute), Fields = samples.Sum(x => x.Fields),
        LocalSearches = samples.Sum(x => x.LocalSearches), ReusedLocalFailures = samples.Sum(x => x.ReusedLocalFailures),
        Shots = samples.Sum(x => x.Shots),
        Slowest = samples.MaxBy(x => x.StepMs)
    };

    private static double P95(TickSample[] samples, Func<TickSample, double> metric) =>
        Math.Round(samples.Select(metric).Order().ElementAt((int)Math.Ceiling(samples.Length * .95) - 1), 3);

    private static int Unit(UnitCatalog catalog, string id) =>
        catalog.Units.Select((type, index) => (type.Id, index)).Single(x => x.Id == id).index;

    private static double ElapsedMs(long start) => Ms(Stopwatch.GetTimestamp() - start);
    private static double Ms(long duration) => duration * 1000d / Stopwatch.Frequency;

    private sealed record TickSample(int Tick, double StepMs, double AiMs, double DestinationMs, double NavigationMs,
        double FieldBuildMs, double CombatMs, double PublishMs, double ViewMs, int DestinationQueries, int Adjusted,
        int NoRoute, int Fields, int LocalSearches, int ReusedLocalFailures, int Waiting, int Shots);
}
