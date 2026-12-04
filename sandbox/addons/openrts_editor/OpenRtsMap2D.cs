using Godot;

namespace OpenWarfareRTS.Godot.Authoring;

[Tool, GlobalClass]
public partial class OpenRtsMap2D : Node2D
{
    [Export] public string MapId { get; set; } = "new-map";
    [Export] public bool IsSkirmish { get; set; } = true;
    [Export] public string[] FixtureSlots { get; set; } = ["blue", "red"];
    [Export] public Vector2I Size { get; set; } = new(32, 24);
    [Export] public TileMapLayer? Terrain { get; set; }
    [Export] public global::Godot.Collections.Array<TileMapLayer> VisualLayers { get; set; } = [];
    [Export(PropertyHint.Range, "-1,2147483647,1")] public int DecorationSeed { get; set; } = -1;
    [Export] public global::Godot.Collections.Dictionary<Vector2I, string> DecorationStamps { get; set; } = [];
    [Export] public global::Godot.Collections.Dictionary<Vector2I, double> DecorationScales { get; set; } = [];
    [Export] public global::Godot.Collections.Dictionary<Vector2I, int> DecorationDirections { get; set; } = [];
    [Export(PropertyHint.File, "*.yaml")] public string ContentManifest { get; set; } = "res://content/topdown/game.yaml";
    [Export(PropertyHint.SaveFile, "*.ortmap.json")] public string CompiledPath { get; set; } = "res://artifacts/maps/map-2d.ortmap.json";
}
