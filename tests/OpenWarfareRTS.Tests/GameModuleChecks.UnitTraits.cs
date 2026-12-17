using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    private sealed class Signal(string key, int step, List<string> log, bool skipRead, bool spawn) : IUnitTrait
    {
        internal int Value;

        public void OnSpawned(UnitActor self, long tick) => log.Add($"+{self.Id.Value}/{key}/{tick}");

        public void OnRestored(UnitActor self, long tick) => log.Add($"restore/{self.Id.Value}/{self.Owner}/{tick}/{key}");

        public void OnOwnerChanged(UnitActor self, uint previousOwner, long tick) =>
            log.Add($"owner/{self.Id.Value}/{previousOwner}/{self.Owner}");

        public void OnRemoved(UnitActor self, UnitRemoval reason, long tick) =>
            log.Add($"-{self.Id.Value}/{key}/{reason}");

        public void OnTransformed(UnitActor self, UnitActor previous, IUnitTrait? source, long tick)
        {
            Value = ((Signal?)source)?.Value ?? -1;
            log.Add($"transfer/{previous.Id.Value}/{self.Id.Value}/{key}/{Value}");
        }

        public void Advance(UnitActor self, GameplayTick tick)
        {
            NavigationChecks.Check(tick.TryGetTrait<Signal>(self.Id, key, out var current) && ReferenceEquals(current, this) &&
                tick.TryGetOwner(self.Id, out uint owner) && self.Owner == owner, "Trait owner or instance mismatch.");
            Value += step;
            log.Add($"{self.Id.Value}/{key}/{tick.Phase}/{Value}");
            if (spawn && tick.Tick == 1 && key == "Signal@east" && tick.Phase == GameplayPhase.AfterProduction)
                NavigationChecks.Check(tick.TrySpawnAtExit(self.Id, self.UnitType, 4096, out var created) &&
                    tick.TryGetTrait<Signal>(created, key, out var fresh) && fresh.Value == 0, "Spawn did not attach fresh state.");
        }

        public void WriteState(BinaryWriter writer) => writer.Write(Value);
        public void ReadState(BinaryReader reader)
        {
            if (!skipRead) Value = reader.ReadInt32();
            log.Add($"read/{key}/{Value}");
        }
    }

    private const GameplayPhase SignalPhases = GameplayPhase.AfterProduction | GameplayPhase.EndOfTick;

    private static GameDefinition Signals(List<string> log, GameplayPhase? phases = SignalPhases,
        bool skipRead = false, bool spawn = false, string target = "quiet", List<Signal>? instances = null) =>
        Builder().AddModule(new Module("signals", registration =>
        {
            registration.AddTransformation(new("convert", "courier", target));
            if (phases == null) registration.AddUnitTrait<PulseOptions>("Signal", true);
            else registration.AddUnitTrait<PulseOptions>("Signal", (context, options) => () =>
            {
                var state = new Signal(context.Key, options.Step, log, skipRead, spawn);
                instances?.Add(state);
                return state;
            }, phases.Value, multiple: true);
        })).Build(WithYaml("^empty: {}", TraitYaml + "\nstation: {Movement: {Enabled: false, Locomotor: tracked}, Health: {HP: 100}, Capturable: {Ticks: 2}, Signal: {Step: 2}}"));

    private static MatchInputs SignalMap(GameDefinition game, bool capture)
    {
        var layer = new MapLayer(["grass"], new int[144]);
        var source = new MapSource("signals", false, 12, 12, layer, layer, [new("blue"), new("red")],
            capture ? [new("station", "station", new(5120, 5120), "neutral"), new("worker", "engineer", new(4096, 5120), "blue"),
                new("elite", "courier", new(8192, 8192), "blue", HealthVariant: new("elite", 180))]
            : [new("runner", "courier", new(5120, 5120), "blue")]);
        return game.FromCompiled(MapCompiler.Compile(source, game.Catalog));
    }

    private static void TraitLifecycle()
    {
        var log = new List<string>();
        var game = Signals(log, spawn: true);
        var inputs = SignalMap(game, false);
        var request = MatchRequest.ForMap(inputs.Map, 41) with { Authority = CommandAuthority.LocalSandbox };
        var match = game.Prepare(inputs, request).Require();
        using var world = match.CreateWorld();
        world.Step();
        NavigationChecks.Check(log.SequenceEqual(["+1/Signal@east/0", "+1/Signal@west/0",
            "1/Signal@east/AfterProduction/1", "+2/Signal@east/1", "+2/Signal@west/1", "1/Signal@west/AfterProduction/5",
            "1/Signal@east/EndOfTick/2", "1/Signal@west/EndOfTick/10", "2/Signal@east/EndOfTick/1", "2/Signal@west/EndOfTick/5"]),
            "Wrong actor/key order, shared instance or recursive spawn: " + string.Join(", ", log));
        var snapshot = world.CaptureSnapshot();
        log.Clear();
        using var copy = SimulationWorld.RestoreSnapshot(snapshot, () => match.CreateWorld(4));
        NavigationChecks.Check(log.SequenceEqual(["+1/Signal@east/0", "+1/Signal@west/0", "read/Signal@east/2", "read/Signal@west/10",
            "restore/1/1/1/Signal@east", "restore/1/1/1/Signal@west", "read/Signal@east/1", "read/Signal@west/5",
            "restore/2/1/1/Signal@east", "restore/2/1/1/Signal@west"]), "Restore replayed a dynamic spawn or lost state.");
        log.Clear();
        WorldCommand[] change = [new(2, 0, 1, CommandKind.Transform, new(1), Action: "convert") { TransformHere = true }];
        world.Step(change);
        copy.Step(change);
        for (int i = 0; i < 10 && !log.Any(s => s.StartsWith("transfer/")); i++) { world.Step(); copy.Step(); }
        NavigationChecks.Check(log.Count(s => s.StartsWith("transfer/1/3/Signal@east/")) == 2 &&
            !log.Any(s => s.StartsWith("transfer/1/3/Signal@east/-1")) &&
            log.Count(s => s == "-1/Signal@west/Transformed") == 2 &&
            log.Count(s => s == "-1/Signal@east/Transformed") == 2 &&
            !log.Any(s => s.StartsWith("+3/")) && world.Report() == copy.Report(),
            "Transform failed to transfer only matching state: " + string.Join(", ", log));
        log.Clear();
        world.Step([new(world.Tick + 1, 0, 1, CommandKind.Remove, new(2)),
            new(world.Tick + 1, 0, 2, CommandKind.Destroy, new(3))]);
        world.Step();
        NavigationChecks.Check(log.SequenceEqual(["-2/Signal@east/Removed", "-2/Signal@west/Removed", "-3/Signal@east/Destroyed"]),
            "Removed traits remained scheduled or received wrong reason: " + string.Join(", ", log));
    }

    private sealed class Passive(int size) : IUnitTrait
    {
        private int _value;
        public void OnSpawned(UnitActor self, long tick) => _value = (int)self.Id.Value;
        public void Advance(UnitActor self, GameplayTick tick) => throw new Exception("Unscheduled trait ran.");
        public void WriteState(BinaryWriter writer)
        {
            writer.Write(_value);
            if (size > 0) writer.Write(new byte[size]);
        }
        public void ReadState(BinaryReader reader) => _value = reader.ReadInt32();
    }

    private static void PassiveTraits()
    {
        static SimulationWorld Create(int version = 1, int bytes = 0)
        {
            var rules = new GameplayMechanics
            {
                UnitTraits = [new(0, "passive", version, "Token", 0, () => new Passive(bytes))]
            };
            var world = SimulationWorld.CreateWithMechanics(rules, [new("runner", 100)], 8192, 8192);
            world.AddInitialUnit(0, new(4096, 4096));
            return world;
        }

        using var world = Create();
        world.Step();
        var snapshot = world.CaptureSnapshot();
        using var copy = SimulationWorld.RestoreSnapshot(snapshot, () => Create());
        copy.Step();
        world.Step();
        NavigationChecks.Check(copy.Report() == world.Report(), "Passive state diverged.");
        NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => Create(version: 2)));
        using var oversized = Create(bytes: 1024 * 1024);
        NavigationChecks.Reject<InvalidDataException>(() => oversized.Report());
        NavigationChecks.Reject<InvalidDataException>(() => oversized.CaptureSnapshot());
    }

    internal static void SaveDuringCapture()
    {
        var game = Signals([]);
        var inputs = SignalMap(game, true);
        var match = game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41) with { Authority = CommandAuthority.LocalSandbox }).Require();
        var actors = match.Placement.InitialActors;
        var station = actors.Single(a => a.Owner == 0).Actor;
        var worker = actors.Single(a => inputs.Map.Catalog.Units[a.Type].Id == "engineer").Actor;
        var hashes = new List<string>();
        bool capturing = false;
        using var live = match.StartLocal(new(StartPaused: true, ObserveTick: world =>
        {
            if (world.Tick == 1) capturing = NavigationChecks.Poses(world).Any(p => p.Order.CaptureProgress > 0);
            hashes.Add(world.Report().StateHash);
        }));
        live.Submit(new WorldCommand(0, 0, 0, CommandKind.CaptureTarget, worker, TargetEntity: station));
        LocalMatchChecks.Advance(live, 1);
        NavigationChecks.Check(capturing, "Expected capture in progress.");
        var saved = LocalMatchSave.Read(live.CaptureAsync().GetAwaiter().GetResult().Write());
        LocalMatchChecks.Advance(live, 500);
        var restored = new List<string>();
        using var copy = match.ResumeLocal(saved, new(Realtime: false, EndTick: 501,
            ObserveTick: w => restored.Add(w.Report().StateHash)));
        copy.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        NavigationChecks.Check(restored.SequenceEqual(hashes.Skip(1)), "Capture or custom traits changed after loading.");
    }

    private static void TraitRecovery()
    {
        var log = new List<string>();
        var instances = new List<Signal>();
        var game = Signals(log, instances: instances);
        var inputs = SignalMap(game, true);
        var match = game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41) with { Authority = CommandAuthority.LocalSandbox }).Require();
        var recipe = MatchRecipe.Read(match.Recipe.Write());
        using var world = match.CreateWorld();
        NavigationChecks.Check(instances.Count == 3, "Missing map variant traits.");
        var actors = match.Placement.InitialActors;
        var station = actors.Single(a => a.Owner == 0).Actor;
        var worker = actors.Single(a => inputs.Map.Catalog.Units[a.Type].Id == "engineer").Actor;
        world.Step([new(1, 0, 1, CommandKind.CaptureTarget, worker, TargetEntity: station)]);
        for (int i = 0; i < 6; i++) world.Step();
        NavigationChecks.Check(log.Count(x => x == $"owner/{station.Value}/0/1") == 1, "Missing ownership change: " + string.Join(", ", log));
        var report = world.Report();
        instances[0].Value++;
        NavigationChecks.Check(world.Report() != report, "Actor bytes missing from hash.");
        instances[0].Value--;
        var snapshot = world.CaptureSnapshot();
        var rebound = game.Bind(inputs, recipe).Require();
        using var restored = SimulationWorld.RestoreSnapshot(snapshot, () => rebound.CreateWorld(2));
        NavigationChecks.Check(log.Contains($"restore/{station.Value}/1/7/Signal"), "Restored wrong owner or tick.");
        world.Step();
        restored.Step();
        NavigationChecks.Check(world.Report() == restored.Report(), "Recovered trait state diverged.");
        var broken = Signals([], skipRead: true);
        var invalid = broken.Bind(SignalMap(broken, true), recipe).Require();
        NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => invalid.CreateWorld()));
        foreach (var other in new[] { Signals([], phases: null), Signals([], phases: 0), Signals([], target: "rifleman") })
        {
            var current = SignalMap(other, true);
            NavigationChecks.Check(other.Bind(current, recipe).Diagnostics.Single().Code == "rules.mismatch", "Changed lifecycle accepted.");
            var different = other.Prepare(current, MatchRequest.ForMap(current.Map, 41) with { Authority = CommandAuthority.LocalSandbox }).Require();
            NavigationChecks.Reject<InvalidDataException>(() => SimulationWorld.RestoreSnapshot(snapshot, () => different.CreateWorld()));
        }
        NavigationChecks.Reject<ArgumentOutOfRangeException>(() => Signals([], (GameplayPhase)128));
    }
}
