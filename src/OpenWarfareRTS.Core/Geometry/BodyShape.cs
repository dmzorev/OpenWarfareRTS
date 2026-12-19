using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Core.Geometry;

public enum BodyKind { None, Circle, Box }

/// <summary>Ground collision shape; boxes are axis aligned, independent of cosmetic facing.</summary>
public readonly record struct BodyShape
{
    public BodyKind Kind { get; }
    public int HalfWidth { get; }
    public int HalfHeight { get; }
    // A precise cylinder has an enclosing whole-unit circle for the movement
    // index. Projectile tests use these finer dimensions in the relative frame.
    public const int Subunits = 256;
    public int RadiusSubunits { get; }
    public int HalfHeightSubunits { get; }
    public bool IsCylinder => RadiusSubunits != 0;
    public static BodyShape Default => Circle(256);
    public static BodyShape None => default;
    private BodyShape(BodyKind kind, int x, int y, int radius = 0, int height = 0)
    {
        Kind = kind; HalfWidth = x; HalfHeight = y;
        RadiusSubunits = radius; HalfHeightSubunits = height;
    }
    public static BodyShape Cylinder(int radiusSubunits, int halfHeightSubunits)
    {
        if (radiusSubunits is < 1 or > 4096 * Subunits) throw new ArgumentOutOfRangeException(nameof(radiusSubunits));
        if (halfHeightSubunits is < 1 or > 4096 * Subunits) throw new ArgumentOutOfRangeException(nameof(halfHeightSubunits));
        int bound = (radiusSubunits + Subunits - 1) / Subunits;
        return new(BodyKind.Circle, bound, bound, radiusSubunits, halfHeightSubunits);
    }
    public static BodyShape Circle(int radius)
    { if (radius is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(radius)); return new(BodyKind.Circle, radius, radius); }
    public static BodyShape Box(int halfWidth, int halfHeight)
    { if (halfWidth is < 16 or > 4096 || halfHeight is < 16 or > 4096) throw new ArgumentOutOfRangeException(nameof(halfWidth)); return new(BodyKind.Box, halfWidth, halfHeight); }
    public void WriteState(BinaryWriter writer)
    {
        // Preserve the canonical three integers for legacy bodies.
        writer.Write(IsCylinder ? -1 : (int)Kind);
        writer.Write(IsCylinder ? RadiusSubunits : HalfWidth);
        writer.Write(IsCylinder ? HalfHeightSubunits : HalfHeight);
    }
}

