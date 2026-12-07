using OpenWarfareRTS.Core.Navigation.Air;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private readonly record struct DriveStep(WorldPosition Position, FacingDirection Facing, int Speed);

    private static DriveStep AdvanceDrive(DriveSettings drive, WorldPosition from, WorldPosition target,
        FacingDirection facing, int previousSpeed, int terrainSpeed, bool finalApproach, int backoff = 0)
    {
        long dx = (long)target.X - from.X, dy = (long)target.Y - from.Y;
        long squared = dx * dx + dy * dy;
        if (squared == 0 || terrainSpeed == 0) return new(from, facing, 0);

        long distance = (long)IntegerMath.SquareRoot((ulong)squared);
        if (distance * distance < squared) distance++;
        // shortcut: settle the final few world units if quantized steering would orbit the point.
        if (finalApproach && backoff == 0 && distance <= Math.Min(8, drive.Braking) && Math.Abs(previousSpeed) <= drive.Braking)
            return new(target, facing, 0);
        int heading = DriveHeading(facing);
        int desired = FlightMath.Heading(dx, dy);
        int forwardError = HeadingError(heading, desired);
        int reverseError = HeadingError(heading + 512, desired);
        bool reverse = backoff > 0 || finalApproach && drive.ReverseSpeed > 0 && distance <= drive.ReverseApproachDistance &&
            Math.Abs(forwardError) >= (previousSpeed < 0 ? 240 : 320) &&
            (previousSpeed < 0 || drive.PivotTurnRate > 0 || OutsideTurnCircle(drive, distance, reverseError));
        bool changingDirection = previousSpeed != 0 && (previousSpeed < 0) != reverse;
        bool backing = changingDirection ? previousSpeed < 0 : reverse;
        // Back out while bringing the nose toward the next forward leg.
        int error = backing && backoff == 0 ? reverseError : forwardError;
        int pivotThreshold = previousSpeed == 0 ? 1 : 48;
        bool align = drive.PivotTurnRate > 0 && !changingDirection && backoff == 0 && Math.Abs(error) > 1 &&
            (Math.Abs(error) > pivotThreshold || !OutsideTurnCircle(drive, distance, error));
        int limit = Math.Max(1, (backing ? drive.ReverseSpeed : drive.ForwardSpeed) * terrainSpeed / 1024);
        int wanted = changingDirection || align ? 0 : limit;
        if (wanted > 0 && (Math.Abs(error) <= 64 || backoff > 0))
        {
            long braking = drive.Braking;
            // Reserve room for the next step as well as the subsequent braking distance.
            long remaining = backoff > 0 ? Math.Min(distance, backoff) : distance;
            int approach = (int)IntegerMath.SquareRoot((ulong)(braking * braking + 2 * braking * remaining)) - drive.Braking;
            wanted = Math.Min(wanted, Math.Max(1, approach));
        }
        int speed = Math.Abs(previousSpeed);
        speed = speed > wanted ? Math.Max(wanted, speed - drive.Braking) : Math.Min(wanted, speed + drive.Acceleration);
        if (backoff > 0) speed = Math.Min(speed, backoff);
        if (speed == 0)
        {
            if (align && previousSpeed == 0)
                facing = FlightMath.Direction(heading + Math.Clamp(error, -drive.PivotTurnRate, drive.PivotTurnRate));
            return new(from, facing, 0);
        }
        if (drive.PivotTurnRate > 0 && !changingDirection && backoff == 0 && Math.Abs(error) <= 1)
        {
            // Once aligned, follow the route segment without rounding the direction through the heading table again.
            var next = MovementMath.StepTowards(from, target, speed);
            return new(next, facing, next == target ? 0 : backing ? -speed : speed);
        }

        if (!changingDirection && !align && backoff == 0 && distance <= speed &&
            (Math.Abs(error) <= 1 || Math.Abs(2 * error) <= TurnBudget(drive, (int)distance)))
        {
            var arrivalFacing = Math.Abs(error) <= 1 ? facing : FlightMath.Direction(heading + 2 * error);
            return new(target, arrivalFacing, 0);
        }

        int turn = 0;
        // A target inside the turning circle would otherwise keep the vehicle circling it.
        if (!changingDirection && !align && OutsideTurnCircle(drive, distance, error))
        {
            int budget = TurnBudget(drive, speed);
            long requested = Math.Abs(error) >= 256 ? budget : (2L * Math.Abs(error) * speed + distance / 2) / distance;
            turn = Math.Sign(error) * (int)Math.Min(budget, requested);
        }

        var step = DriveChord(from, facing, heading, turn, backing ? -speed : speed);
        return step.Position == target ? step with { Speed = 0 } : step;
    }

    private static DriveStep DriveChord(WorldPosition from, FacingDirection facing, int heading, int turn, int signedSpeed)
    {
        // shortcut: the per-tick path is a swept chord along the midpoint heading; subdivide if steps become visibly coarse.
        var tangent = FlightMath.Direction(heading + (signedSpeed < 0 ? 512 : 0) + turn / 2);
        int speed = Math.Abs(signedSpeed);
        int x = RoundStep(tangent.X * speed), y = RoundStep(tangent.Y * speed);
        var next = new WorldPosition(checked(from.X + x), checked(from.Y + y), from.Elevation);
        return new(next, turn == 0 ? facing : FlightMath.Direction(heading + turn), signedSpeed);
    }

    private static int HeadingError(int current, int desired) => ((desired - current + 512) & 1023) - 512;

    private static bool CanBackOut(DriveSettings drive, WorldPosition from, WorldPosition waypoint, FacingDirection facing) =>
        drive.ReverseSpeed > 0 && Math.Abs(HeadingError(DriveHeading(facing),
            FlightMath.Heading((long)waypoint.X - from.X, (long)waypoint.Y - from.Y))) > 96;

    private static DriveStep? FollowDriveTangent(DriveSettings drive, WorldPosition from, WorldPosition waypoint,
        FacingDirection facing, int speed)
    {
        if (speed == 0) return null;
        int heading = DriveHeading(facing);
        int desired = FlightMath.Heading((long)waypoint.X - from.X, (long)waypoint.Y - from.Y) + (speed < 0 ? 512 : 0);
        if (Math.Abs(HeadingError(heading, desired)) > 96) return null;
        int length = Math.Min(Math.Abs(speed), Math.Min(drive.Acceleration, Math.Max(1, drive.ForwardSpeed / 4)));
        var next = MovementMath.StepTowards(from, waypoint, length);
        int travelled = (int)IntegerMath.SquareRoot((ulong)DistanceSquared(from, next));
        int turned = FlightMath.Turn(heading, desired, TurnBudget(drive, travelled));
        return new(next, turned == heading ? facing : FlightMath.Direction(turned), next == waypoint ? 0 : Math.Sign(speed) * length);
    }

    private static int DriveHeading(FacingDirection facing)
    {
        int heading = FlightMath.Heading(facing.X, facing.Y);
        if (FlightMath.Direction(heading - 1) == facing) return (heading - 1) & 1023;
        if (FlightMath.Direction(heading + 1) == facing) return (heading + 1) & 1023;
        return heading;
    }

    private static bool OutsideTurnCircle(DriveSettings drive, long distance, int error) =>
        distance * 65536 >= 2L * drive.MinTurnRadius * Math.Abs(FlightMath.Sin(error));

    private static int TurnBudget(DriveSettings drive, int distance) =>
        Math.Min(drive.TurnRate, distance * 163 / drive.MinTurnRadius);

    private static int RoundStep(int value) => (value + Math.Sign(value) * 32768) / 65536;

    private readonly ref partial struct MovementTick
    {
        private bool TryDriveTerrain(MovementProfile profile, WorldPosition from, DriveStep step, NavigationGrid grid, out WorldPosition end)
        {
            end = step.Position;
            if ((uint)end.X > (uint)(grid.Width * grid.CellSize) || (uint)end.Y > (uint)(grid.Height * grid.CellSize)) return false;
            end = GroundPosition(end, from.Elevation, grid);
            return ClearTerrain(profile, from, end, grid);
        }
    }
}
