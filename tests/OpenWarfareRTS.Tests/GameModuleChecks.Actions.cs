using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    private sealed class Charge : IUnitTrait
    {
        public int Value;
        public void WriteState(BinaryWriter writer) => writer.Write(Value);
        public void ReadState(BinaryReader reader) => Value = reader.ReadInt32();
    }

    private static GameDefinition ActionGame(string? label = "Charge", UnitActionTarget target = UnitActionTarget.Point,
        Action<GameRegistration>? extra = null)
    {
        var signals = new Module("signals", r => r.AddUnitTrait<PulseOptions>("Signal", (_, _) => () => new Charge(), multiple: true));
        var controls = new Module("controls", r =>
        {
            if (label != null)
            {
                r.AddActionButton(new("wait", "Wait", null, "W", "", Order: 2));
                r.AddActionButton(new("charge", label, "local.svg", "J", "", Order: 1));
            }
            r.AddUnitAction<Charge>("charge", "Signal@east", UnitActionTarget.None,
                (trait, _) => { trait.Value++; return true; }, (trait, _) => trait.Value == 0);
            r.AddUnitAction<Charge>("copy", "Signal@east", UnitActionTarget.Entity,
                (trait, context) =>
                {
                    if (context.Target is not { } other || other.Owner != context.Self.Owner) return false;
                    trait.Value = 0;
                    return true;
                });
            r.AddOrder<Charge>("wait", "Signal@west", target,
                (_, actor) => actor.Order.Position.X > 0 && actor.Halt(),
                (trait, actor) =>
                {
                    actor.SetPhase(OrderPhase.Waiting);
                    if (actor.Tick - actor.StartedTick < 2) return;
                    trait.Value++;
                    actor.Complete();
                }, (trait, _) => trait.Value < 2);
            extra?.Invoke(r);
        });
        return Builder().AddModule(controls).AddModule(signals).Build(WithYaml("^empty: {}", TraitYaml));
    }

    private static PreparedMatch ActionMatch(GameDefinition game)
    {
        var inputs = SignalMap(game, false);
        return game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41) with { Authority = CommandAuthority.Players }).Require();
    }

    private static WorldCommand Custom(long tick, long sequence, string action, int x = 0, bool queued = false) =>
        SimulationSession.ToCommand(new(UnitActionKind.Custom, new([new(1)]), new(x, 0), Queued: queued, Action: action))
            .WithStamp(tick, 1, sequence);

    private static void ActionQueue()
    {
        var match = ActionMatch(ActionGame());
        using var world = match.CreateWorld();
        var cards = match.Actions.ForType(NavigationChecks.Poses(world).Single().UnitType);
        NavigationChecks.Check(cards.Select(c => c.Binding.Id).SequenceEqual(["charge", "wait"]) &&
            cards[1].IsOrder && !cards[0].IsOrder, "Custom panel is missing or not ordered.");
        world.Step([Custom(1, 1, "wait", 3000), Custom(1, 2, "wait", 4000, queued: true),
            Custom(1, 3, "wait", 5000, queued: true), Custom(1, 4, "charge")]);
        var first = NavigationChecks.Poses(world).Single();
        NavigationChecks.Check(first.Order is { Kind: UnitActionKind.Custom, Phase: OrderPhase.Waiting, QueuedCount: 2 } &&
            first.Order.Destination.X == 3000 && !cards[0].IsReady(first) && cards[1].IsReady(first),
            "Instant action interrupted active or pending orders, or wrong named trait.");
        world.Step([Custom(2, 1, "wait"), Custom(2, 2, "charge"), Custom(2, 3, "unknown")]);
        NavigationChecks.Check(NavigationChecks.Poses(world).Single().Order == first.Order &&
            world.Events.ToArray().Count(e => e.Kind == WorldEventKind.ActionUnavailable) == 2 &&
            world.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder), "Rejected action modified queue.");
        var snapshot = world.CaptureSnapshot();
        var other = ActionMatch(ActionGame(label: null));
        using var restored = SimulationWorld.RestoreSnapshot(snapshot, () => other.CreateWorld(4));
        for (int i = 3; i <= 8; i++)
        {
            world.Step();
            restored.Step();
            NavigationChecks.Check(world.Report() == restored.Report(), "Custom order did not restore or depended on UI.");
            if (i == 4) NavigationChecks.Check(NavigationChecks.Poses(world).Single().Order.Destination.X == 4000,
                "Queued point lost.");
            if (i == 7) NavigationChecks.Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.InvalidOrder),
                "Queued order skipped the activation-time readiness check.");
        }
        var end = NavigationChecks.Poses(world).Single();
        NavigationChecks.Check(!cards[1].IsReady(end) && end.Order.QueuedCount == 0, "Wrong final readiness.");
        world.Step([Custom(9, 1, "copy") with { TargetEntity = new(1) }]);
        NavigationChecks.Check(cards[0].IsReady(NavigationChecks.Poses(world).Single()), "Actor-targeted action failed.");
    }

    private static void ActionVisibility()
    {
        EntityId raw = default, redirect = default;
        var game = ActionGame(extra: r =>
        {
            r.AddActionButton(new("copy", "Copy", null, "", ""));
            r.AddContextOrder("follow", c =>
            {
                raw = c.Hit.Entity;
                return new(UnitActionKind.Follow, new(c.Selection.ToArray()), Target: redirect);
            });
            r.AddHotkey("redirect", new("U"), _ => new(UnitActionKind.Stop, new([redirect])));
            r.AddTargetSelector("copy", c =>
            {
                raw = c.Hit.Entity;
                return redirect == default ? c.DefaultTarget : new(Entity: redirect);
            });
        });
        var layer = new MapLayer(["grass"], new int[24 * 24]);
        var inputs = game.FromCompiled(MapCompiler.Compile(new("scouts", false, 24, 24, layer, layer,
            [new("blue"), new("red")],
            [new("first", "courier", new(2048, 2048), "blue"), new("near", "courier", new(4096, 2048), "red"),
             new("far", "courier", new(20480, 20480), "red")]), game.Catalog));
        var match = game.Prepare(inputs, MatchRequest.ForMap(inputs.Map, 41) with
            { Authority = CommandAuthority.Players, Fog = FogMode.Hidden }).Require();
        using var world = match.CreateWorld();
        var first = match.Placement.InitialActors.Single(a => a.Owner == 1).Actor;
        var enemy = NavigationChecks.Poses(world).Where(p => p.Presentation.Owner == 2).OrderBy(p => p.Current.X).ToArray();
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var view = frames.AcquireLatest(1)!;
        var poses = view.Poses.ToArray();
        NavigationChecks.Check(poses.Single(p => p.Id == first).ReadyActions != 0 &&
            poses.Single(p => p.Id == enemy[0].Id).ReadyActions == 0 &&
            poses.All(p => p.Id != enemy[1].Id), "Leaked action readiness or hidden actor.");
        using var input = new ActionInput(match);
        var button = match.Actions.ForType(poses[0].UnitType).Single(c => c.Binding.Id == "copy");
        using var full = frames.AcquireLatest()!;
        input.Begin(1, button, new([first]));
        NavigationChecks.Check(!input.Refresh(full, 1, [first]), "Unfiltered frame used for targeting under fog.");
        var near = new TargetHit(Entity: enemy[0].Id);
        redirect = enemy[1].Id;
        using (var red = frames.AcquireLatest(2)!)
            NavigationChecks.Check(input.ResolveHotkey(red, 2, [], new("U"))?.Entity == redirect,
                "Global hotkey could not address the other player's own unit.");
        NavigationChecks.Check(input.ResolveContextOrder(full, 1, [first], near) == null &&
            input.ResolveContextOrder(view, 1, [first], new(enemy[1].Current, redirect)) == null && raw == default &&
            input.ResolveHotkey(view, 1, [first], new("U")) == null, "Hidden hit, recipient or target accepted.");
        redirect = enemy[0].Id;
        NavigationChecks.Check(input.ResolveContextOrder(view, 1, [first], near)?.Command.TargetEntity == redirect &&
            input.ResolveHotkey(view, 1, [first], new("U")) == null, "Enemy allowed as recipient or refused as target.");
        redirect = first;
        input.Begin(1, button, new([first]));
        NavigationChecks.Check(input.ResolveContextOrder(view, 1, [first], near) == null &&
            input.ResolveHotkey(view, 1, [first], new("U")) == null && input.Active, "Shortcut stole active targeting.");
        redirect = default;
        NavigationChecks.Check(!input.Preview(view, 1, new(Entity: enemy[1].Id)).Valid && raw == default,
            "Hidden hit reached a selector.");
        redirect = enemy[1].Id;
        NavigationChecks.Check(input.Confirm(view, 1, near) == null && input.Active, "Redirect to a hidden target accepted.");
        redirect = default;
        NavigationChecks.Check(input.Confirm(view, 1, near, true) is { Action: "copy", Queued: false, TargetEntity: var picked }
            && picked == enemy[0].Id, "Visible entity was not selectable.");
        var hidden = new WorldCommand(1, 1, 1, CommandKind.Custom, first, TargetEntity: enemy[1].Id, Action: "copy");
        var mixed = SimulationSession.ToCommand(new(UnitActionKind.Custom, new([first, enemy[0].Id]), Action: "charge"));
        world.Step([hidden, mixed.WithStamp(1, 1, 2)]);
        NavigationChecks.Check(world.Events.ToArray().Count(e => e.Kind == WorldEventKind.CommandDenied) == 2,
            "Hidden target or mixed-owner action reached a handler.");
    }

    private static void ActionAuthority()
    {
        var game = ActionGame();
        var match = ActionMatch(game);
        var recipe = MatchRecipe.Read(match.Recipe.Write());
        var changed = ActionGame(target: UnitActionTarget.Entity);
        NavigationChecks.Check(changed.Bind(SignalMap(changed, false), recipe).Diagnostics.Single().Code == "rules.mismatch",
            "Changed order signature accepted.");
        var translated = ActionGame(label: "Заряд");
        var bound = translated.Bind(SignalMap(translated, false), recipe).Require();
        using var world = bound.CreateWorld();
        using var baseline = match.CreateWorld();
        world.Step([Custom(1, 1, "charge") with { Issuer = 2 }]);
        baseline.Step();
        NavigationChecks.Check(world.Report() == baseline.Report() && world.Events.ToArray().Any(e => e.Kind == WorldEventKind.CommandDenied),
            "Foreign action accepted or presentation changed the world.");
        world.Step([Custom(2, 1, "charge", 100), Custom(2, 2, "charge", queued: true), Custom(2, 3, "copy")]);
        baseline.Step();
        NavigationChecks.Check(world.Report() == baseline.Report() &&
            world.Events.ToArray().Count(e => e.Kind == WorldEventKind.ActionUnavailable) == 3, "Malformed targets accepted.");
        world.Step([Custom(3, 1, "charge")]);
        baseline.Step();
        NavigationChecks.Check(world.Report() != baseline.Report(), "Action state was not hashed.");
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r => r.AddActionButton(new("other", "Other", null, "", ""))));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddUnitAction<Charge>("charge", "Signal@west", UnitActionTarget.None, (_, _) => true)));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddUnitAction<Charge>("other", "Typo", UnitActionTarget.None, (_, _) => true)));
        NavigationChecks.Reject<ArgumentException>(() => Custom(1, 1, "invalid id"));
        var wrong = ActionMatch(ActionGame(extra: r =>
            r.AddUnitAction<Signal>("wrong", "Signal@east", UnitActionTarget.None, (_, _) => true)));
        NavigationChecks.Reject<InvalidOperationException>(() => wrong.CreateWorld());
        NavigationChecks.Reject<ArgumentException>(() => ActionMatch(ActionGame(extra: r =>
            r.AddActionButton(new("copy", "Copy", null, "j", "")))));
    }
}
