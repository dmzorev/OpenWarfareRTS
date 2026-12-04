using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Core.Navigation;

public readonly record struct FlightMotion(bool Forward, int Speed, int MinimumSpeed, int Acceleration,
    int TurnRate, int CruiseAltitude, int VerticalSpeed, int LookaheadRadius);

public static class AirMovement
{
    private static readonly Comparison<EntityId> IdOrder = static (a, b) => a.Value.CompareTo(b.Value);

    public static FacingDirection Direction(int heading) => FlightMath.Direction(heading);
    public static int Heading(long dx, long dy) => FlightMath.Heading(dx, dy);
    public static int Turn(int current, int desired, int rate) => FlightMath.Turn(current, desired, rate);

    public static int Approach(int value, int target, int step) => value + Math.Clamp(target - value, -step, step);

    public static WorldPosition Step(WorldPosition p, WorldPosition target, bool go, WorldPosition? aim,
        FlightMotion flight, BodyShape body, int width, int depth, FacingDirection separation, ref int heading, ref int speed)
    {
        bool forward = flight.Forward;
        int desired = go ? FlightMath.Heading((long)target.X - p.X, (long)target.Y - p.Y) : forward ? (heading + flight.TurnRate) & 1023 : heading;
        if (!forward && !go && aim is { } point) desired = FlightMath.Heading(point.X - p.X, point.Y - p.Y);
        if (forward && go)
        {
            int radius = Math.Max(1, flight.Speed * 163 / flight.TurnRate);
            int turn = ((desired - heading + 512) & 1023) - 512;
            var center = FlightMath.Forward(p, heading + (turn >= 0 ? 256 : -256), radius);
            if (DistanceSquared(center, target) < (long)radius * radius) desired = heading;
        }
        if (forward)
        {
            int margin = flight.Speed * 180 / flight.TurnRate + 1024;
            var direction = FlightMath.Direction(heading);
            if (p.X < margin && direction.X < 0 || p.X > width - margin && direction.X > 0 ||
                p.Y < margin && direction.Y < 0 || p.Y > depth - margin && direction.Y > 0)
                desired = FlightMath.Heading(width / 2 - p.X, depth / 2 - p.Y);
        }
        if (forward && (separation.X != 0 || separation.Y != 0))
        {
            var direction = FlightMath.Direction(desired);
            desired = FlightMath.Heading(direction.X + separation.X * 1024, direction.Y + separation.Y * 1024);
        }
        heading = FlightMath.Turn(heading, desired, flight.TurnRate);
        int targetSpeed = forward ? flight.Speed : go ? Math.Min(flight.Speed, (int)IntegerMath.SquareRoot((ulong)DistanceSquared(p, target))) : 0;
        speed = Approach(speed, targetSpeed, flight.Acceleration);
        if (forward) speed = Math.Max(flight.MinimumSpeed, speed);
        var next = forward ? FlightMath.Forward(p, heading, speed) : go ? StepTowards(p, target, Math.Max(1, speed)) : p;
        if (!forward) next = next with { X = next.X + separation.X, Y = next.Y + separation.Y };
        next = next with { X = Math.Clamp(next.X, body.HalfWidth, width - body.HalfWidth), Y = Math.Clamp(next.Y, body.HalfHeight, depth - body.HalfHeight) };
        if (forward && (next.X == body.HalfWidth || next.X == width - body.HalfWidth || next.Y == body.HalfHeight || next.Y == depth - body.HalfHeight))
            heading = FlightMath.Heading(width / 2 - p.X, depth / 2 - p.Y);
        return next;
    }

    public static void AssignGroup(WorldPosition target, ReadOnlySpan<int> members, bool spread, int width, int depth,
        Action<int, WorldPosition> assign)
    {
        int columns = Math.Max(1, (int)IntegerMath.SquareRoot((ulong)members.Length));
        if (columns * columns < members.Length) columns++;
        for (int i = 0; i < members.Length; i++)
        {
            var point = spread && members.Length > 1 ? target with
            {
                X = Math.Clamp(target.X + (i % columns - columns / 2) * 1280, 1024, width - 1024),
                Y = Math.Clamp(target.Y + (i / columns - columns / 2) * 1280, 1024, depth - 1024)
            } : target;
            assign(members[i], point);
        }
    }

