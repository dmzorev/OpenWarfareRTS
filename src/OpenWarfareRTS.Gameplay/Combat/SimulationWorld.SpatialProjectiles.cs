using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private static long ProjectileDistanceSquared(WorldPosition a, WorldPosition b, bool spatial)
    {
        long z = spatial ? (long)a.Elevation - b.Elevation : 0;
        return DistanceSquared(a, b) + z * z;
    }
    private static WorldPosition SpatialInterpolate(WorldPosition a, WorldPosition b, int t) =>
        new(a.X + (int)(((long)b.X - a.X) * t / 65536), a.Y + (int)(((long)b.Y - a.Y) * t / 65536),
            a.Elevation + (int)(((long)b.Elevation - a.Elevation) * t / 65536));

    private static bool ClipAxis(long value, long delta, long minimum, long maximum, ref int low, ref int high)
    {
        if (delta == 0) return value >= minimum && value <= maximum;
        long a = (minimum - value) * 65536, b = (maximum - value) * 65536;
        if (delta < 0) { (a, b) = (-b, -a); delta = -delta; }
        static long Floor(long n, long d) => n >= 0 ? n / d : -((-n + d - 1) / d);
        long entry = -Floor(-a, delta), exit = Floor(b, delta);
        if (entry > high || exit < low) return false;
        low = (int)Math.Max(low, entry); high = (int)Math.Min(high, exit);
        return low <= high;
    }

    private static int SpatialBoxHit(WorldPosition a, WorldPosition b, WorldBox box, int minimumZ, int maximumZ)
    {
        int low = 0, high = 65536;
        return ClipAxis(a.X, (long)b.X - a.X, box.MinX, box.MaxX, ref low, ref high) &&
            ClipAxis(a.Y, (long)b.Y - a.Y, box.MinY, box.MaxY, ref low, ref high) &&
            ClipAxis(a.Elevation, (long)b.Elevation - a.Elevation, minimumZ, maximumZ, ref low, ref high) ? low : 65537;
    }

    private static int SpatialHitFraction(WorldPosition a, WorldPosition b, WorldPosition previous, WorldPosition current, UnitDefinition type)
    {
        int height = type.Flight?.HalfHeight ?? 256;
        var from = new WorldPosition(a.X - previous.X, a.Y - previous.Y, a.Elevation - previous.Elevation);
        var to = new WorldPosition(b.X - current.X, b.Y - current.Y, b.Elevation - current.Elevation);
        if (type.Footprint is { } footprint)
        {
            int first = 65537;
            foreach (var bounds in footprint.TargetBounds) first = Math.Min(first, SpatialBoxHit(from, to, bounds, -height, height));
            return first;
        }
        if (type.Body.IsCylinder) return BodyGeometry.HitCylinderFraction(from, to, type.Body);
        if (type.Body.Kind == BodyKind.Box) return SpatialBoxHit(from, to, ObjectGeometry.Box(type.Body, default), -height, height);
        int low = HitFraction(from, to, default, default, type.Body.HalfWidth);
        if (low > 65536) return low;
        int high = 65536 - HitFraction(to, from, default, default, type.Body.HalfWidth);
        return ClipAxis(from.Elevation, (long)to.Elevation - from.Elevation, -height, height, ref low, ref high) ? low : 65537;
    }

    private bool TracesCliffRelief(WeaponDefinition weapon) => weapon.SpatialTrajectory && _baseGrid?.HasCliffs == true;

    // Ground poses give the support height. Fire from inside the existing ground hit volume.
    private WorldPosition WeaponPoint(WorldPosition point, WeaponDefinition weapon, bool airborne = false) =>
        Horizons == null && !airborne && (weapon.HasFlightProfile || TracesCliffRelief(weapon) || _underpassNavigation is not null)
        ? point with { Elevation = point.Elevation + 128 } : point;

    private WorldPosition WeaponMuzzle(WorldPosition point, WeaponDefinition weapon, bool airborne)
    {
        var muzzle = WeaponPoint(point, weapon, airborne);
        if (muzzle == point || _navigation is null || (uint)point.X >= (uint)Width || (uint)point.Y >= (uint)Depth)
            return muzzle;
        var grid = GroundGrid(point);
        if (!grid.HasSurface && !grid.HasSlopedSurface) return muzzle;
        int cell = grid.CellAt(point);
        // The hull edge can lie uphill from the actor's support point. Keep the muzzle above that surface.
        if (!grid.IsBlocked(cell) && !grid.IsCliff(cell))
            muzzle = muzzle with { Elevation = Math.Max(muzzle.Elevation, grid.SurfaceElevationAt(cell, point.X, point.Y) + 128) };
        return muzzle;
    }

    private bool SpatialTerrainClear(WorldPosition from, WorldPosition to) => SpatialTerrainHit(from, to) == 65537;

    private int ScatteredRayTerrainHit(WorldPosition from, WorldPosition to, bool spatial, byte? terrain)
    {
        if (spatial || terrain.HasValue) return SpatialTerrainHit(from, to, requiredTerrain: terrain);
        if (CombatTerrain() is not { } grid || TerrainGeometry.Clear(grid, from, to, 0)) return 65537;
        int low = 0, high = 65536;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (TerrainGeometry.Clear(grid, from, Interpolate(from, to, middle), 0)) low = middle;
            else high = middle;
        }
        return high;
    }

    private int SpatialTerrainHit(WorldPosition from, WorldPosition to, bool profile = false, byte? requiredTerrain = null)
    {
        if (Horizons is { } field) return field.FirstHit(from,to);
        if (CombatTerrain() is not { } grid) return requiredTerrain.HasValue ? 0 : 65537;
        if (Math.Min(from.X, to.X) < 0 || Math.Min(from.Y, to.Y) < 0 || Math.Max(from.X, to.X) >= Width || Math.Max(from.Y, to.Y) >= Depth) return 0;
        bool relief = grid.HasCliffs || profile || _underpassNavigation is not null || requiredTerrain.HasValue;
        return TraceTerrain(grid, from, to, relief, BridgeSlabHit(from, to), requiredTerrain);
    }

    private static int TraceTerrain(NavigationGrid grid, WorldPosition from, WorldPosition to, bool relief,
        int first = 65537, byte? requiredTerrain = null, bool anyHit = false)
    {
        int size = grid.CellSize;
        int x = from.X / size, y = from.Y / size, ex = to.X / size, ey = to.Y / size;
        long dx = (long)to.X - from.X, dy = (long)to.Y - from.Y;
        int sx = Math.Sign(dx), sy = Math.Sign(dy);
        long ax = Math.Abs(dx), ay = Math.Abs(dy);
        long tx = sx > 0 ? (long)(x + 1) * size - from.X : from.X - (long)x * size;
        long ty = sy > 0 ? (long)(y + 1) * size - from.Y : from.Y - (long)y * size;
        while (true)
        {
            Visit(x, y);
            if (relief && sx == 0 && x > 0 && from.X % size == 0) Visit(x - 1, y);
            if (relief && sy == 0 && y > 0 && from.Y % size == 0) Visit(x, y - 1);
            if (relief && sx == 0 && sy == 0 && x > 0 && y > 0 && from.X % size == 0 && from.Y % size == 0)
                Visit(x - 1, y - 1);
            if (((!relief || anyHit) && first <= 65536) || x == ex && y == ey) return first;
            if (x != ex && y != ey && tx * ay == ty * ax) Visit(x, y + sy);
            if (x != ex && (y == ey || tx * ay <= ty * ax)) { x += sx; tx += size; }
            else { y += sy; ty += size; }
        }
        void Visit(int cx, int cy)
        {
            int cell = cy * grid.Width + cx;
            var bounds = new WorldBox(cx * size, cy * size, (cx + 1) * size, (cy + 1) * size);
            if (requiredTerrain is byte terrain)
            {
                bool lowerBlocked = grid.TerrainAt(cell) != terrain, upperBlocked = grid.TerrainAt(cell, upper: true) != terrain;
                int low = 0, high = Math.Min(first, 65536);
                if ((lowerBlocked || upperBlocked) &&
                    ClipAxis(from.X, dx, bounds.MinX, bounds.MaxX, ref low, ref high) &&
                    ClipAxis(from.Y, dy, bounds.MinY, bounds.MaxY, ref low, ref high))
                {
                    var cut = grid.SurfaceCutAt(cell);
                    long start = cut.SignedDistance(from.X - bounds.MinX, from.Y - bounds.MinY, size);
                    long end = cut.SignedDistance(to.X - bounds.MinX, to.Y - bounds.MinY, size);
                    if (lowerBlocked && upperBlocked ||
                        (lowerBlocked ? AtMost(start, end - start, -1, ref low, ref high) :
                            AtMost(-start, start - end, 0, ref low, ref high)))
                        first = low;
                }
            }
            int surface = grid.SurfaceAt(cell).Elevation;
            if (grid.IsCliff(cell))
            {
                first = Math.Min(first, CliffHit(from, to, bounds, surface, dx, dy));
                return;
            }
            // shortcut: binary terrain blockers have a 512-unit height; author obstacle heights when a game needs tall air obstacles.
            int extra = grid.IsBlocked(cell) ? 512 : -1;
            var rise = relief ? grid.SurfaceRiseAt(cell) : default;
            if (rise == default)
                first = Math.Min(first, SpatialBoxHit(from, to, bounds, -WorldPosition.MaximumExtent, surface + extra));
            else
            {
                int low = 0, high = Math.Min(first, 65536);
                if (ClipAxis(from.X, dx, bounds.MinX, bounds.MaxX, ref low, ref high) &&
                    ClipAxis(from.Y, dy, bounds.MinY, bounds.MaxY, ref low, ref high))
                {
                    long start = AbovePlane(from), end = AbovePlane(to);
                    if (AtMost(start, end - start, 2L * size * extra, ref low, ref high))
                        first = Math.Min(first, low);
                }

                long AbovePlane(WorldPosition point) => 2L * size * (point.Elevation - (long)surface)
                    - (2L * (point.X - bounds.MinX) - size) * rise.X
                    - (2L * (point.Y - bounds.MinY) - size) * rise.Y;
            }
            foreach (int obstacle in grid.ObstaclesAt(cell))
                first = Math.Min(first, SpatialBoxHit(from, to, grid.Obstacle(obstacle), surface, surface + 512));
        }
    }

    private static int CliffHit(WorldPosition from, WorldPosition to, WorldBox bounds, int crest, long dx, long dy)
    {
        if (dx == 0 && dy == 0)
            return SpatialBoxHit(from, to, bounds, -WorldPosition.MaximumExtent, crest - 1);

        // Use the entire chord through this cell so the test is independent of where a projectile tick ends.
        int enter = int.MinValue, exit = int.MaxValue;
        if (!ClipAxis(from.X, dx, bounds.MinX, bounds.MaxX, ref enter, ref exit) ||
            !ClipAxis(from.Y, dy, bounds.MinY, bounds.MaxY, ref enter, ref exit) || enter >= exit)
            return 65537;
        int midpoint = (int)(((long)enter + exit) / 2);
        if ((uint)midpoint > 65536) return 65537;
        long elevation = from.Elevation * 65536L + (to.Elevation - (long)from.Elevation) * midpoint;
        return elevation < crest * 65536L ? midpoint : 65537;
    }

    private static bool AtMost(long start, long delta, long ceiling, ref int low, ref int high)
    {
        Int128 distance = ((Int128)ceiling - start) * 65536;
        if (delta >= 0)
        {
            if (distance < (Int128)delta * low) return false;
            if (delta > 0 && distance < (Int128)delta * high) high = (int)(distance / delta);
            return true;
        }
        if (distance < (Int128)delta * high) return false;
        if (distance < (Int128)delta * low) low = (int)((-distance - delta - 1) / -delta);
        return true;
    }

    // Parameterize the arc and the visual motor by powered travel.
    private long PoweredProgress(in ProjectileState shot, OrbitalThrust engine)
    {
        long ticks = Math.Max(0,Tick-shot.BornTick-shot.Weapon.VerticalLaunchTicks);
        long ramp = Math.Min(ticks,engine.Speed/engine.Acceleration);
        long travelled = ramp*(ramp+1)/2*engine.Acceleration + (ticks-ramp)*engine.Speed;
        return Math.Min(65536,travelled/OrbitalThrust.Scale*65536/Math.Max(1,shot.InitialDistance));
    }

    private WorldPosition ProfileStep(in ProjectileState shot, int budget)
    {
        var weapon = shot.Weapon;
        int duration = ProfileFlightTicks(shot);
        long elapsed = Tick - shot.BornTick;
        int rise = VerticalLaunchHeight(weapon);
        int age = (int)Math.Min(elapsed - weapon.VerticalLaunchTicks, duration);
        int remainingTicks = duration - age + 1;
        ulong squared = (ulong)DistanceSquared(shot.Position, shot.Destination);
        int distance = (int)SquareRoot(squared);
        if ((ulong)((long)distance * distance) < squared) distance++;
        int horizontal = Math.Min(weapon.ProjectileSpeed, (distance + remainingTicks - 1) / remainingTicks);
        var drive = MissileDrive(shot);
        if (drive != null) horizontal = Math.Min(distance,budget);
        var next = StepTowards(shot.Position, shot.Destination, horizontal);
        if (weapon.LaunchFan > 0 && age < duration && age <= 6 && distance > horizontal)
            next = FanStep(shot, next, horizontal, age);
        const long one = 65536;
        long t = age * one / duration;
        if (drive is { } engine) t = PoweredProgress(shot,engine);
        long height = Math.Max(0, weapon.TrajectoryHeight - rise);
        long from = shot.LaunchElevation + rise;
        long baseline = from + (shot.Destination.Elevation - from) * t / one;
        long elevation = weapon.Trajectory switch
        {
            ProjectileTrajectory.Arc => baseline + 4 * height * t * (one - t) / (one * one),
            ProjectileTrajectory.Ballistic => baseline + BallisticLift(t, height),
            ProjectileTrajectory.Cruise => CruiseHeight(t, from, shot.Destination.Elevation,
                Math.Max(shot.LaunchElevation, shot.Destination.Elevation) + weapon.TrajectoryHeight),
            _ => throw new InvalidOperationException("Expected a flight profile.")
        };
        return SpatialStep(shot.Position, next with { Elevation = (int)elevation }, budget);

        static long BallisticLift(long t, long height)
        {
            long side = t <= one / 3 ? one / 3 : one - one / 3;
            long toApex = t - one / 3;
            return height - height * toApex * toApex / (side * side);
        }

        static long CruiseHeight(long t, long from, int to, long shelf)
        {
            long leg = one / 5;
            if (t < leg) return from + (shelf - from) * t / leg;
            if (t > one - leg) return to + (shelf - to) * (one - t) / leg;
            return shelf;
        }
    }

    private static int ProfileFlightTicks(in ProjectileState shot) =>
        Math.Max(4, (shot.InitialDistance + shot.Weapon.ProjectileSpeed - 1) / shot.Weapon.ProjectileSpeed);

    private static int VerticalLaunchHeight(WeaponDefinition weapon) =>
        Math.Min(weapon.HasFlightProfile ? Math.Max(weapon.VerticalLaunchTicks, weapon.TrajectoryHeight / 3) : WorldPosition.UnitsPerCell,
            weapon.VerticalLaunchTicks * weapon.ProjectileSpeed);

    private WorldPosition FanStep(in ProjectileState shot, WorldPosition next, int distance, int age)
    {
        if (shot.FanDirection == default) return next;
        int strength = Math.Min(5, 7 - age);
        // Use the authored fan vector for curved flight to retain existing salvo paths.
        var heading = shot.Weapon.HasFlightProfile ? shot.FanDirection :
            AirMovement.Direction(AirMovement.Heading(shot.FanDirection.X, shot.FanDirection.Y));
        var launchHeading = new WorldPosition(shot.Position.X + heading.X, shot.Position.Y + heading.Y);
        var fanStep = StepTowards(shot.Position, launchHeading, distance);
        return next with
        {
            X = Math.Clamp(next.X + (fanStep.X - next.X) * strength / 5, 0, Width - 1),
            Y = Math.Clamp(next.Y + (fanStep.Y - next.Y) * strength / 5, 0, Depth - 1)
        };
    }
}
