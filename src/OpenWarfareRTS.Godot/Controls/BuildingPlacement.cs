using System;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

internal static class BuildingPlacement
{
    // Drag points toward the exit side, which starts on the south edge.
    internal static int DragTurns(int original, float pixels, float x, float y) =>
        pixels < 8 ? original : Math.Abs(x) > Math.Abs(y) ? (x > 0 ? 3 : 1) : (y > 0 ? 0 : 2);

    internal static WorldPosition Snap(WorldPosition point, FootprintDefinition footprint, int step) =>
        new(SnapAxis(point.X, footprint.HalfWidth, step), SnapAxis(point.Y, footprint.HalfHeight, step), point.Elevation);

    private static int SnapAxis(int value, int halfSize, int step) =>
        (int)Math.Round((value - halfSize) / (double)step, MidpointRounding.AwayFromZero) * step + halfSize;

    internal static bool Contains(FootprintDefinition footprint, WorldPosition center, WorldPosition point)
    {
        foreach (var cell in footprint.Cells)
        {
            var box = footprint.Bounds(cell, center);
            if (point.X >= box.MinX && point.X < box.MaxX && point.Y >= box.MinY && point.Y < box.MaxY)
                return true;
        }
        return false;
    }

    internal static bool OverlapsStationary(FootprintDefinition footprint, WorldPosition point, UnitDefinition type, EntityPose pose) =>
        !type.Movable && type.WithRotation(pose.QuarterTurns).Footprint is { } existing &&
        footprint.Overlaps(point, existing, pose.Current);
}
