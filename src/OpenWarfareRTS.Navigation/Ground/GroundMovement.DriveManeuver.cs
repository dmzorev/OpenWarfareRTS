using OpenWarfareRTS.Core.Navigation.Air;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core.Navigation;

public sealed partial class GroundMovement
{
    private const int DriveManeuverSearchesPerTick = 2;
    private const int DriveManeuverPreviewTicks = 96;
    private const int StartTurnPreviewsPerTick = 8;
    private const int StartTurnPreviewTicks = 32;

    private static DriveStep StartTurnStep(DriveSettings drive, WorldPosition from, FacingDirection facing,
        int previousSpeed, int terrainSpeed, DriveLeg arc)
    {
        if (terrainSpeed == 0) return new(from, facing, 0);
        int limit = Math.Max(1, drive.ForwardSpeed * terrainSpeed / 1024);
        int speed = Math.Min(arc.Distance, Math.Min(limit, previousSpeed + drive.Acceleration));
        int turn = Math.Min(drive.TurnRate, speed * 163 / drive.StartTurnRadius);
        return DriveChord(from, facing, DriveHeading(facing), arc.Turn * turn, speed);
    }

    private static bool DriveExitBehind(WorldPosition position, WorldPosition exit, FacingDirection facing) =>
        (long)facing.X * (exit.X - position.X) + (long)facing.Y * (exit.Y - position.Y) <= 0;

    private static DriveStep AdvanceDriveLeg(DriveSettings drive, WorldPosition from, FacingDirection facing,
        int previousSpeed, int terrainSpeed, DriveLeg leg)
    {
        if (terrainSpeed == 0) return new(from, facing, 0);
        int remaining = Math.Abs(leg.Distance);
        int limit = Math.Max(1, Math.Min(64, leg.Distance < 0 ? drive.ReverseSpeed : drive.ForwardSpeed) * terrainSpeed / 1024);
        long brake = drive.Braking;
        int approach = (int)IntegerMath.SquareRoot((ulong)(brake * brake + 2 * brake * remaining)) - drive.Braking;
        int wanted = Math.Min(limit, Math.Max(1, approach));
        int speed = Math.Abs(previousSpeed);
        speed = speed > wanted ? Math.Max(wanted, speed - drive.Braking) : Math.Min(wanted, speed + drive.Acceleration);
        speed = Math.Min(speed, remaining);
        return DriveChord(from, facing, DriveHeading(facing), leg.Turn * TurnBudget(drive, speed), Math.Sign(leg.Distance) * speed);
    }

    private readonly ref partial struct MovementTick
    {
        // One forward arc toward a newly selected waypoint. Reuse the saved leg so the preview and execution
        // choose the same side even as the bearing crosses the half-turn boundary.
        private DriveLeg PreviewStartTurn(MovementProfile profile, DriveSettings drive, NavigationGrid grid,
            MotionIndex.BodyToken body, WorldPosition from, WorldPosition waypoint, FacingDirection facing,
            int speed, ref int remainingSteps)
        {
            int diameter = 2 * drive.StartTurnRadius;
            long distance = DistanceSquared(from, waypoint);
            if (distance <= (long)diameter * diameter) return default;
            int error = HeadingError(DriveHeading(facing),
                FlightMath.Heading((long)waypoint.X - from.X, (long)waypoint.Y - from.Y));
            if (Math.Abs(error) >= 320 && distance <= (long)drive.ReverseApproachDistance * drive.ReverseApproachDistance)
                return default;

            // Leave room for neighbours to move. An empty buffer rejects the first occupied slot.
            var area = new WorldBox(from.X - diameter, from.Y - diameter, from.X + diameter, from.Y + diameter);
            if (_motion.CopyCollisionWindow(body, area, []) != 0) return default;
            int side = Math.Sign(error), length = 0;
            int maxLength = drive.ArcOnCourseChange ? DriveLeg.MaximumArcDistance : DriveLeg.MaximumDistance;
            int ticks = drive.ArcOnCourseChange ? DriveManeuverPreviewTicks : StartTurnPreviewTicks;
            for (int tick = 0; tick < ticks && remainingSteps > 0; tick++)
            {
                remainingSteps--;
                int terrainSpeed = profile.Locomotor.At(grid, from).Speed;
                var step = StartTurnStep(drive, from, facing, speed, terrainSpeed, new(maxLength - length, side));
                if (step.Speed == 0 || !ClearDrivePreview(profile, grid, body, from, step, out var end) ||
                    !TerrainGeometry.CanStop(grid, end, profile.Body, profile.Locomotor)) return default;
                length += step.Speed;
                speed = step.Speed;
                from = end;
                facing = step.Facing;
                error = HeadingError(DriveHeading(facing),
                    FlightMath.Heading((long)waypoint.X - from.X, (long)waypoint.Y - from.Y));
                if (Math.Abs(error) <= Math.Min(24, TurnBudget(drive, speed)))
                {
                    var exit = MovementMath.StepTowards(from, waypoint, 2048);
                    if (!ClearDrivePreview(profile, grid, body, from, new(exit, facing, 0), out _) ||
                        exit != waypoint && !ClearTerrain(profile, from, waypoint, grid)) return default;
                    return new(length, side);
                }
                if (length == maxLength || Math.Sign(error) != side) break;
            }
            return default;
        }

        private DriveManeuver FindDriveManeuver(MovementProfile profile, DriveSettings drive, NavigationGrid grid,
            MotionIndex.BodyToken body, WorldPosition start, WorldPosition waypoint, FacingDirection facing, CancellationToken token)
        {
            int scale = Math.Clamp(drive.MinTurnRadius, 128, 1536);
            int preferred = Math.Sign(HeadingError(DriveHeading(facing),
                FlightMath.Heading((long)waypoint.X - start.X, (long)waypoint.Y - start.Y)));
            if (preferred == 0) preferred = 1;

            Span<DriveManeuver> candidates = stackalloc DriveManeuver[24];
            int count = 0;
            for (int length = 1; length <= 3; length++)
            {
                int reverse = Math.Min(drive.ReverseApproachDistance, scale * length / 2);
                int forward = Math.Min(4096, scale * length);
                for (int side = 0; side < 2; side++)
                {
                    int turn = side == 0 ? preferred : -preferred;
                    candidates[count++] = new(new(-reverse, 0), new(forward, turn), default);
                    candidates[count++] = new(new(-reverse, turn), new(forward, turn), default);
                    candidates[count++] = new(new(scale / 2, turn), new(-reverse, turn), new(forward, turn));
                    candidates[count++] = new(new(-reverse, turn), new(2 * scale - reverse, turn), default);
                }
            }

            DriveManeuver best = default;
            long bestScore = long.MaxValue;
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (!PreviewDriveManeuver(profile, drive, grid, body, start, facing, waypoint, candidate, out long score) || score >= bestScore) continue;
                best = candidate;
                bestScore = score;
            }
            return best;
        }

