namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Physical adapter for the current full-cell terrain, not a route cost or occupancy map.</summary>
public static class TerrainGeometry
{
    public static bool Clear(NavigationGrid grid, WorldPosition from, WorldPosition to, int radius, Locomotor? locomotor = null) =>
        Clear(grid, from, to, radius == 0 ? BodyShape.None : BodyShape.Circle(radius), locomotor);
    public static bool Clear(NavigationGrid grid, WorldPosition from, WorldPosition to, BodyShape body, Locomotor? locomotor = null)
    {
        int width = grid.Width * grid.CellSize, height = grid.Height * grid.CellSize;
        int minX = Math.Min(from.X, to.X), minY = Math.Min(from.Y, to.Y);
        int maxX = Math.Max(from.X, to.X), maxY = Math.Max(from.Y, to.Y);
        if (minX < body.HalfWidth || minY < body.HalfHeight ||
            maxX > width - body.HalfWidth || maxY > height - body.HalfHeight) return false;
        int size = grid.CellSize;
        int reachX = (body.HalfWidth + size - 1) / size;
        int reachY = (body.HalfHeight + size - 1) / size;
        int x = Math.Min(from.X / size, grid.Width - 1), y = Math.Min(from.Y / size, grid.Height - 1);
        int endX = Math.Min(to.X / size, grid.Width - 1), endY = Math.Min(to.Y / size, grid.Height - 1);
        long dx = (long)to.X - from.X, dy = (long)to.Y - from.Y;
        int sx = Math.Sign(dx), sy = Math.Sign(dy);
        long ax = Math.Abs(dx), ay = Math.Abs(dy);
        long tx = sx > 0 ? (long)(x + 1) * size - from.X : from.X - (long)x * size;
        long ty = sy > 0 ? (long)(y + 1) * size - from.Y : from.Y - (long)y * size;
        while (true)
        {
            for (int cy = Math.Max(0, y - reachY); cy <= Math.Min(grid.Height - 1, y + reachY); cy++)
                for (int cx = Math.Max(0, x - reachX); cx <= Math.Min(grid.Width - 1, x + reachX); cx++)
                {
                    int cell = cy * grid.Width + cx;
                    var bounds = new WorldBox(cx * size, cy * size, (cx + 1) * size, (cy + 1) * size);
                    if (grid.IsBlocked(cell) && BodyGeometry.SweptBox(from, to, bounds, body)) return false;
                    if (locomotor is not null && TouchesRestrictedTerrain(grid, cell, bounds, from, to, body, locomotor, stopping: false))
                        return false;
                    foreach (int obstacle in grid.ObstaclesAt(cell)) if (BodyGeometry.SweptBox(from, to, grid.Obstacle(obstacle), body)) return false;
                }
            if (x == endX && y == endY) return true;
            if (x != endX && (y == endY || tx * ay <= ty * ax)) { x += sx; tx += size; }
            else { y += sy; ty += size; }
        }
    }

    public static bool CanStop(NavigationGrid grid, WorldPosition point, BodyShape body, Locomotor profile)
    {
        if (!Clear(grid, point, point, body, profile)) return false;
        int size = grid.CellSize;
        int tangent = grid.HasSplitTerrain ? 1 : 0;
        for (int y = Math.Max(0, (point.Y - body.HalfHeight - tangent) / size); y <= Math.Min(grid.Height - 1, (point.Y + body.HalfHeight) / size); y++)
            for (int x = Math.Max(0, (point.X - body.HalfWidth - tangent) / size); x <= Math.Min(grid.Width - 1, (point.X + body.HalfWidth) / size); x++)
                if (TouchesRestrictedTerrain(grid, y * grid.Width + x, new(x * size, y * size, (x + 1) * size, (y + 1) * size),
                    point, point, body, profile, stopping: true)) return false;
        return true;
    }

    private static bool TouchesRestrictedTerrain(NavigationGrid grid, int cell, WorldBox bounds, WorldPosition from,
        WorldPosition to, BodyShape body, Locomotor profile, bool stopping)
    {
        var lower = profile.At(grid, cell);
        bool lowerAllowed = stopping ? lower.CanStop : lower.Traverse;
        if (!grid.HasSplitTerrain || grid.SurfaceCutAt(cell) is not { UpperTerrain: not null } cut)
            return !lowerAllowed && BodyGeometry.SweptBox(from, to, bounds, body);
        var upper = profile.At(grid, cell, upper: true);
        bool upperAllowed = stopping ? upper.CanStop : upper.Traverse;
        if (lowerAllowed == upperAllowed) return !lowerAllowed && BodyGeometry.SweptBox(from, to, bounds, body);
        if (!BodyGeometry.SweptBox(from, to, bounds, body)) return false;
        // The two right angles lie at opposite corners.
        var forbidden = !upperAllowed ? cut.UpperCorner : (SurfaceCorner)(((int)cut.UpperCorner + 1) % 4 + 1);
        return BodyGeometry.SweptTriangle(from, to, bounds, forbidden, body);
    }
}
