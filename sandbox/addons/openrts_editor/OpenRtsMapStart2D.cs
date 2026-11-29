using Godot;

namespace OpenWarfareRTS.Godot.Authoring;

[Tool, GlobalClass]
public partial class OpenRtsMapStart2D : Marker2D
{
    [Export] public string StartId { get; set; } = "";
    [Export] public bool Reverse { get; set; }
}
