using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

internal static partial class GameModuleChecks
{
    private sealed record Panel(string Id, int Order = 0) : WidgetBinding(Id, Order);
    private sealed record PulseBinding(string Id) : EffectBinding(Id);

    private static void Presentation()
    {
        GameRegistration? closed = null;
        var game = ActionGame(extra: r =>
        {
            closed = r;
            r.AddWidget(new Panel("hud.z"));
            r.AddWidget(new Panel("hud.a"));
            r.AddWidget(new Panel("hud.first", -2));
            r.AddEffect(Flash, new PulseBinding("wave.ring"));
            r.AddEffect(WorldEventKind.Spawned, new PulseBinding("spawn"));
            r.AddEffect(Flash, new PulseBinding("wave.highlight"));
            r.AddEvent(Flash);
        });
        var baseline = ActionMatch(ActionGame());
        var match = game.Bind(SignalMap(game, false), MatchRecipe.Read(baseline.Recipe.Write())).Require();
        var view = match.Presentation;
        NavigationChecks.Check(view.Widgets.Select(w => w.Id).SequenceEqual(["hud.first", "hud.a", "hud.z"]) &&
            view.Effects.Select(e => e.Binding.Id).SequenceEqual(["spawn", "wave.highlight", "wave.ring"]) &&
            view.Effects[0] is { Kind: WorldEventKind.Spawned, CustomId: null } &&
            view.Effects.Skip(1).All(e => e.Kind == WorldEventKind.Custom && e.CustomId == Flash.Id) &&
            baseline.Presentation.Widgets.Count == 0 && baseline.Presentation.Effects.Count == 0,
            "Unstable ordering, incorrect event binding or cross-game registration leak.");
        using var plain = baseline.CreateWorld();
        using var withUi = match.CreateWorld();
        plain.Step();
        withUi.Step();
        NavigationChecks.Check(plain.Report() == withUi.Report() && baseline.Recipe.Digest == match.Recipe.Digest,
            "Local presentation changed gameplay identity.");
        NavigationChecks.Reject<InvalidOperationException>(() => closed!.AddWidget(new Panel("late")));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r => r.AddWidget(new Panel("bad id"))));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
        {
            r.AddWidget(new Panel("hud"));
            r.AddWidget(new Panel("hud", 5));
        }));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
        {
            r.AddEffect(WorldEventKind.Spawned, new PulseBinding("duplicate"));
            r.AddEffect(WorldEventKind.Removed, new PulseBinding("duplicate"));
        }));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddEffect(WorldEventKind.Custom, new PulseBinding("raw"))));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
            r.AddEffect(Flash, new PulseBinding("unknown"))));
        NavigationChecks.Reject<ArgumentException>(() => ActionGame(extra: r =>
        {
            r.AddEvent(new SimulationEvent<long>(Flash.Id));
            r.AddEffect(Flash, new PulseBinding("mismatch"));
        }));
    }
}
