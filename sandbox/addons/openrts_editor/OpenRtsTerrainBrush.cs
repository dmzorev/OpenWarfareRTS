using Godot;

namespace OpenWarfareRTS.Godot.Authoring;

/// <summary>Row-major symbolic cells. Empty strings retain the corresponding previous layer.</summary>
[Tool, GlobalClass]
public partial class OpenRtsTerrainBrush : Resource
{
    [Export] public Vector2I Size { get; set; } = Vector2I.One;
    [Export] public string[] Terrain { get; set; } = ["grass"];
    [Export] public string[] Visual { get; set; } = ["grass"];

    /// <summary>Optional (elevation, rise east, rise south) per cell, in simulation units.</summary>
    [Export] public global::Godot.Collections.Array<Vector3I> Surface { get; set; } = new();

    public OpenRtsTerrainBrush Snapshot() => new()
    {
        Size = Size, Terrain = (string[])Terrain.Clone(), Visual = (string[])Visual.Clone(),
        Surface = Surface.Duplicate(), ResourceLocalToScene = true
    };
}
