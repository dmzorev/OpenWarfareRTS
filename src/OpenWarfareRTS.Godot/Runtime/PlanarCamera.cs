using Godot;

namespace OpenWarfareRTS.Godot.Controls;

public enum RtsCursor
{
    Default, Select, Inspect, Move, AdjustedMove, Attack, AttackMove, Unavailable,
    Repair, Enter, Unload, Defend, ForceFire, Rally, Patrol, Follow, Build, Harvest,
    Upgrade, Capture, Grenade, Ability, BlockedMove, AdjustedAttackMove, Place, Land, UnloadAt, AirService,
    EdgeScroll, EdgeBlocked, CameraPan
}

public static class PlanarCamera
{
    public static Vector3? GroundPoint(Camera3D camera, Vector2 pixel, float elevation = 0)
    {
        var origin = camera.ProjectRayOrigin(pixel);
        var direction = camera.ProjectRayNormal(pixel);
        if (MathF.Abs(direction.Y) < 0.0001f) return null;
        float distance = (elevation - origin.Y) / direction.Y;
        return distance < 0 ? null : origin + direction * distance;
    }

    public static void Pan(Camera3D camera, Vector3 offset, Vector2 centerPixel, Vector2 mapSize)
    {
        if (GroundPoint(camera, centerPixel) is not { } center) return;
        camera.Position += ClampPan(center, offset, mapSize);
    }

    public static Vector3 ClampPan(Vector3 center, Vector3 offset, Vector2 mapSize) => new(
        Math.Clamp(center.X + offset.X, 0, mapSize.X) - center.X, 0,
        Math.Clamp(center.Z + offset.Z, 0, mapSize.Y) - center.Z);

    public static (RtsCursor Cursor, Vector2I Direction) EdgeCursor(Vector2I edge, Vector3 center, Vector2 mapSize,
        Vector3 right, Vector3 down)
    {
        var offset = (right * edge.X + down * edge.Y).Normalized();
        var actual = ClampPan(center, offset, mapSize);
        if (actual.LengthSquared() < 0.00000001f) return (RtsCursor.EdgeBlocked, edge);
        float angle = new Vector2(right.Dot(actual), down.Dot(actual)).Angle();
        var snapped = Vector2.Right.Rotated(Mathf.Round(angle / (Mathf.Pi / 4)) * (Mathf.Pi / 4));
        return (RtsCursor.EdgeScroll, new(Mathf.RoundToInt(snapped.X), Mathf.RoundToInt(snapped.Y)));
    }

    public static Vector2I EdgeDirection(Vector2 pixel, Rect2 view)
    {
        if (!view.HasArea() || !pixel.IsFinite()) return Vector2I.Zero;
        const float edge = 12;
        var band = view.Size.Min(Vector2.One * (edge * 2)) * 0.5f;
        return new(pixel.X < view.Position.X + band.X ? -1 : pixel.X >= view.End.X - band.X ? 1 : 0,
            pixel.Y < view.Position.Y + band.Y ? -1 : pixel.Y >= view.End.Y - band.Y ? 1 : 0);
    }

    public static void ZoomAt(Camera3D camera, Vector2 pixel, float factor, float baseSize, Vector2 centerPixel, Vector2 mapSize, float elevation = 0)
    {
        var before = GroundPoint(camera, pixel, elevation);
        camera.Size = Math.Clamp(camera.Size * factor, Math.Min(4, baseSize), baseSize * 2);
        if (before is { } from && GroundPoint(camera, pixel, elevation) is { } to)
            Pan(camera, from - to, centerPixel, mapSize);
    }

    public static void Drag(Camera3D camera, Vector2 pixel, Vector2 relative, Vector2 centerPixel, Vector2 mapSize, float elevation = 0)
    {
        if (GroundPoint(camera, pixel - relative, elevation) is { } before && GroundPoint(camera, pixel, elevation) is { } after)
            Pan(camera, before - after, centerPixel, mapSize);
    }
}
