using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    private sealed record TestCursor(string Id) : CursorBinding(Id);

    private sealed class PickTwice(Action closed) : IInputMode
    {
        private EntityId _first;
        public TargetChoice Preview(TargetContext context) => context.DefaultTarget;
        public InputResult Confirm(TargetContext context, TargetChoice choice)
        {
            if (_first != default)
                return new(new UnitAction(UnitActionKind.Follow, new([_first]), Target: choice.Entity));
            _first = choice.Entity;
            return new(null, Continue: true);
        }
        public void Dispose() => closed();
    }

    private static void InputModes()
    {
        int closed = 0;
        var cursor = new TestCursor("test.cursor");
        var game = ActionGame(extra: r =>
        {
            r.AddInputMode(new("pick", "Pick", null, "K", cursor.Id), "Signal@east",
                UnitActionTarget.Entity, () => new PickTwice(() => closed++));
            r.AddCursor(cursor);
            r.AddTargetSelector("wait", static c => c.Hit.Point is { } p
                ? new(new WorldPosition(p.X / 1024 * 1024 + 512, p.Y))
                : TargetChoice.Reject("Outside"));
        });
        var baseline = ActionMatch(ActionGame());
        var match = game.Bind(SignalMap(game, false), baseline.Recipe).Require();
        using var world = match.CreateWorld();
        using var other = baseline.CreateWorld();
        NavigationChecks.Check(world.Report() == other.Report(), "Input modes changed the world hash.");
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var frame = frames.AcquireLatest(1)!;
        var id = frame.Poses[0].Id;
        var recipients = new EntitySet([id]);
        UnitActionButton Card(string action) => match.Actions.ForType(frame.Poses[0].UnitType).Single(c => c.Binding.Id == action);
        using var input = new ActionInput(match);
        NavigationChecks.Check(input.Begin(1, Card("charge"), recipients, true) is { Queued: false, Action: "charge" }
            && !input.Active, "Instant button entered targeting.");
        var point = Card("wait");
        input.Begin(1, point, recipients);
        NavigationChecks.Check(input.Preview(frame, 1, new(new WorldPosition(-1, 0))) is { Valid: false, Hint: "Outside" }
            && input.Preview(frame, 1, new(new WorldPosition(100, 100))).Point?.X == 512 &&
            input.Confirm(frame, 1, new(new WorldPosition(12288, 100))) == null && input.Active,
            "Out-of-bounds hit reached the selector or cancelled the action.");
        NavigationChecks.Check(input.Confirm(frame, 1, new(new WorldPosition(1100, 100)), shift: true)
            is { Action: "wait", Position.X: 1536, Queued: true } && !input.Active, "Confirmation reused hover or lost Shift.");
        input.Begin(1, point, recipients, true);
        NavigationChecks.Check(input.Confirm(frame, 1, new(new WorldPosition(1, 1))) is { Queued: true },
            "Queue modifier was lost between hotkey and click.");

        var tool = Card("pick");
        var hit = new TargetHit(Entity: id);
        input.Begin(1, tool, recipients);
        NavigationChecks.Check(tool.IsLocal && input.Cursor == cursor && input.Confirm(frame, 1, hit) == null &&
            input.Active && input.Refresh(frame, 1, [id, new(2)]) && !input.Refresh(frame, 1, []) &&
            closed == 1 && !input.Cancel(), "Selection change did not release a partially completed tool exactly once.");
        input.Begin(1, tool, recipients);
        NavigationChecks.Check(input.Confirm(frame, 1, hit) == null && input.Confirm(frame, 1, hit)
            is { Kind: CommandKind.Follow, TargetEntity: var target } && target == id && closed == 2,
            "Local mode state leaked between activations or did not produce the built-in order.");
        input.Begin(1, tool, recipients);
        input.Begin(1, point, recipients);
        NavigationChecks.Check(closed == 3 && !input.Refresh(frame, 2, [id]), "Replacement or side switch retained mode.");

        input.Begin(1, point, recipients);
        NavigationChecks.Check(input.Refresh(frame, 1, [id]), "Ready order refused.");
        world.Step([Custom(1, 1, "wait", 3000), Custom(1, 2, "wait", 4000, queued: true)]);
        for (int i = 2; i <= 8; i++) world.Step();
        frames.TryPublish(world);
        using var later = frames.AcquireLatest(1)!;
        NavigationChecks.Check(input.Confirm(later, 1, new(new WorldPosition(1, 1))) == null && !input.Active,
            "A stale ready bit survived until confirmation.");
    }

    private static void InputRegistration()
    {
        GameRegistration? saved = null;
        ActionGame(extra: r => saved = r);
        NavigationChecks.Reject<InvalidOperationException>(() => saved!.AddCursor(new TestCursor("late")));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddActionButton(new("copy", "Copy", null, "", "missing"))));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            { r.AddCursor(new TestCursor("a")); r.AddCursor(new TestCursor("a")); }));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddTargetSelector("charge", static c => c.DefaultTarget)));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddTargetSelector("missing", static c => c.DefaultTarget)));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddInputMode(new("pick", "Pick", null, "", ""), "Missing", UnitActionTarget.Entity, () => new PickTwice(() => { }))));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
        {
            r.AddTargetSelector("wait", static c => c.DefaultTarget);
            r.AddInputMode("wait", () => new PickTwice(() => { }));
        }));
    }
}
