using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    private readonly record struct Reading(long Tick, int Count);
    private static readonly SimulationEvent<Reading> Changed = new("signals.changed");
    private static readonly SimulationEvent<int> Flash = new("signals.flash");
    private static readonly SimulationEvent<long> Clock = new("signals.clock");
    private static readonly TraitView<Reading> Detail = new("signals.detail");
    private static readonly TraitView<int> Light = new("signals.light");

    private sealed class Beacon : IUnitTrait
    {
        internal int Count;
        public void Advance(UnitActor self, GameplayTick tick)
        {
            Count++;
            tick.Emit(Changed, self.Id, new Reading(tick.Tick, Count));
            tick.Emit(Flash, self.Id, Count);
            if (self.Id == new EntityId(1)) tick.Emit(Clock, tick.Tick);
        }
        public void ReadState(BinaryReader reader) => Count = reader.ReadInt32();
        public void WriteState(BinaryWriter writer) => writer.Write(Count);
    }

    private static GameDefinition Beacons() => Builder().AddModule(new Module("signals", r =>
    {
        r.AddUnitTrait<PulseOptions>("Signal", (context, _) => context.Key == "Signal@east"
            ? static () => new Beacon() : static () => new Charge(), GameplayPhase.EndOfTick, multiple: true);
        r.AddEvent(Changed);
        r.AddEvent(Flash, OutputAudience.Visible);
        r.AddEvent(Clock, OutputAudience.Global);
        r.AddTraitView<Beacon, Reading>(Detail, "Signal@east", static (state, _, tick) => new(tick, state.Count));
        r.AddTraitView<Beacon, int>(Light, "Signal@east", static (state, _, _) => state.Count, OutputAudience.Visible);
    })).Build(WithYaml("^empty: {}", TraitYaml));

    private static void OutputVisibility()
    {
        var game = Beacons();
        var layer = new MapLayer(["grass"], new int[24 * 24]);
        var inputs = game.FromCompiled(MapCompiler.Compile(new("scouts", false, 24, 24, layer, layer,
            [new("blue"), new("red")],
            [new("first", "courier", new(2048, 2048), "blue"), new("near", "courier", new(4096, 2048), "red"),
             new("far", "courier", new(20480, 20480), "red")]), game.Catalog));
        foreach (var fog in new[] { FogMode.Hidden, FogMode.Visible })
        {
            var match = game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41) with
                { Authority = CommandAuthority.LocalSandbox, Fog = fog }).Require();
            using var world = match.CreateWorld();
            var frames = new FrameExchange();
            world.Step();
            frames.TryPublish(world);
            using var raw = frames.AcquireLatest()!;
            using var blue = frames.AcquireLatest(1)!;
            using var red = frames.AcquireLatest(2)!;
            var ids = blue.TraitViews(Light).ToArray().Select(v => v.Entity).ToArray();
            NavigationChecks.Check(blue.Viewer == 1 && red.Viewer == 2 && raw.Viewer == 0 &&
                ids.Length == (fog == FogMode.Hidden ? 2 : 3) && ids.SequenceEqual(ids.OrderBy(id => id.Value)) &&
                raw.TraitViews(Detail).Length == 3 && blue.TraitViews(Detail).Length == 1 && red.TraitViews(Detail).Length == 2 &&
                !blue.TryGetTraitView(new TraitView<long>(Light.Id), ids[0], out _), "Wrong projected audience or type.");
            var events = world.Events.ToArray().Where(e => e.Kind == WorldEventKind.Custom).ToArray();
            var visible = events.Where(e => e.ForViewer(1) != null).ToArray();
            NavigationChecks.Check(events.Length == 7 && visible.Count(e => e.TryGet(Changed, out _)) == 1 &&
                visible.Where(e => e.TryGet(Flash, out _)).Select(e => e.Entity).SequenceEqual(ids) &&
                visible.Single(e => e.CustomId == Clock.Id).TryGet(Clock, out long tick) && tick == 1, "Event audience mismatch.");
            var mine = visible.Single(e => e.CustomId == Changed.Id);
            NavigationChecks.Check(mine.Owner == 1 && mine.Position != default && mine.TryGet(Changed, out var reading) &&
                blue.TryGetTraitView(Detail, mine.Entity, out var sample) && reading == sample &&
                !mine.TryGet(new SimulationEvent<int>(Changed.Id), out _), "Wrong source, value or event type.");
            world.Step([new(2, 0, 1, CommandKind.Remove, mine.Entity)]);
            NavigationChecks.Check(mine.ForViewer(1) != null && mine.ForViewer(2) == null, "Removal changed an earlier event.");
            for (int i = 0; i < 4; i++) NavigationChecks.Check(frames.TryPublish(world), "Could not rotate free slots.");
            using var latest = frames.AcquireLatest(1)!;
            NavigationChecks.Check(latest.TraitViews(Detail).IsEmpty && blue.TraitViews(Detail).Length == 1, "Stale or overwritten sample.");
        }
    }

    private static void OutputSensors()
    {
        var rules = new GameplayMechanics
        {
            FogCellSize = 1024,
            Events = new Dictionary<string, EventDefinition>
            {
                [Changed.Id] = new(typeof(Reading), OutputAudience.Owner),
                [Flash.Id] = new(typeof(int), OutputAudience.Visible),
                [Clock.Id] = new(typeof(long), OutputAudience.Global)
            },
            UnitTraits = [new(0, "signals", 1, "Signal", GameplayPhase.EndOfTick, () => new Beacon())
            {
                Views = [TraitProjection.Create<Beacon, int>(Light, (state, _, _) => state.Count, OutputAudience.Visible)]
            }]
        };
        using var world = SimulationWorld.CreateWithMechanics(rules,
            [new("beacon", 100, body: BodyShape.None, sensors: new(concealments: [new("optical", "scan")])),
             new("monitor", 100, body: BodyShape.None, visionRadius: 8192, sensors: new(detectors:
                 [new("optical", "visual", 8192, SensorDisplay.Model, ["scan"], LiveObservationFields.Health)]))],
            16384, 8192, players: [new(1, "Blue"), new(2, "Red")]);
        var beacon = world.AddInitialUnit(0, new(2048, 4096), 1);
        world.AddInitialUnit(1, new(4096, 4096), 2);
        world.Step();
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var monitor = frames.AcquireLatest(2)!;
        var flash = world.Events.ToArray().Single(e => e.CustomId == Flash.Id);
        NavigationChecks.Check(monitor.Poses.ToArray().Any(p => p.Id == beacon) && monitor.TraitViews(Light).IsEmpty &&
            flash.ForViewer(2) == null && flash.ForViewer(1) != null, "Health-only observation disclosed a trait.");
    }

    private static void OutputDelivery()
    {
        var match = ActionMatch(Beacons());
        using var session = new SimulationSession(() => match.CreateWorld(), startPaused: true);
        FrameExchange.FrameLease WaitFor(long tick)
        {
            NavigationChecks.Check(SpinWait.SpinUntil(() =>
            {
                using var frame = session.Frames.AcquireLatest();
                return frame?.Tick == tick;
            }, TimeSpan.FromSeconds(5)), "Session did not publish the expected frame.");
            return session.Frames.AcquireLatest()!;
        }

        using var first = WaitFor(0);
        session.StepOnce();
        using var second = WaitFor(1);
        session.StepOnce();
        using var third = WaitFor(2);
        session.StepOnce();
        session.StepOnce();
        var received = new List<Reading>();
        NavigationChecks.Check(SpinWait.SpinUntil(() =>
        {
            while (session.TryReadEvent(out var e))
                if (e.TryGet(Changed, out var reading)) received.Add(reading);
            return received.Count >= 4;
        }, TimeSpan.FromSeconds(5)), "Events stalled with all three frames pinned.");
        using var last = session.Frames.AcquireLatest()!;
        NavigationChecks.Check(received.SequenceEqual([new(1, 1), new(2, 2), new(3, 3), new(4, 4)]) &&
            last.Tick == 2 && first.TraitViews(Detail)[0].Value == new Reading(0, 0), "Dropped or reordered notifications.");
        first.Dispose();
        NavigationChecks.Reject<ObjectDisposedException>(() => first.TryGetTraitView(Detail, new(1), out _));
        NavigationChecks.Reject<ObjectDisposedException>(() => first.TraitViews(Detail));
        session.StepOnce();
        using var next = WaitFor(5);
        NavigationChecks.Check(next.TraitViews(Detail)[0].Value == new Reading(5, 5), "Projection did not resume.");
    }

    private static void OutputRecovery()
    {
        var game = ActionGame(extra: r =>
        {
            r.AddEvent(Changed);
            r.AddTraitView<Charge, Reading>(Detail, "Signal@east", static (state, _, tick) => new(tick, state.Value));
        });
        var match = game.Bind(SignalMap(game, false), ActionMatch(ActionGame()).Recipe).Require();
        using var world = match.CreateWorld();
        world.Step([Custom(1, 1, "charge")]);
        var report = world.Report();
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var original = frames.AcquireLatest()!;
        using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => match.CreateWorld(2));
        frames.TryPublish(copy);
        using var resumed = frames.AcquireLatest()!;
        NavigationChecks.Check(copy.Events.IsEmpty && copy.Report() == report && world.Report() == report &&
            resumed.TraitViews(Detail).SequenceEqual(original.TraitViews(Detail)) &&
            resumed.TryGetTraitView(Detail, new(1), out var value) && value == new Reading(1, 1),
            "Projection changed identity or failed to rebuild passive state.");

        static PreparedMatch Orders(bool registered) => ActionMatch(ActionGame(extra: r =>
        {
            if (registered) r.AddEvent(Flash);
            r.AddOrder<Charge>("flash", "Signal@west", UnitActionTarget.None, (_, actor) => actor.Halt(),
                (_, actor) => { actor.Emit(Flash, 42); actor.Complete(); });
        }));
        using var sender = Orders(true).CreateWorld();
        sender.Step([Custom(1, 1, "flash")]);
        NavigationChecks.Check(sender.Events.ToArray().Single(e => e.CustomId == Flash.Id).TryGet(Flash, out int sent) &&
            sent == 42, "An order could not notify its owner.");
        using var missing = Orders(false).CreateWorld();
        NavigationChecks.Reject<InvalidOperationException>(() => missing.Step([Custom(1, 1, "flash")]));

        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r => { r.AddEvent(Changed); r.AddEvent(new SimulationEvent<int>(Changed.Id)); }));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r => r.AddEvent(new SimulationEvent<int>("bad id"))));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r => r.AddTraitView<Charge, int>(Light, "Missing", (_, _, _) => 1)));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddTraitView<Charge, int>(Light, "Signal@east", (_, _, _) => 1, OutputAudience.Global)));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
        {
            r.AddTraitView<Charge, int>(Light, "Signal@east", (_, _, _) => 1);
            r.AddTraitView<Charge, int>(Light, "Signal@west", (_, _, _) => 2);
        }));
        NavigationChecks.Reject<InvalidOperationException>(() => ActionMatch(ActionGame(extra: r =>
            r.AddTraitView<Beacon, int>(Light, "Signal@east", (_, _, _) => 1))).CreateWorld());
    }
}
