namespace OpenWarfareRTS.Core.Geometry;

/// <summary>Deterministic integer displacement in the world plane or in three dimensions.</summary>
public static class MovementMath
{
    public static WorldPosition StepTowards(WorldPosition position, WorldPosition target, int speed)
    {
        long dx = (long)target.X - position.X, dy = (long)target.Y - position.Y;
        ulong squared = (ulong)(dx * dx + dy * dy);
        if (squared <= (ulong)speed * (ulong)speed) return target;
        long distance = (long)IntegerMath.SquareRoot(squared);
        if ((ulong)(distance * distance) < squared) distance++;
        int stepX = (int)(dx * speed / distance), stepY = (int)(dy * speed / distance);
        if (stepX == 0 && stepY == 0)
        {
            if (Math.Abs(dx) >= Math.Abs(dy)) stepX = Math.Sign(dx); else stepY = Math.Sign(dy);
        }
        return new(checked(position.X + stepX), checked(position.Y + stepY), position.Elevation);
    }

    public static WorldPosition SpatialStep(WorldPosition a, WorldPosition b, int speed)
    {
        long dx = (long)b.X - a.X, dy = (long)b.Y - a.Y, dz = (long)b.Elevation - a.Elevation;
        long squared = dx * dx + dy * dy + dz * dz;
        if (squared <= (long)speed * speed) return b;
        long length = (long)IntegerMath.SquareRoot((ulong)squared);
        if (length * length < squared) length++;
        int x = (int)(dx * speed / length), y = (int)(dy * speed / length), z = (int)(dz * speed / length);
        if (x == 0 && y == 0 && z == 0)
        {
            if (Math.Abs(dx) >= Math.Abs(dy) && Math.Abs(dx) >= Math.Abs(dz)) x = Math.Sign(dx);
            else if (Math.Abs(dy) >= Math.Abs(dz)) y = Math.Sign(dy);
            else z = Math.Sign(dz);
        }
        return new(a.X + x, a.Y + y, a.Elevation + z);
    }

    public static long DistanceSquared(WorldPosition a, WorldPosition b)
    {
        long dx = (long)a.X - b.X, dy = (long)a.Y - b.Y;
        return dx * dx + dy * dy;
    }
}
