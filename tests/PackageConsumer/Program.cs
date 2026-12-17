using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Game.Networking;
using OpenWarfareRTS.Network;

var files = new Dictionary<string, string>
{
    ["game.yaml"] = """
        Version: 1
        Title: Path
        Rules: [units.yaml]
        Terrain: [terrain.yaml]
        Settings: [settings.yaml]
        Mechanics: [clock.yaml]
        """,
    ["clock.yaml"] = "clock: {Counter: {Increment: 3}}",
    ["settings.yaml"] = "Match: {DefaultMap: field.yaml, DefaultStartSet: start.yaml}",
    ["terrain.yaml"] = """
        grass: {Terrain: {Default: true}}
        wheels: {Locomotor: {Terrain: {grass: {}}}}
        """,
    ["units.yaml"] = "rover: {Health: {HP: 100}, Body: {Radius: 256}, Movement: {Locomotor: wheels}, Signal: {Increment: 2}}",
    ["start.yaml"] = """
        version: 1
        id: survey
        credits: 0
        units: [{type: rover, offset: [0, 0]}]
        """,
    ["field.yaml"] = """
        version: 1
        id: field
        kind: skirmish
        size: [8, 4]
        cellSize: 1024
        terrain:
          palette: { G: grass }
          rows: [GGGGGGGG, GGGGGGGG, GGGGGGGG, GGGGGGGG]
        starts: [{id: west, position: [1536, 1536]}, {id: east, position: [6656, 2560]}]
        objects: []
        """
};
GameDefinition Build() => GameBuilder.Standard("path").AddModule(new PowerModule()).Build(GameManifest.Load(new ContentFiles(path => files[path], _ => null)));
var game = Build();
var inputs = game.LoadDefaultMatch();
var options = new MatchSetupOptions(inputs.Map.Id, inputs.StartSet!.Id, 2, 1, 25,
    [new(SlotController.Human, 0), new(SlotController.Human, 1), new(SlotController.None, 0), new(SlotController.None, 0)],
    Local: true).Bind(inputs.Map, inputs.StartSet);
var match = game.Prepare(inputs, MatchDocument.Request(options, inputs.Map)).Require();
if (match.Recipe.Version != 2 || !match.Recipe.Rules.Select(r => r.Operation).SequenceEqual(["production.wrap", "traits", "mechanics"]))
    throw new InvalidDataException("The external rule was not recorded.");
var document = new MatchDocument(options, match.Recipe);
using var recorder = new LocalReplayRecorder("match.journal", document.Describe(), document.Write(),
    options.Seats.Select(s => s.Controller).ToArray());
using var session = new SimulationSession(() => match.CreateWorld(), startPaused: true,
    validateTurn: recorder.ValidateTurn, observeTick: recorder.ObserveTick);
using var input = new ActionInput(match);
var button = match.Actions.ForType(0).Single();
session.SubmitForPlayer(1, input.Begin(1, button, new([new(1)]))!.Value);
using (var initial = match.CreateWorld())
{
    var frames = new FrameExchange();
    frames.TryPublish(initial);
    using var frame = frames.AcquireLatest(1)!;
    var order = input.ResolveContextOrder(frame, 1, [new(1)], new(new WorldPosition(4608, 1536)));
    session.SubmitForPlayer(1, order!.Value.Command);
}
for (int i = 0; i < 8; i++) session.StepOnce();
if (!SpinWait.SpinUntil(() =>
    {
        using var frame = session.Frames.AcquireLatest();
        return frame?.Tick == 8 || session.Completion.IsCompleted;
    }, TimeSpan.FromSeconds(10))) throw new TimeoutException();
if (session.Completion.IsCompleted) await session.Completion;
using (var frame = session.Frames.AcquireLatest(1)!)
{
    if (!frame.TryGetTraitView(PowerModule.Level, new(1), out var level) || level != 17 ||
        frame.TraitViews(PowerModule.Level).Length != 1)
        throw new InvalidDataException("Incorrect signal projection.");
}
var activated = 0;
while (session.TryReadEvent(out var e))
    if (e.TryGet(PowerModule.Activated, out var initial) && initial == 1 && e.ForViewer(2) == null) activated++;
if (activated != 1) throw new InvalidDataException("Expected one private activation.");
var recorded = recorder.Complete();
var fresh = Build();
using var journal = File.OpenRead("match.journal");
var replay = MatchReplay.Replay(journal, fresh, path => new(path, files[path]));
if (match.RunHeadless(8, session.GetCommandLog()) != replay ||
    MatchReplay.Record("headless.journal", match, 8, session.GetCommandLog()) != replay)
    throw new InvalidDataException("Headless module diverged from the session.");
if (replay != recorded || replay.Tick != 8 || session.GetCommandLog().Length != 2)
    throw new InvalidDataException("Local match and replay diverged.");
Console.WriteLine($"PASS isolated package match and replay {replay.StateHash}");

internal sealed class PowerModule : IGameModule
{
    internal static readonly SimulationEvent<int> Activated = new("signal.activated");
    internal static readonly TraitView<int> Level = new("signal.level");
    public string Id => "example.power";
    public int RulesVersion => 1;
    public void Register(GameRegistration game)
    {
        game.DecorateProductionRate(rate => rate with { LowPower = ProductionRate.Paused });
        game.AddUnitTrait<CounterOptions>("Signal", static (_, options) => () => new Signal(options.Increment),
            GameplayPhase.AfterMovement, requires: ["Movement"]);
        game.AddEvent(Activated);
        game.AddTraitView<Signal, int>(Level, "Signal", static (signal, _, _) => signal.Value);
        game.AddUnitAction<Signal>("signal.activate", "Signal", UnitActionTarget.None,
            static (signal, actor) => { signal.Activate(); actor.Emit(Activated, signal.Value); return true; });
        game.AddContextOrder("signal.move", static context => context.Hit.Point is { } p
            ? new UnitAction(UnitActionKind.Move, new(context.Selection.ToArray()), p) : null);
        game.AddActionButton(new("signal.activate", "Activate", null, "J", ""));
        game.AddMechanic<CounterOptions>("Counter", GameplayPhase.AfterMovement | GameplayPhase.EndOfTick,
            static (context, options) => new Counter(options.Increment,
                context.Placement.InitialActors.First().Actor));
    }

    private sealed class CounterOptions
    {
        public int Increment { get; set; }
    }

    private sealed class Signal(int increment) : IUnitTrait
    {
        public int Value { get; private set; }
        public void Activate() => Value = 1;
        public void Advance(UnitActor self, GameplayTick tick) => Value += increment;
        public void WriteState(BinaryWriter writer) => writer.Write(Value);
        public void ReadState(BinaryReader reader) => Value = reader.ReadInt32();
    }

    private sealed class Counter(int increment, EntityId actor) : IGameMechanic
    {
        private int _total;
        public void Advance(GameplayTick tick)
        {
            if (!tick.TryGetTrait<Signal>(actor, "Signal", out var signal) || signal.Value != 1 + tick.Tick * 2)
                throw new InvalidDataException("Unit trait did not run before the world mechanic.");
            _total += tick.Phase == GameplayPhase.AfterMovement ? 2 : increment;
            if (tick.Phase == GameplayPhase.EndOfTick && _total != tick.Tick * 5)
                throw new InvalidDataException("Trait or phase was lost.");
        }
        public void WriteState(BinaryWriter writer) => writer.Write(_total);
        public void ReadState(BinaryReader reader) => _total = reader.ReadInt32();
    }
}