    public static bool Reached(WorldPosition from, WorldPosition to, WorldPosition target, bool forward, int speed) =>
        forward ? BodyGeometry.SegmentCircle(from, to, target, Math.Max(256, speed * 2))
            : to.X == target.X && to.Y == target.Y;

    public static WorldPosition AttackPassTarget(WorldPosition p, WorldPosition enemy, int heading, ref WorldPosition exitPoint)
    {
        if (exitPoint != default && DistanceSquared(p, exitPoint) > 512L * 512) return exitPoint;
        exitPoint = default;
        if (DistanceSquared(p, enemy) >= 1024L * 1024) return enemy;
        exitPoint = FlightMath.Forward(p, heading, 4096);
        return exitPoint;
    }

    public static WorldPosition PreciseStep(WorldPosition p, WorldPosition target, int speed, int vertical, bool synchronize)
    {
        speed = Math.Max(1, speed);
        if (synchronize)
        {
            int distance = (int)IntegerMath.SquareRoot((ulong)DistanceSquared(p, target));
            int height = Math.Abs(p.Elevation - target.Elevation);
            int ticks = Math.Max(1, Math.Max((distance + speed - 1) / speed, (height + vertical - 1) / vertical));
            speed = Math.Max(1, distance / ticks);
            vertical = Math.Max(1, (height + ticks - 1) / ticks);
        }
        return StepTowards(p, target, speed) with { Elevation = Approach(p.Elevation, target.Elevation, vertical) };
    }

    public static WorldPosition RunwayEntry(WorldPosition start, WorldPosition end, BodyShape body, FlightMotion flight, int width, int depth)
    {
        long dx = (long)end.X - start.X, dy = (long)end.Y - start.Y;
        long length = (long)IntegerMath.SquareRoot((ulong)(dx * dx + dy * dy));
        long distance = Math.Max(3072, ((flight.CruiseAltitude + flight.VerticalSpeed - 1) / flight.VerticalSpeed) * flight.Speed);
        // Shorten along the runway axis so the approach stays reachable even at the map edge.
        if (dx > 0) distance = Math.Min(distance, (start.X - body.HalfWidth) * length / dx);
        if (dx < 0) distance = Math.Min(distance, (width - body.HalfWidth - start.X) * length / -dx);
        if (dy > 0) distance = Math.Min(distance, (start.Y - body.HalfHeight) * length / dy);
        if (dy < 0) distance = Math.Min(distance, (depth - body.HalfHeight - start.Y) * length / -dy);
        distance = Math.Max(0, distance);
        return new(start.X - (int)(dx * distance / length), start.Y - (int)(dy * distance / length), start.Elevation);
    }

    public static FacingDirection Separation(MotionIndex index, WorldPosition position, EntityId id, List<EntityId> candidates)
    {
        index.QueryLimited(position, 1024, 64, candidates);
        candidates.Sort(IdOrder);
        long x = 0, y = 0; int checkedNeighbours = 0;
        foreach (var otherId in candidates)
        {
            if (otherId == id) continue;
            var p = index.Start(otherId);
            if (Math.Abs((long)p.Elevation - position.Elevation) > 512) continue;
            long dx = (long)position.X - p.X, dy = (long)position.Y - p.Y;
            long squared = dx * dx + dy * dy;
            if (squared >= 1024L * 1024) continue;
            if (squared == 0)
            {
                uint seed = unchecked(Math.Min(id.Value, otherId.Value) * 2654435761u ^ Math.Max(id.Value, otherId.Value));
                var d = FlightMath.Direction((int)(seed & 1023)); int sign = id.Value < otherId.Value ? 1 : -1;
                x += sign * d.X / 1024; y += sign * d.Y / 1024;
            }
            else { x += dx * 8192 / squared; y += dy * 8192 / squared; }
            // shortcut: soft avoidance uses at most 64 canonical broad candidates and 24 close neighbours; exact queries are uncapped.
            if (++checkedNeighbours == 24) break;
        }
        return new((int)Math.Clamp(x, -24, 24), (int)Math.Clamp(y, -24, 24));
    }
}
