namespace OpenWarfareRTS.Core.Geometry;

/// <summary>Shared integer segment/box predicates for terrain and body collision.</summary>
public static class SegmentGeometry
{
    public static bool IntersectsBox(WorldPosition a, WorldPosition b, int minX, int minY, int maxX, int maxY)
    {
        if (Math.Max(a.X, b.X) < minX || Math.Min(a.X, b.X) > maxX ||
            Math.Max(a.Y, b.Y) < minY || Math.Min(a.Y, b.Y) > maxY) return false;
        if (Inside(a) || Inside(b)) return true;
        return Crosses(new(minX, minY), new(maxX, minY)) || Crosses(new(maxX, minY), new(maxX, maxY)) ||
            Crosses(new(maxX, maxY), new(minX, maxY)) || Crosses(new(minX, maxY), new(minX, minY));
        bool Inside(WorldPosition p) => p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY;
        bool Crosses(WorldPosition c, WorldPosition d)
        {
            long abC = Cross(a, b, c), abD = Cross(a, b, d), cdA = Cross(c, d, a), cdB = Cross(c, d, b);
            return Math.Sign(abC) * Math.Sign(abD) <= 0 && Math.Sign(cdA) * Math.Sign(cdB) <= 0;
        }
    }

    private static long Cross(WorldPosition a, WorldPosition b, WorldPosition c)
        => ((long)b.X - a.X) * ((long)c.Y - a.Y) - ((long)b.Y - a.Y) * ((long)c.X - a.X);
}
