using System.ComponentModel.DataAnnotations;
using System.Text;
using DeclarativeContent;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    private sealed record Module(string Id, Action<GameRegistration> Configure, int RulesVersion = 1) : IGameModule
    {
        public void Register(GameRegistration game) => Configure(game);
    }

    private sealed class Planner(string label, ISkirmishPlanner? inner = null) : ISkirmishPlanner
    {
        private int _calls;
        public string Diagnostics => $"{label}:{_calls}:{inner?.Diagnostics}";
        public WorldCommand[] Plan(SimulationWorld world)
        {
            _calls++;
            return inner?.Plan(world) ?? [new(world.Tick + 1, 1, 1, CommandKind.Stop)];
        }
    }

    private sealed class VersionedPlanner(int version) : ISavableSkirmishPlanner
    {
        private long _counter;
        public string Diagnostics => _counter.ToString();
        public WorldCommand[] Plan(SimulationWorld world) { _counter++; return []; }
        public int StateVersion => version;
        public void WriteState(BinaryWriter writer, SimulationWorld world) => writer.Write(_counter);
        public void ReadState(BinaryReader reader, SimulationWorld world) => _counter = reader.ReadInt64();
    }

    private static void PlannerSave()
    {
        int version = 1;
        var mod = new Module("planner", r => r.ReplaceBot(_ => new VersionedPlanner(version)));
        var game = Builder().AddModule(mod).Build(Manifest());
        var inputs = game.LoadDefaultMatch().WithDefaultBotProfile();
        var request = new MatchRequest { Seed = 1, Seats = [Seat.Human(1, "red"), Seat.Bot(2, "blue")] };
        var match = game.Prepare(inputs, request).Require();
        using var session = match.StartLocal(new(StartPaused: true));
        LocalMatchChecks.Advance(session, 3);
        var path = Path.GetTempFileName();
        try
        {
            session.SaveAsync(path).GetAwaiter().GetResult();
            var saved = LocalMatchSave.ReadFile(path);
            version = 2;
            using var invalid = match.ResumeLocal(saved, new(StartPaused: true));
            NavigationChecks.Reject<InvalidDataException>(() => invalid.Ready.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
            version = 0;
            using var unsupported = match.StartLocal(new(StartPaused: true));
            NavigationChecks.Reject<NotSupportedException>(() => unsupported.SaveAsync(path).GetAwaiter().GetResult());
            version = 1;
            using var restored = match.ResumeLocal(LocalMatchSave.ReadFile(path), new(StartPaused: true));
            LocalMatchChecks.Advance(restored, 1);
            NavigationChecks.Check(restored.Bots.Single().Diagnostics == "4", "Planner data lost after incompatible save or load.");
        }
        finally { File.Delete(path); }
    }

    public static void Run(Action<string, Action> test)
    {
        test("Local save: versioned custom planner and failed replacement", PlannerSave);
        test("Game modules: builder lifetime, preset isolation and v1 compatibility", Lifetime);
        test("Game modules: production replacement, decorators and strict recipe v2", Production);
        test("Game modules: custom YAML validation, schema and isolated data", Declarations);
        test("Game modules: mechanic order, recipe, world identity and snapshot", Mechanics);
        test("Game modules: unit traits, inheritance, dependencies, map variants and schema", Traits);
        test("Game modules: phase order, world state, structural boundaries and recipe identity", Phases);
        test("Game modules: distinct phase subscriptions and same-tick spawn observations", PhaseEvents);
        test("Game modules: per-actor trait lifecycle, phase membership and replacement", TraitLifecycle);
        test("Game modules: unit trait hash, restore, ownership and compatibility", TraitRecovery);
        test("Game modules: passive unit trait, layout identity and actor byte budget", PassiveTraits);
        test("Game modules: custom orders, action readiness, activation and queue snapshots", ActionQueue);
        test("Game modules: action authority, presentation identity and validation", ActionAuthority);
        test("Game modules: custom action visibility and mixed ownership", ActionVisibility);
        test("Game modules: input modes and shortcuts validate the returned action", ReturnedAction);
        test("Game modules: input state, cursor, selection, queue and compatibility", InputModes);
        test("Game modules: input registration and binding validation", InputRegistration);
        test("Game modules: context priority, hotkeys, readiness and replay", ContextOrders);
        test("Game modules: context scale for 10000 actors", ContextScale);
        test("Game modules: shortcut conflicts and registration lifetime", ShortcutRegistration);
        test("Game modules: typed events, fog and trait views", OutputVisibility);
        test("Game modules: health-only sensor hides events and trait views", OutputSensors);
        test("Game modules: outputs, pinned frames and independent session delivery", OutputDelivery);
        test("Game modules: output validation, projection identity and recovery", OutputRecovery);
        test("Game modules: widget and effect registration, ordering and local identity", Presentation);
        test("Game modules: planner lifecycle, authority, playback and handover", Bots);
        test("Victory: simultaneous headquarters losses, journal, frames and restore", VictoryDraw);
        test("Victory: surrender, statistics, neutrality and rematch", VictorySurrender);
        test("Victory: teams, sparse players and elimination restore", VictoryTeams);
        test("Victory: requirement validation, multiple objectives and identity", VictoryValidation);
        test("Victory: custom condition, last phase, paused session and cancellation", VictoryExtension);
    }

    private static GameBuilder Builder() => GameBuilder.Standard("modules");
    private static GameManifest Manifest() => TestContent.Manifest("isometric/game.yaml");

    private static void Lifetime()
    {
        var manifest = Manifest();
        var key = new MatchPreset<ulong>("duel");
        GameRegistration? leaked = null;
        int calls = 0;
        var module = new Module("duel", r =>
        {
            calls++;
            leaked = r;
            r.AddPreset(key, (map, seed) => MatchRequest.ForMap(map, seed));
        });
        var builder = Builder().AddModule(module);
        NavigationChecks.Reject<ArgumentException>(() => builder.AddModule(module));
        NavigationChecks.Reject<ArgumentException>(() => builder.AddModule(module with { Id = "bad id" }));
        NavigationChecks.Reject<ArgumentException>(() => builder.AddModule(module with { Id = "another", RulesVersion = 0 }));
        var game = builder.Build(manifest);
        NavigationChecks.Reject<InvalidOperationException>(() => builder.AddModule(module));
        NavigationChecks.Reject<InvalidOperationException>(() => builder.Build(manifest));
        NavigationChecks.Reject<InvalidOperationException>(() => leaked!.ReplaceProductionRate(default));
        NavigationChecks.Check(calls == 1, "Module registered more than once.");
        NavigationChecks.Reject<ArgumentException>(() => Builder().AddModule(module).AddModule(module with { Id = "alias" }).Build(manifest));
        var inputs = game.LoadDefaultMatch();
        var request = game.CreateRequest(key, inputs.Map, 41UL);
        var match = game.Prepare(inputs, request).Require();
        var standard = Builder().Build(manifest);
        var direct = standard.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41)).Require();
        NavigationChecks.Check(match.Recipe.Version == 1 && match.Recipe.Write().SequenceEqual(direct.Recipe.Write()),
            "Preparation-only modules changed an ordinary recipe.");
        NavigationChecks.Reject<ArgumentException>(() => standard.CreateRequest(key, inputs.Map, 42UL));
        NavigationChecks.Reject<ArgumentException>(() => game.CreateRequest(new MatchPreset<int>("duel"), inputs.Map, 42));
    }

    private static void Production()
    {
        var manifest = Manifest();
        var replace = new Module("base", r => r.ReplaceProductionRate(new(ProductionRate.Half, ProductionRate.Normal)));
        var first = new Module("first", r => r.DecorateProductionRate(x => x with { LowPower = x.Powered }));
        var last = new Module("last", r => r.DecorateProductionRate(x => x with { Powered = ProductionRate.Paused }));
        NavigationChecks.Reject<InvalidOperationException>(() => Builder().AddModule(replace).AddModule(replace with { Id = "other" }).Build(manifest));
        NavigationChecks.Reject<InvalidOperationException>(() => Builder().AddModule(new Module("invalid", r =>
            r.ReplaceProductionRate(new((ProductionRate)5, ProductionRate.Normal)))).Build(manifest));
        var game = Builder().AddModule(first).AddModule(replace).AddModule(last).Build(manifest);
        var inputs = game.LoadDefaultMatch();
        var request = MatchRequest.ForMap(inputs.Map, 1);
        var match = game.Prepare(inputs, request).Require();
        var data = match.Recipe.Write();
        var recipe = MatchRecipe.Read(data);
        NavigationChecks.Check(recipe.Version == 2 && recipe.Rules.Select(r => r.Module).SequenceEqual(["base", "first", "last"]) &&
            recipe.Rules.Select(r => r.Parameters).SequenceEqual(["12", "11", "01"]), "Wrong composition order.");
        var copy = Builder().AddModule(replace).AddModule(first).AddModule(last).Build(manifest);
        using var a = match.CreateWorld();
        using var b = copy.Bind(inputs, recipe).Require().CreateWorld(4);
        using var baseline = Builder().Build(manifest).Prepare(inputs, request).Require().CreateWorld();
        var poses = new EntityPose[a.Count];
        a.CopyPoses(poses);
        var center = poses.First(p => p.Presentation.Owner == 1 && inputs.Map.Catalog.Units[p.UnitType].Id == "supply-center");
        WorldCommand[] order = [new(1, 1, 1, CommandKind.EnqueueTask, center.Id, Action: "truck")];
        foreach (var world in new[] { a, b, baseline })
        {
            world.Step(order);
            for (int i = 1; i < 8; i++) world.Step();
        }
        var tasks = new TaskPose[1];
        a.CopyTaskPoses(tasks);
        NavigationChecks.Check(a.TaskCount == 1 && tasks[0].Progress == 0 && a.Report() == b.Report(),
            "Bound production policies diverged or the paused queue advanced.");
        baseline.CopyTaskPoses(tasks);
        NavigationChecks.Check(baseline.TaskCount == 1 && tasks[0].Progress > 0, "The default queue failed to advance.");
        foreach (var other in new[]
        {
            Builder().Build(manifest),
            Builder().AddModule(replace).AddModule(last).AddModule(first).Build(manifest),
            Builder().AddModule(replace).AddModule(first).AddModule(last with { RulesVersion = 2 }).Build(manifest)
        })
        {
            NavigationChecks.Check(other.Bind(inputs, recipe).Diagnostics.Single().Code == "rules.mismatch", "Missing or changed rule accepted.");
            var different = other.Prepare(inputs, request).Require();
            using var world = different.CreateWorld();
            using var original = match.CreateWorld();
            NavigationChecks.Check(original.Report() != world.Report() && recipe.Digest != different.Recipe.Digest,
                "Module composition missing from world or recipe identity.");
        }
        var json = Encoding.UTF8.GetString(data);
        foreach (var invalid in new[] { json.Replace("\"parameters\":\"12\"", "\"parameters\":\"92\""), json.Replace("production.wrap", "production"),
            json.Replace("first", "base"), json.Replace("\"version\":2", "\"version\":1"), json.Replace("last", "bad id") })
            NavigationChecks.Reject<InvalidDataException>(() => MatchRecipe.Read(Encoding.UTF8.GetBytes(invalid)));
    }

    private sealed class PulseOptions
    {
        [Required, Range(1, 100)] public int Step { get; set; }
        public Dictionary<string, int> Weights { get; set; } = [];
        public int[] Timing { get; set; } = [1, 2];
    }

    private sealed class Pulse(int step, Action<int> observe, bool skipRead) : IGameMechanic
    {
        private int _value;
        public void Advance(GameplayTick tick) => observe(_value += step);
        public void WriteState(BinaryWriter writer) => writer.Write(_value);
        public void ReadState(BinaryReader reader)
        {
            if (!skipRead) _value = reader.ReadInt32();
        }
    }

    private static GameManifest WithYaml(string yaml, string? units = null)
    {
        var files = new ContentFiles(path => path switch
        {
            "game.yaml" => TestContent.Read("isometric/game.yaml").Text.Replace("test/isometric/units]",
                units == null ? "test/isometric/units]" : "test/isometric/units, extra.yaml]") + "\nMechanics: [custom.yaml]\n",
            "extra.yaml" => units!,
            "custom.yaml" => yaml,
            _ => TestContent.Files.Read(path).Text
        }, path => Directory.Exists(Path.Combine("sandbox/content", path))
            ? TestContent.Files.Expand([path]).Select(x => x.Name).ToArray() : null);
        return GameManifest.Load(files);
    }

    private static void Declarations()
    {
        var data = new Module("data", r => r.AddDeclaration<PulseOptions>("Table"));
        var game = Builder().AddModule(data).Build(WithYaml("rates: {Table: {Step: 2}}"));
        game.Declarations.Get<PulseOptions>("rates", "Table").Step++;
        NavigationChecks.Check(game.Declarations.Get<PulseOptions>("rates", "Table").Step == 2 &&
            game.Declarations.Schema().ToJsonString().Contains("Table"), "Options leaked between callers or schema missing.");
        NavigationChecks.Reject<ArgumentException>(() => game.Declarations.Get<string>("rates", "Table"));
        NavigationChecks.Reject<ArgumentException>(() => Builder().AddModule(data).AddModule(data with { Id = "conflict" }).Build(Manifest()));
        foreach (string yaml in new[] { "rates: {Unknown: {}}", "^base: {Unknown: {}}", "rates: {Table: {}}",
            "rates: {Table: {Step: 0}}", "rates: {Table: {Step: 1, Typo: 2}}", "rates: {Table@a@b: {Step: 1}}" })
            NavigationChecks.Reject<ContentException>(() => Builder().AddModule(data).Build(WithYaml(yaml)));
        var unused = Builder().AddModule(data).Build(WithYaml("^base: {Table: {}}"));
        NavigationChecks.Check(unused.Rules.Count == 0, "Abstract declarations changed the game.");
    }

    private static void Mechanics()
    {
        const string yaml = """
            ^base:
              Pulse@b: { Step: 5 }
            run:
              Inherits: ^base
              Pulse@a: { Step: 2 }
            rates:
              Table: { Step: 1, Weights: { b: 3, a: 2 } }
            """;
        const string flat = """
            rates: {Table: {Weights: {a: 2, b: 3}, Step: 1, Timing: [1, 2]}}
            run: {Pulse@a: {Step: 02}, Pulse@b: {Step: 5}}
            """;
        var trace = new List<int>();
        var data = new Module("data", r => r.AddDeclaration<PulseOptions>("Table"));
        Module Module(bool skipRead = false) => new("time", r =>
        {
            r.DecorateProductionRate(x => x);
            r.AddMechanic<PulseOptions>("Pulse", (context, options) =>
                new Pulse(options.Step + context.Declarations.Get<PulseOptions>("rates", "Table").Step, trace.Add, skipRead));
        });
        GameDefinition Build(string text, int version = 1, bool skipRead = false) =>
            Builder().AddModule(Module(skipRead) with { RulesVersion = version }).AddModule(data).Build(WithYaml(text));
        var game = Build(yaml);
        var inputs = game.LoadDefaultMatch();
        var request = MatchRequest.ForMap(inputs.Map, 1);
        var match = game.Prepare(inputs, request).Require();
        var recipe = MatchRecipe.Read(match.Recipe.Write());
        var copy = Builder().AddModule(data).AddModule(Module()).Build(WithYaml(flat));
        var bound = copy.Bind(inputs, recipe).Require();
        NavigationChecks.Check(recipe.Rules.Select(r => r.Module).SequenceEqual(["time", "data", "time"]) &&
            copy.Prepare(inputs, request).Require().Recipe.Digest == recipe.Digest, "Non-canonical YAML identity.");
        using var a = match.CreateWorld();
        using var b = bound.CreateWorld(4);
        a.Step(); a.Step(); b.Step();
        NavigationChecks.Check(trace.SequenceEqual([3, 6, 6, 12, 3, 6]), "Wrong order or shared mechanic state.");
        var snapshot = a.CaptureSnapshot();
        using var restored = SimulationWorld.RestoreSnapshot(snapshot, () => bound.CreateWorld(2));
        b.Step();
        a.Step(); b.Step(); restored.Step();
        NavigationChecks.Check(a.Report() == b.Report() && b.Report() == restored.Report() && trace.TakeLast(2).SequenceEqual([9, 18]),
            "Rebound or restored mechanic diverged.");
        var broken = Build(flat, skipRead: true).Bind(inputs, recipe).Require();
        NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => broken.CreateWorld()));
        foreach (var other in new[] { Build(flat, 2), Build(flat.Replace("a: 2", "a: 4")), Build(flat.Replace("[1, 2]", "[2, 1]")),
            Build(flat.Replace("Step: 5", "Step: 6")), Builder().Build(Manifest()) })
        {
            var changed = other.Prepare(inputs, request).Require();
            NavigationChecks.Check(other.Bind(inputs, recipe).Diagnostics.Single().Code == "rules.mismatch", "Changed YAML rules accepted.");
            NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => changed.CreateWorld()));
        }
        var invalid = Encoding.UTF8.GetString(recipe.Write()).Replace(recipe.Rules[1].Parameters, "invalid");
        NavigationChecks.Reject<InvalidDataException>(() => MatchRecipe.Read(Encoding.UTF8.GetBytes(invalid)));
    }

    private const string TraitYaml = """
        ^relay:
          Signal@west: {Step: 2, Weights: {b: 3, a: 2}}
          Signal@east: {Step: 1}
        courier:
          Inherits: rifleman
          Inherits@extra: ^relay
          Signal@west: {Step: 5}
        quiet:
          Inherits: courier
          -Signal@west:
        """;

    private static void Traits()
    {
        var signal = new Module("signal", r => r.AddUnitTrait<PulseOptions>("Signal", true, "Movement"));
        GameDefinition Build(string yaml) => Builder().AddModule(signal).Build(WithYaml("^empty: {}", yaml));
        var game = Build(TraitYaml);
        var catalog = game.Catalog;
        var traits = catalog.Traits;
        int courier = catalog.Units.ToList().FindIndex(u => u.Id == "courier");
        int quiet = catalog.Units.ToList().FindIndex(u => u.Id == "quiet");
        traits.Get<PulseOptions>(courier, "Signal@west").Weights.Clear();
        var copy = traits.Get<PulseOptions>(courier, "Signal@west");
        NavigationChecks.Check(copy.Step == 5 && copy.Weights.Keys.SequenceEqual(["a", "b"]) &&
            traits.All<PulseOptions>(courier).Select(t => t.Key).SequenceEqual(["Signal@east", "Signal@west"]) &&
            !traits.TryGet<PulseOptions>(quiet, "Signal@west", out _) &&
            traits.Get<PulseOptions>(quiet, "Signal@east").Step == 1, "Trait inheritance, order or isolation failed.");
        string schema = traits.Schema().ToJsonString();
        NavigationChecks.Check(schema.Contains("Signal") && schema.Contains("Health"), "Rules schema missing traits.");
        var reordered = Build(TraitYaml.Replace("b: 3, a: 2", "a: 2, b: 3"));
        NavigationChecks.Check(game.ContentFingerprint == reordered.ContentFingerprint &&
            game.Rules.SequenceEqual(reordered.Rules) && game.Rules.Single().Operation == "traits", "Unstable trait identity.");
        var standard = Builder().Build(Manifest());
        var unused = Builder().AddModule(signal).Build(Manifest());
        NavigationChecks.Check(standard.ContentFingerprint == unused.ContentFingerprint && unused.Rules.Count == 0,
            "An unused trait registration changed the catalog.");
        NavigationChecks.Reject<ArgumentException>(() => Builder().AddModule(new Module("duplicate",
            r => r.AddUnitTrait<PulseOptions>("Health"))).Build(Manifest()));
        NavigationChecks.Reject<ContentException>(() => Builder().Build(WithYaml("^empty: {}", TraitYaml)));
        NavigationChecks.Reject<ContentException>(() => Builder().AddModule(new Module("single",
            r => r.AddUnitTrait<PulseOptions>("Signal"))).Build(WithYaml("^empty: {}", TraitYaml)));
        foreach (var invalid in new[] { "^bad: {Signal: {Step: 0}}", "bad: {Health: {HP: 1}, Signal: {Step: 1}}",
            TraitYaml.Replace("Step: 5", "Spelling: 5"), TraitYaml.Replace("Step: 5", "Step: 0") })
            NavigationChecks.Reject<ContentException>(() => Build(invalid));
        var layer = new MapLayer(["grass"], new int[144]);
        var variant = catalog.PrepareMapUnits(new("variant", false, 12, 12, layer, layer,
            [new("blue"), new("red")], [new("elite", "courier", new(5120, 1024), "blue", HealthVariant: new("elite", 180))]));
        NavigationChecks.Check(variant.Traits.Get<PulseOptions>(variant.Units.Count - 1, "Signal@west").Step == 5,
            "Derived map unit lost its base traits.");
    }

    private sealed class PhaseCounter(EntityId actor, int type, int step, List<(GameplayPhase Phase, int Count)> trace)
        : IGameMechanic
    {
        private int _count;
        public void Advance(GameplayTick tick)
        {
            NavigationChecks.Check(tick.TryGetUnitType(actor, out int actual) && actual == type, "Wrong runtime unit type.");
            NavigationChecks.Check(tick.CanSpawnOrTransform ==
                (tick.Phase is GameplayPhase.AfterProduction or GameplayPhase.EndOfTick), "Wrong structural boundary.");
            if (!tick.CanSpawnOrTransform)
            {
                try { tick.TrySpawnAtExit(actor, type, 1, out _); }
                catch (InvalidOperationException) { trace.Add((tick.Phase, _count += step)); return; }
                throw new Exception("Structural mutation accepted during an early phase.");
            }
            trace.Add((tick.Phase, _count += step));
        }
        public void WriteState(BinaryWriter writer) => writer.Write(_count);
        public void ReadState(BinaryReader reader) => _count = reader.ReadInt32();
    }

    private static void Phases()
    {
        var trace = new List<(GameplayPhase Phase, int Count)>();
        GameplayPhase[] order = [GameplayPhase.AfterCommands, GameplayPhase.AfterMovement, GameplayPhase.AfterCombat,
            GameplayPhase.BeforeSupply, GameplayPhase.AfterProduction, GameplayPhase.EndOfTick];
        var all = order.Aggregate((a, b) => a | b);
        GameDefinition Build(GameplayPhase phases, string units = TraitYaml) => Builder().AddModule(new Module("cycle", r =>
        {
            r.AddUnitTrait<PulseOptions>("Signal", true);
            r.AddMechanic<PulseOptions>("Measure", phases, (context, options) =>
            {
                var actor = context.Placement.InitialActors.First();
                var tag = context.Traits.Get<PulseOptions>(context.UnitType("courier"), "Signal@west");
                return new PhaseCounter(actor.Actor, actor.Type, tag.Step + options.Step, trace);
            });
        })).Build(WithYaml("test: {Measure: {Step: 1}}", units));
        foreach (var invalid in new[] { (GameplayPhase)0, all | (GameplayPhase)128 })
            NavigationChecks.Reject<ArgumentOutOfRangeException>(() => Build(invalid));
        var game = Build(all);
        var inputs = game.LoadDefaultMatch();
        var request = MatchRequest.ForMap(inputs.Map, 41);
        var match = game.Prepare(inputs, request).Require();
        var recipe = MatchRecipe.Read(match.Recipe.Write());
        NavigationChecks.Check(recipe.Rules.Select(r => r.Operation).SequenceEqual(["traits", "mechanics"]), "Missing extension rules.");
        using var a = match.CreateWorld();
        a.Step();
        NavigationChecks.Check(trace.Select(t => t.Phase).SequenceEqual(order) &&
            trace.Select(t => t.Count).SequenceEqual([6, 12, 18, 24, 30, 36]), "Phase order or shared state mismatch.");
        var snapshot = a.CaptureSnapshot();
        var rebound = Build(all).Bind(inputs, recipe).Require();
        using var b = SimulationWorld.RestoreSnapshot(snapshot, () => rebound.CreateWorld(4));
        trace.Clear();
        a.Step(); b.Step();
        NavigationChecks.Check(a.Report() == b.Report() && trace.Count == 12 &&
            trace.Take(6).SequenceEqual(trace.Skip(6)) && trace.Last().Count == 72, "Phase state lost on restore.");
        foreach (var changed in new[] { Build(GameplayPhase.EndOfTick), Build(all, TraitYaml.Replace("Step: 5", "Step: 4")) })
        {
            var current = changed.LoadDefaultMatch();
            var other = changed.Prepare(current, request).Require();
            NavigationChecks.Check(changed.Bind(current, recipe).Diagnostics.Single().Code == "rules.mismatch" &&
                other.Recipe.Digest != recipe.Digest, "Phase/trait change accepted.");
            NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => other.CreateWorld()));
        }
    }

    private sealed class PhaseProbe(EntityId source, int product, bool spawn, List<GameplayPhase> calls) : IGameMechanic
    {
        public void Advance(GameplayTick tick)
        {
            calls.Add(tick.Phase);
            if (spawn)
            {
                NavigationChecks.Check(tick.TrySpawnAtExit(source, product, 4096, out _), "No exit for custom actor.");
                return;
            }
            int seen = 0;
            foreach (ref readonly var e in tick.Events)
                if (e.Kind == WorldEventKind.Spawned && tick.TryGetUnitType(e.Entity, out int type) && type == product)
                    seen++;
            NavigationChecks.Check(seen == (tick.Phase == GameplayPhase.EndOfTick ? 1 : 0), "Spawn event crossed the wrong phase.");
        }

        public void WriteState(BinaryWriter writer) { }
        public void ReadState(BinaryReader reader) { }
    }

    private static void PhaseEvents()
    {
        var calls = new List<GameplayPhase>();
        var game = Builder().AddModule(new Module("waves", r =>
        {
            r.AddUnitTrait<PulseOptions>("Signal", true);
            r.AddMechanic<PulseOptions>("Observer", GameplayPhase.AfterCommands | GameplayPhase.EndOfTick,
                (context, _) => new PhaseProbe(default, context.UnitType("courier"), false, calls));
            r.AddMechanic<PulseOptions>("Spawn", GameplayPhase.AfterProduction, (context, _) =>
                new PhaseProbe(context.Placement.InitialActors.First(a => a.Owner == 1).Actor,
                    context.UnitType("courier"), true, calls));
        })).Build(WithYaml("test: {Observer: {Step: 1}, Spawn: {Step: 1}}", TraitYaml));
        var inputs = game.LoadDefaultMatch();
        var prepared = game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41)).Require();
        using var world = prepared.CreateWorld();
        world.Step();
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => prepared.CreateWorld());
        restored.Step();
        GameplayPhase[] expected = [GameplayPhase.AfterCommands, GameplayPhase.AfterProduction, GameplayPhase.EndOfTick];
        NavigationChecks.Check(calls.SequenceEqual(expected.Concat(expected)) && restored.Count == world.Count + 1,
            "Subscriptions leaked between phases or restored entities were lost.");
    }

    private static void Bots()
    {
        var manifest = Manifest();
        var ticks = new List<long>();
        var custom = new Module("custom", r => r.ReplaceBot(ctx =>
        {
            ticks.Add(ctx.InitialTick);
            return ctx.CreateStandard();
        }, "strategy=1"));
        var wrap = new Module("observe", r => r.DecorateBot((ctx, next) => new Planner($"p{ctx.PlayerId}", next)));
        var game = Builder().AddModule(wrap).AddModule(custom).Build(manifest);
        var inputs = game.LoadDefaultMatch().WithDefaultBotProfile();
        var request = new MatchRequest { Seed = 1, Seats = [Seat.Human(1, "red"), Seat.Bot(2, "blue")] };
        var match = game.Prepare(inputs, request).Require();
        var recipe = MatchRecipe.Read(match.Recipe.Write());
        NavigationChecks.Check(ticks.Count == 0 && recipe.Rules[0].Parameters == "strategy=1" &&
            game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 1)).Require().Recipe.Version == 1, "Eager or unused planner.");
        var first = match.CreateBot(2);
        var second = match.CreateBot(2, 45);
        using var world = match.CreateWorld();
        first.Plan(world);
        NavigationChecks.Check(ticks.SequenceEqual([0L, 45L]) && first.Diagnostics.StartsWith("p2:1:") && second.Diagnostics.StartsWith("p2:0:"),
            "Planner shared state or lost the handover tick.");
        using var session = game.Bind(inputs, recipe).Require().StartLocal(new(Realtime: false, EndTick: 60));
        var report = session.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        var playback = Builder().Build(manifest).Bind(inputs, recipe).Require();
        NavigationChecks.Reject<InvalidDataException>(() => playback.StartLocal());
        using var replay = playback.CreateWorld();
        NavigationChecks.Check(DiagnosticScenario.Run(replay, 60, session.GetCommandLog()) == report, "Playback required the planner.");
        using var unsupported = match.StartLocal(new(StartPaused: true));
        NavigationChecks.Reject<NotSupportedException>(() => unsupported.CaptureAsync().GetAwaiter().GetResult());
        var invalid = Builder().AddModule(new Module("invalid", r => r.ReplaceBot(_ => new Planner("foreign")))).Build(manifest);
        NavigationChecks.Reject<InvalidOperationException>(() => invalid.Prepare(inputs, request).Require().CreateBot(2).Plan(world));
    }
}
