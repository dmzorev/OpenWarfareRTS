using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot;

/// <summary>Convert XZ anchors in map-local cells. The compiled grid supplies elevation.</summary>
public static class GodotMap
{
    public static WorldPosition Position(Vector3 local, int cellSize = WorldPosition.UnitsPerCell) =>
        new(Mathf.RoundToInt(local.X * cellSize), Mathf.RoundToInt(local.Z * cellSize));

    public static float SurfaceHeight(NavigationGrid grid, Vector2 cell)
    {
        if (!grid.HasSurface || cell.X < 0 || cell.Y < 0 || cell.X >= grid.Width || cell.Y >= grid.Height) return 0;
        int index = (int)cell.Y * grid.Width + (int)cell.X;
        return grid.SurfaceElevationAt(index, Mathf.RoundToInt(cell.X * grid.CellSize),
            Mathf.RoundToInt(cell.Y * grid.CellSize)) / (float)grid.CellSize;
    }

    public static MatchInputs WithOpponent(this MatchInputs inputs, string? startId, Node3D? rally)
    {
        if (string.IsNullOrWhiteSpace(startId) || rally is null)
            throw new ArgumentException("Set OpponentStart and OpponentRally in the map scene to play against the skirmish AI.");
        return inputs.WithDefaultBotProfile().WithRally(startId, Position(rally.GlobalPosition));
    }
}
