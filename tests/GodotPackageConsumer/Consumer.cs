using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Godot;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Godot.Rendering;

internal static class Consumer
{
    internal static void Register(GameRegistration game)
    {
        var signal = new SimulationEvent<int>("demo.signal");
        game.AddEvent(signal);
        game.AddHotkey("demo.stop", new("S", InputModifiers.Ctrl), static context =>
            context.Selection.IsEmpty ? null : new UnitAction(UnitActionKind.Stop, new(context.Selection.ToArray())));
        game.AddContextOrder("demo.move", static context => context.Hit.Point is { } point
            ? new UnitAction(UnitActionKind.Move, new(context.Selection.ToArray()), point) : null, cursor: "demo.cursor");
        game.AddCursor("demo.cursor", static (canvas, choice) =>
            canvas.DrawCircle(Vector2.Zero, 6, choice.Valid ? Colors.Green : Colors.Red));
        game.AddWidget("demo.clock", () => new Label(), (label, view) => label.Text = view.Frame.Tick.ToString());
        game.AddEffect("demo.signal", signal, () => new Label3D(),
            (label, effect) => label.Text = effect.Value.ToString(), duration: 1);
        game.AddEffect("demo.spawn", WorldEventKind.Spawned, () => new Node2D(),
            (node, _, progress) => node.Scale = Vector2.One * progress, duration: 0.5);
    }

    internal static readonly Type[] Components =
    [
        typeof(GodotContent), typeof(GodotActionInput), typeof(PlanarCamera),
#if Full || Maps
        typeof(OpenWarfareRTS.Godot.Authoring.OpenRtsMap),
#endif
#if Full || Controls
        typeof(RtsOverlay),
#endif
#if Full || Rendering
        typeof(TerrainSurface),
#endif
#if Full || Audio
        typeof(OpenWarfareRTS.Godot.Audio.CombatAudio),
#endif
#if Full
        typeof(OpenWarfareRTS.Godot.Authoring.OpenRtsWater),
        typeof(OpenWarfareRTS.Samples.RiggerVerification),
#endif
    ];
}
