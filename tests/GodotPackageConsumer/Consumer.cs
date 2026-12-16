using OpenWarfareRTS.Godot;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Godot.Rendering;

internal static class Consumer
{
    internal static readonly Type[] Components =
    [
        typeof(GodotContent), typeof(PlanarCamera),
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
        typeof(OpenWarfareRTS.Samples.RiggerVerification),
#endif
    ];
}