        private bool PreviewDriveManeuver(MovementProfile profile, DriveSettings drive, NavigationGrid grid,
            MotionIndex.BodyToken body, WorldPosition from, FacingDirection facing, WorldPosition waypoint, DriveManeuver plan, out long score)
        {
            score = 0;
            int speed = 0, tick = 0;
            for (; plan.Active && tick < DriveManeuverPreviewTicks; tick++)
            {
                var step = AdvanceDriveLeg(drive, from, facing, speed, profile.Locomotor.At(grid, from).Speed, plan.Current);
                if (step.Speed == 0 || !ClearDrivePreview(profile, grid, body, from, step, out var end)) return false;
                bool legEnded = plan.Current.Distance == step.Speed;
                if (legEnded && !TerrainGeometry.CanStop(grid, end, profile.Body, profile.Locomotor)) return false;
                speed = legEnded ? 0 : step.Speed;
                plan = plan.Advance(step.Speed);
                from = end;
                facing = step.Facing;
            }
            if (plan.Active) return false;

            int error = HeadingError(DriveHeading(facing), FlightMath.Heading((long)waypoint.X - from.X, (long)waypoint.Y - from.Y));
            long remaining = DistanceSquared(from, waypoint);
            if (remaining != 0 && Math.Abs(error) > 160) return false;
            var exit = MovementMath.StepTowards(from, waypoint, 2048);
            if (!ClearDrivePreview(profile, grid, body, from, new(exit, facing, 0), out _)) return false;
            score = 16L * tick + (long)IntegerMath.SquareRoot((ulong)remaining) + 2L * Math.Abs(error);

            // Confirm the start of the forward exit using the same controller that will take over.
            for (int i = 0; i < 16 && from != waypoint; i++)
            {
                var step = AdvanceDrive(drive, from, waypoint, facing, speed, profile.Locomotor.At(grid, from).Speed, false);
                if (step.Position == from || !ClearDrivePreview(profile, grid, body, from, step, out var end)) return false;
                from = end;
                facing = step.Facing;
                speed = step.Speed;
            }
            return from == waypoint || DistanceSquared(from, waypoint) < remaining;
        }

        private bool ClearDrivePreview(MovementProfile profile, NavigationGrid grid, MotionIndex.BodyToken body,
            WorldPosition from, DriveStep step, out WorldPosition end)
        {
            if (!TryDriveTerrain(profile, from, step, grid, out end) || !_motion.ClearSegment(body, from, end)) return false;
            foreach (var gate in _state._bridgePassages.Values)
                if (gate.IsOpen && BodyGeometry.SweptBox(from, end, gate.Bounds, profile.Body)) return false;
            return true;
        }
    }
}
