using Godot;
using OpenWarfareRTS.Godot.Authoring;

[Tool, GlobalClass]
public partial class Sandbox3DMapRoot : OpenRtsMap
{
    [Export] public TerrainAppearance? Appearance { get; set; }
    [Export] public TerrainNature? Nature { get; set; }
    [Export] public Godot.Collections.Array<Rect2I> NatureExclusions { get; set; } = [];
    [Export] public Marker3D? OpeningFocus { get; set; }
    [Export] public bool ShowMatchSetup { get; set; }
    [Export] public Marker3D? OpponentRally { get; set; }
    [Export] public DirectionalLight3D? Sun { get; set; }
    [Export] public bool ShadowsInCompatibility { get; set; } = true;

    public override void _Ready()
    {
        base._Ready();
        if (!Engine.IsEditorHint() && !ShadowsInCompatibility && Sun is { } sun &&
            RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility")
            sun.ShadowEnabled = false;
    }
}