/// <summary>Exact ground collision predicates for circles and axis-aligned boxes.</summary>
public static class BodyGeometry
{
    /// <summary>First contact with a centred cylinder in the target's moving frame.
    /// Only the reported time is quantized. Even a graze between samples counts.</summary>
    public static int HitCylinderFraction(WorldPosition from, WorldPosition to, BodyShape body)
    {
        if (!body.IsCylinder) throw new ArgumentException("Expected a cylinder.", nameof(body));
        const int scale = BodyShape.Subunits, one = 65536, miss = one + 1;
        long dz = ((long)to.Elevation - from.Elevation) * scale;
        long z = (long)from.Elevation * scale;
        long h = body.HalfHeightSubunits, r = body.RadiusSubunits;
        // Intersect the elevation slab first, retaining rational endpoints.
        if (dz < 0) { dz = -dz; z = -z; }
        if (dz == 0 && Math.Abs(z) > h) return miss;
        long denominator = Math.Max(1, dz);
        long enter = Math.Max(0, -h - z);
        long exit = dz == 0 ? 1 : Math.Min(dz, h - z);
        if (enter > exit) return miss;

        long x = from.X, y = from.Y, dx = (long)to.X - x, dy = (long)to.Y - y;
        bool Inside(long n, long d)
        {
            Int128 px = ((Int128)x * d + (Int128)dx * n) * scale;
            Int128 py = ((Int128)y * d + (Int128)dy * n) * scale;
            Int128 limit = (Int128)r * d;
            return Int128.Abs(px) <= limit && Int128.Abs(py) <= limit &&
                px * px + py * py <= limit * limit;
        }

        int low = (int)((enter * one + denominator - 1) / denominator);
        if (Inside(enter, denominator)) return low;
        Int128 length = (Int128)dx * dx + (Int128)dy * dy;
        Int128 dot = -((Int128)x * dx + (Int128)y * dy);
        if (dot * denominator <= length * enter) return miss;
        int high;
        if (dot * denominator >= length * exit)
        {
            if (!Inside(exit, denominator)) return miss;
            high = (int)((exit * one + denominator - 1) / denominator);
        }
        else
        {
            // Closest approach lies strictly inside the slab.
            Int128 cross = Int128.Abs((Int128)x * dy - (Int128)y * dx) * scale;
            if (cross > r * (Math.Abs(dx) + Math.Abs(dy)) || cross * cross > (Int128)r * r * length) return miss;
            high = (int)((dot * one + length - 1) / length);
        }
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (Inside(mid, one)) high = mid;
            else low = mid + 1;
        }
        return low;
    }

    public static bool SweptTriangle(WorldPosition from, WorldPosition to, WorldBox bounds,
        SurfaceCorner corner, BodyShape body)
    {
        bool west = corner is SurfaceCorner.NorthWest or SurfaceCorner.SouthWest;
        bool north = corner is SurfaceCorner.NorthWest or SurfaceCorner.NorthEast;
        var a = new WorldPosition(west ? bounds.MinX : bounds.MaxX, north ? bounds.MinY : bounds.MaxY);
        var b = new WorldPosition(west ? bounds.MaxX : bounds.MinX, a.Y);
        var c = new WorldPosition(a.X, north ? bounds.MaxY : bounds.MinY);
        return Inside(from) || Inside(to) || SweptSegment(from, to, a, b, body) ||
            SweptSegment(from, to, a, c, body) || SweptSegment(from, to, b, c, body);

        bool Inside(WorldPosition p) => p.X >= bounds.MinX && p.X <= bounds.MaxX &&
            p.Y >= bounds.MinY && p.Y <= bounds.MaxY &&
            Math.Abs(p.X - a.X) + Math.Abs(p.Y - a.Y) <= bounds.MaxX - bounds.MinX;
    }

    public static bool SweptSegment(WorldPosition from, WorldPosition to, WorldPosition a, WorldPosition b, BodyShape body)
    {
        if (body.Kind == BodyKind.Circle)
        {
            int radius = body.HalfWidth;
            if (Separated(1, 0, radius, radius) || Separated(0, 1, radius, radius)) return false;
            // For disjoint segments the closest pair contains an endpoint of at least one segment.
            return Intersects(0, 0) || SegmentCircle(from, to, a, radius) || SegmentCircle(from, to, b, radius) ||
                SegmentCircle(a, b, from, radius) || SegmentCircle(a, b, to, radius);
        }
        return Intersects(body.HalfWidth, body.HalfHeight);

        bool Intersects(int halfWidth, int halfHeight) => !Separated(1, 0, halfWidth, halfHeight) &&
            !Separated(0, 1, halfWidth, halfHeight) && !Separated(a.Y - b.Y, b.X - a.X, halfWidth, halfHeight) &&
            !Separated(from.Y - to.Y, to.X - from.X, halfWidth, halfHeight);

        bool Separated(long nx, long ny, int halfWidth, int halfHeight)
        {
            long p = nx * from.X + ny * from.Y, q = nx * to.X + ny * to.Y;
            long u = nx * a.X + ny * a.Y, v = nx * b.X + ny * b.Y;
            long padding = Math.Abs(nx) * halfWidth + Math.Abs(ny) * halfHeight;
            return Math.Max(p, q) + padding < Math.Min(u, v) || Math.Max(u, v) < Math.Min(p, q) - padding;
        }
    }

    public static bool SweptBox(WorldPosition a, WorldPosition b, WorldBox box, BodyShape body)
    {
        if (body.Kind == BodyKind.Box) return SegmentGeometry.IntersectsBox(a, b, box.MinX - body.HalfWidth, box.MinY - body.HalfHeight, box.MaxX + body.HalfWidth, box.MaxY + body.HalfHeight);
        int r = body.HalfWidth;
        if (SegmentGeometry.IntersectsBox(a, b, box.MinX - r, box.MinY, box.MaxX + r, box.MaxY) ||
            SegmentGeometry.IntersectsBox(a, b, box.MinX, box.MinY - r, box.MaxX, box.MaxY + r)) return true;
        return SegmentCircle(a, b, new(box.MinX, box.MinY), r) || SegmentCircle(a, b, new(box.MaxX, box.MinY), r) ||
            SegmentCircle(a, b, new(box.MinX, box.MaxY), r) || SegmentCircle(a, b, new(box.MaxX, box.MaxY), r);
    }
    public static bool SegmentCircle(WorldPosition a, WorldPosition b, WorldPosition center, int radius, bool strict = false)
    {
        long x = (long)a.X - center.X, y = (long)a.Y - center.Y, dx = (long)b.X - a.X, dy = (long)b.Y - a.Y;
        Int128 length = (Int128)dx * dx + (Int128)dy * dy, dot = -((Int128)x * dx + (Int128)y * dy);
        long r2 = (long)radius * radius;
        if (dot <= 0 || length == 0) return strict ? (Int128)x * x + (Int128)y * y < r2 : (Int128)x * x + (Int128)y * y <= r2;
        if (dot >= length) return strict ? (Int128)(x + dx) * (x + dx) + (Int128)(y + dy) * (y + dy) < r2 : (Int128)(x + dx) * (x + dx) + (Int128)(y + dy) * (y + dy) <= r2;
        return strict ? ((Int128)x * x + (Int128)y * y - r2) * length < dot * dot : ((Int128)x * x + (Int128)y * y - r2) * length <= dot * dot;
    }
    public static bool Overlap(WorldPosition a0, WorldPosition a1, BodyShape a, WorldPosition b0, WorldPosition b1, BodyShape b)
    {
        if (a.Kind == BodyKind.None || b.Kind == BodyKind.None) return false;
        var start = new WorldPosition(a0.X - b0.X, a0.Y - b0.Y);
        var end = new WorldPosition(a1.X - b1.X, a1.Y - b1.Y);
        if (a.Kind == BodyKind.Circle && b.Kind == BodyKind.Circle) return SegmentCircle(start, end, default, a.HalfWidth + b.HalfWidth, strict: true);
        if (a.Kind == BodyKind.Box && b.Kind == BodyKind.Box)
            return SegmentGeometry.IntersectsBox(start, end, -a.HalfWidth - b.HalfWidth, -a.HalfHeight - b.HalfHeight, a.HalfWidth + b.HalfWidth, a.HalfHeight + b.HalfHeight);
        var circle = a.Kind == BodyKind.Circle ? a : b; var box = a.Kind == BodyKind.Box ? a : b;
        return SweptBox(start, end, new(-box.HalfWidth, -box.HalfHeight, box.HalfWidth, box.HalfHeight), circle);
    }
    public static WorldPosition ClosestPoint(WorldPosition center, BodyShape shape, WorldPosition from)
    {
        if (shape.Kind == BodyKind.Box) return new WorldBox(center.X - shape.HalfWidth, center.Y - shape.HalfHeight, center.X + shape.HalfWidth, center.Y + shape.HalfHeight).Closest(from);
        long x = (long)from.X - center.X, y = (long)from.Y - center.Y;
        long distance = (long)IntegerMath.SquareRoot((ulong)(x * x + y * y));
        if (distance <= shape.HalfWidth) return from;
        return new(center.X + (int)(x * shape.HalfWidth / distance), center.Y + (int)(y * shape.HalfWidth / distance), center.Elevation);
    }
    public static int HitBoxFraction(WorldPosition from, WorldPosition to, WorldBox box)
    {
        long low = 0, high = 65536;
        if (!Axis(from.X, to.X - from.X, box.MinX, box.MaxX) || !Axis(from.Y, to.Y - from.Y, box.MinY, box.MaxY)) return 65537;
        return (int)low;
        bool Axis(int value, int delta, int minimum, int maximum)
        {
            if (delta == 0) return value >= minimum && value <= maximum;
            long a = ((long)minimum - value) * 65536, b = ((long)maximum - value) * 65536;
            if (delta < 0) { (a, b) = (-b, -a); delta = -delta; }
            long entry = -Floor(-a, delta), exit = Floor(b, delta);
            low = Math.Max(low, entry); high = Math.Min(high, exit); return low <= high;
        }
        static long Floor(long value, long divisor) => value >= 0 ? value / divisor : -((-value + divisor - 1) / divisor);
    }
}
