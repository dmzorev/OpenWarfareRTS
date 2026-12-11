using Godot;

namespace OpenWarfareRTS.Godot.Authoring;

[Tool, GlobalClass]
public partial class OpenRtsTerrainData : Resource
{
    [Export] public global::Godot.Collections.Array<OpenRtsTerrainStroke> Strokes { get; set; } = new();
}
