namespace OpenWarfareRTS.Core.Navigation;

internal sealed partial class GroundMovement
{
    internal static bool TryWithdrawal(WorldPosition origin, WorldPosition aim, WorldPosition center, BodyShape body,
        int width, int depth, Func<WorldPosition, int, WorldPosition> groundPosition,
        Predicate<WorldPosition> belowMinimum, Predicate<WorldPosition> tryTarget)
    {
        long dx = origin.X - (long)aim.X, dy = origin.Y - (long)aim.Y;
        if (dx == 0 && dy == 0)
        {
            dx = origin.X - (long)center.X;
            dy = origin.Y - (long)center.Y;
            if (dx == 0 && dy == 0) dx = 1;
        }

        // Probe the outward ray first, then both sides and finally across the target.
        ReadOnlySpan<(long X, long Y)> rays =
        [(dx, dy), (dx - dy, dy + dx), (dx + dy, dy - dx), (-dy, dx), (dy, -dx),
            (-dx - dy, dx - dy), (dy - dx, -dy - dx), (-dx, -dy)];
        foreach (var (x, y) in rays)
        {
            long length = (long)IntegerMath.SquareRoot((ulong)(x * x + y * y));
            int low = 0, high = 2 * Math.Max(width, depth);
            if (belowMinimum(At(high))) continue;
            while (high - low > 1)
            {
                int middle = low + (high - low) / 2;
                if (belowMinimum(At(middle))) low = middle;
                else high = middle;
            }
            for (int offset = 0; offset <= WorldPosition.UnitsPerCell; offset += WorldPosition.UnitsPerCell / 2)
            {
                var point = At(high + offset);
                if (tryTarget(point)) return true;
            }

            WorldPosition At(int distance) => groundPosition(new(
                (int)Math.Clamp(origin.X + x * distance / length, body.HalfWidth, width - body.HalfWidth),
                (int)Math.Clamp(origin.Y + y * distance / length, body.HalfHeight, depth - body.HalfHeight)), origin.Elevation);
        }
        return false;
    }
}
