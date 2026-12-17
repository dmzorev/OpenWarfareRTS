using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    private static void ContextOrders()
    {
        var cursor = new TestCursor("relay");
        var calls = new List<string>();
        var game = ActionGame(label: null, extra: r =>
        {
            r.AddContextOrder("z", _ => throw new InvalidOperationException("Fallback ran after a match."));
            r.AddContextOrder("a", c =>
            {
                calls.Add("a");
                return new(UnitActionKind.Move, new(c.Selection.ToArray()), c.Hit.Point!.Value, Queued: c.Shift);
            }, cursor: cursor.Id, hint: "Move");
            r.AddContextOrder("first", c =>
            {
                calls.Add("first");
                if (c.Modifiers != InputModifiers.Ctrl) return null;
                return new(UnitActionKind.Custom, new(c.Selection.ToArray()), Action: "charge");
            }, priority: 10);
            r.AddCursor(cursor);
            r.AddHotkey("invalid-shape", new("L"), c =>
                new(UnitActionKind.Custom, new(c.Selection.ToArray()), new(100, 100), Action: "charge"));
            r.AddHotkey("invalid-queue", new("M"), c =>
                new(UnitActionKind.Custom, new(c.Selection.ToArray()), Queued: true, Action: "charge"));
            r.AddHotkey("quick.named", c =>
                new(UnitActionKind.Custom, new(c.Selection.ToArray()), Action: "charge"));
            r.AddHotkey("quick", new("J", InputModifiers.Ctrl), c =>
                new(UnitActionKind.Custom, new(c.Selection.ToArray()), Action: "charge"));
        });
        var baseline = ActionMatch(ActionGame(label: null));
        var match = game.Bind(SignalMap(game, false), baseline.Recipe).Require();
        NavigationChecks.Check(match.Actions.HasInput && !match.Actions.HasButtons &&
            !baseline.Actions.HasInput, "A shortcut required a button or leaked to another match.");
        using var world = match.CreateWorld();
        using var replay = baseline.CreateWorld();
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var frame = frames.AcquireLatest(1)!;
        using var input = new ActionInput(match);
        var id = frame.Poses[0].Id;
        var hit = new TargetHit(new WorldPosition(2500, 1300));
        var move = input.ResolveContextOrder(frame, 1, [id], hit, InputModifiers.Shift);
        NavigationChecks.Check(move is { Id: "a", Choice.Hint: "Move", Command.Kind: CommandKind.Move, Command.Queued: true } &&
            move.Value.Cursor == cursor && move.Value.Command.Position == hit.Point && calls.SequenceEqual(["first", "a"]),
            "Wrong shortcut priority, tie break, cursor or Shift.");
        calls.Clear();
        var ctrl = input.ResolveContextOrder(frame, 1, [id], hit, InputModifiers.Ctrl);
        var key = new Hotkey("j", InputModifiers.Ctrl);
        var charge = input.ResolveHotkey(frame, 1, [id], key);
        NavigationChecks.Check(input.ResolveShortcut(frame, 1, [id], "quick.named", InputModifiers.Meta)?.Action == "charge" &&
            input.ResolveShortcut(frame, 2, [id], "quick.named", InputModifiers.None) == null &&
            input.ResolveShortcut(frame, 1, [id], "missing", InputModifiers.None) == null, "Named shortcut lost authority checks.");
        NavigationChecks.Check(calls.SequenceEqual(["first"]) && ctrl?.Command.Action == "charge" &&
            charge is { Action: "charge", Entity: var recipient } && recipient == id &&
            input.ResolveHotkey(frame, 1, [id], new("L")) == null &&
            input.ResolveHotkey(frame, 1, [id], new("M")) == null &&
            input.ResolveHotkey(frame, 1, [id], new("J")) == null &&
            input.ResolveHotkey(frame, 1, [id], new("J", InputModifiers.Ctrl | InputModifiers.Shift)) == null &&
            input.ResolveHotkey(frame, 2, [id], key) == null, "Incorrect key matching or ownership.");
        NavigationChecks.Check(input.ResolveContextOrder(frame, 1, [], hit) == null &&
            input.ResolveContextOrder(frame, 1, [id], new(new WorldPosition(-1, 0))) == null &&
            input.ResolveContextOrder(frame, 1, [id, new(999)], hit) == null && calls.Count == 1,
            "Missing target or stale selection reached a resolver.");
        var command = charge!.Value.WithStamp(1, 1, 1);
        world.Step([command]);
        replay.Step([command]);
        frames.TryPublish(world);
        using var later = frames.AcquireLatest(1)!;
        NavigationChecks.Check(world.Report() == replay.Report() && input.ResolveHotkey(later, 1, [id], key) == null &&
            input.ResolveContextOrder(later, 1, [id], hit, InputModifiers.Ctrl)?.Id == "a",
            "Shortcut changed replay or ignored current readiness.");
    }

    private static void ShortcutRegistration()
    {
        GameRegistration? saved = null;
        var local = Builder().AddModule(new Module("shortcuts", r =>
        {
            saved = r;
            r.AddHotkey("all", new("K"), static _ => null);
            r.AddContextOrder("here", static _ => null);
        })).Build(Manifest());
        var standard = Builder().Build(Manifest());
        var inputs = standard.LoadDefaultMatch();
        var recipe = standard.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41)).Require().Recipe;
        var match = local.Bind(local.LoadDefaultMatch(), recipe).Require();
        NavigationChecks.Check(match.Recipe.Version == 1 && match.Actions.HasInput && !match.Actions.HasButtons,
            "An input-only module required simulation commands or upgraded a v1 recipe.");
        NavigationChecks.Reject<InvalidOperationException>(() => saved!.AddContextOrder("late", _ => null));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddContextOrder("missing", _ => null, cursor: "unknown")));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddHotkey("bad", default, _ => null)));
        NavigationChecks.Reject<ArgumentException>(() => new Hotkey("Ctrl+J"));
        NavigationChecks.Reject<ArgumentException>(() => new Hotkey("K", (InputModifiers)16));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddHotkey("conflict", new("w", InputModifiers.Shift), _ => null)));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
        {
            r.AddHotkey("one", new("K"), _ => null);
            r.AddHotkey("two", new("k"), _ => null);
        }));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
        {
            r.AddContextOrder("a", _ => null);
            r.AddHotkey("a", new("K"), _ => null);
        }));
    }

    private static void ContextScale()
    {
        const int count = 10_000;
        var ids = new EntityId[count];
        EntitySet? recipients = null;
        var game = ActionGame(extra: r => r.AddContextOrder("group", c =>
            new UnitAction(UnitActionKind.Move, recipients!, c.Hit.Point!.Value)));
        var layer = new MapLayer(["grass"], new int[count]);
        var inputs = game.FromCompiled(MapCompiler.Compile(new("group", false, 100, 100,
            layer, layer, [new("blue"), new("red")], [new("first", "courier", new(512, 512), "blue")]), game.Catalog));
        var match = game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41)).Require();
        using var world = match.CreateWorld();
        var first = NavigationChecks.Poses(world).Single();
        ids[0] = first.Id;
        for (int i = 1; i < count; i++)
            ids[i] = world.AddInitialUnit(first.UnitType, new(512 + i % 100 * 1024, 512 + i / 100 * 1024), 1);
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var frame = frames.AcquireLatest(1)!;
        using var input = new ActionInput(match);
        var hit = new TargetHit(new WorldPosition(2048, 2048), ids[^1]);
        foreach (int size in new[] { 1, count })
        {
            recipients = new(ids.Take(size));
            for (int i = 0; i < 10; i++) input.ResolveContextOrder(frame, 1, recipients.Ids, hit);
            long emptyStart = System.Diagnostics.Stopwatch.GetTimestamp();
            long emptyBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                NavigationChecks.Check(input.ResolveContextOrder(frame, 1, recipients.Ids, default) == null, "Empty click issued a command.");
            long emptyBytes = GC.GetAllocatedBytesForCurrentThread() - emptyBefore;
            double emptyMs = System.Diagnostics.Stopwatch.GetElapsedTime(emptyStart).TotalMilliseconds;
            Console.WriteLine($"OPENRTS_CONTEXT_EMPTY: selected={size} calls=100 ms={emptyMs:F3} allocated={emptyBytes}");
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                NavigationChecks.Check(input.ResolveContextOrder(frame, 1, recipients.Ids, hit)?.Command.Recipients == recipients,
                    "Group order lost recipients.");
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Console.WriteLine($"OPENRTS_CONTEXT_SAMPLE: selected={size} calls=100 ms={ms:F3} allocated={bytes}");
        }
    }
}
