using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

/// <summary>Radius is the field edge. Set SolidRadius to enable spherical navigation about elevation zero.</summary>
public readonly record struct GravityWell(int X, int Y, int Radius, int PeakDrag)
{
    public int SolidRadius { get; init; }
    // Surface acceleration, in 1/256 of a simulation distance unit per tick squared.
    public int SurfaceGravity { get; init; }
    public OrbitalTrack? Track { get; init; }
    internal bool Moving => OrbitTicks > 0 || Track != null;
    public int Elevation { get; private init; }
    public WorldPosition Center => new(X,Y,Elevation);
    public int RotationTicks { get; init; }
    public WorldPosition OrbitFocus { get; init; }
    public int OrbitTicks { get; init; }
    public WorldPosition Offset { get; private init; }
    public WorldPosition PreviousCenter { get; private init; }

    public WorldPosition Local(WorldPosition p) => new(p.X-Offset.X,p.Y-Offset.Y,p.Elevation-Offset.Elevation);
    public WorldPosition World(WorldPosition p) => new(p.X+Offset.X,p.Y+Offset.Y,p.Elevation+Offset.Elevation);

    // Spin and revolution are independent. Evaluate both from the scenario epoch.
    public GravityWell AtTick(long tick)
    {
        if (Track != null)
        {
            var next = Track.At(tick);
            var initial = Track.At(0);
            return this with { X = next.X, Y = next.Y, Elevation = next.Elevation,
                Offset = new(next.X-initial.X,next.Y-initial.Y,next.Elevation-initial.Elevation),
                PreviousCenter = tick == 0 ? initial : Track.At(tick-1) };
        }
        if (OrbitTicks == 0) return this;
        var reference = Local(Center);
        var pivot = new GravityWell(OrbitFocus.X,OrbitFocus.Y,0,0) { RotationTicks = OrbitTicks };
        var center = pivot.Rotate(reference,tick);
        return this with { X = center.X, Y = center.Y,
            Offset = new(center.X-reference.X,center.Y-reference.Y),
            PreviousCenter = pivot.Rotate(reference,tick-1) };
    }

    internal bool ContainsPrevious(WorldPosition p)
    {
        long x = p.X-PreviousCenter.X, y = p.Y-PreviousCenter.Y, z = p.Elevation-PreviousCenter.Elevation;
        return x*x+y*y+z*z <= (long)Radius*Radius;
    }
    public int SyncMin { get; init; }
    public int SyncMax { get; init; }

    public bool Synchronous(WorldPosition p)
    {
        if (RotationTicks == 0) return false;
        long x = p.X-X, y = p.Y-Y, z = p.Elevation-Elevation;
        long d = x*x+y*y+z*z, inner = SolidRadius+SyncMin, outer = SolidRadius+SyncMax;
        return d >= inner*inner && d <= outer*outer;
    }

    // One absolute rotation from the original point. Interpolate the engine's fixed
    // heading table so a long period doesn't quantize the orbit to 1024 jumps.
    public WorldPosition Rotate(WorldPosition p, long elapsed)
    {
        if (RotationTicks == 0) return p;
        long phase = ((elapsed % RotationTicks + RotationTicks) % RotationTicks)*1024;
        int heading = (int)(phase/RotationTicks);
        long mix = phase%RotationTicks;
        var a = AirMovement.Direction(heading);
        var b = AirMovement.Direction(heading+1);
        long sin = a.X*(RotationTicks-mix) + b.X*mix;
        long cos = -a.Y*(RotationTicks-mix) - b.Y*mix;
        long x = p.X-X, y = p.Y-Y;
        long unit = (long)RotationTicks*65536;
        int Round(Int128 v) => (int)((v + (v < 0 ? -unit : unit)/2)/unit);
        return new(X+Round((Int128)x*cos + (Int128)y*sin),
            Y+Round((Int128)y*cos - (Int128)x*sin),p.Elevation);
    }
}

/// <summary>Immutable scenario rules. Overlapping wells use the strongest drag, never a sum.</summary>
public sealed class OrbitalField
{
    private readonly GravityWell[] _wells;
    /// <summary>Optional surface installations. Their weapons only engage low targets.</summary>
    public sealed record SurfaceBase(string Unit, string MineEquipment);
    public OrbitalPropulsion? Propulsion { get; init; }
    public SurfaceBase? Surface { get; init; }
    // A common minimum centre altitude leaves room for hulls on the flight shell.
    public int Clearance { get; init; }
    public string? IndirectWeapon { get; init; }
    public int LowCeiling { get; }
    public ReadOnlySpan<GravityWell> Wells => _wells;

    public OrbitalField(int lowCeiling, params GravityWell[] wells)
    {
        LowCeiling = lowCeiling;
        _wells = wells.ToArray();
        ProjectileGravity = _wells.Any(w => w.SurfaceGravity > 0);
        Dynamic = _wells.Any(w => w.Moving);
        for (int i=0;i<_wells.Length;i++)
            if (_wells[i].Track != null) _wells[i] = _wells[i].AtTick(0);
        Spherical = _wells.Any(w => w.SolidRadius > 0);
        foreach (var well in _wells)
            if (well.SurfaceGravity is < 0 or > 1024 || well.SurfaceGravity > 0 && well.SolidRadius <= 0 ||
                well.Track != null && (well.OrbitTicks != 0 || well.SolidRadius == 0) ||
                well.OrbitTicks < 0 || well.OrbitTicks > 0 && (well.SolidRadius <= 0 ||
                    well.OrbitFocus.Elevation != 0 || well.OrbitFocus == well.Center) ||
                well.RotationTicks < 0 || well.RotationTicks > 0 && (well.SolidRadius == 0 ||
                    well.SyncMin <= 0 || well.SyncMax < well.SyncMin || well.SyncMax >= well.Radius-well.SolidRadius) ||
                Spherical && well.SolidRadius == 0 || well.Radius is <= 0 or > WorldPosition.MaximumExtent || well.PeakDrag is < 0 or >= 1024 ||
                well.SolidRadius < 0 || well.SolidRadius >= well.Radius || well.X is < 0 or > WorldPosition.MaximumExtent || well.Y is < 0 or > WorldPosition.MaximumExtent)
                throw new ArgumentOutOfRangeException(nameof(wells));
    }

    public bool Spherical { get; }
    public bool Dynamic { get; }
    public bool ProjectileGravity { get; }
    public long Tick { get; }

    // Frame leases can outlive a simulation step. Never move a published field in place.
    private OrbitalField(OrbitalField source,long tick)
    {
        ProjectileGravity = source.ProjectileGravity;
        Propulsion = source.Propulsion;
        (Tick,Dynamic,Spherical) = (tick,source.Dynamic,source.Spherical);
        (LowCeiling,Clearance,Surface,IndirectWeapon) =
            (source.LowCeiling,source.Clearance,source.Surface,source.IndirectWeapon);
        _wells = new GravityWell[source._wells.Length];
        for (int i=0;i<_wells.Length;i++) _wells[i] = source._wells[i].AtTick(tick);
    }

    public OrbitalField AtTick(long tick) => Dynamic && tick != Tick ? new(this,tick) : this;

    // Membership is evaluated once at the start of the step, using true 3D distance.
    internal WorldPosition Carry(WorldPosition point)
    {
        foreach (var well in _wells)
            if (well.Moving && well.ContainsPrevious(point))
                return new(point.X + well.X-well.PreviousCenter.X,
                    point.Y + well.Y-well.PreviousCenter.Y,point.Elevation+well.Elevation-well.PreviousCenter.Elevation);
        return point;
    }

    public bool CanDock(WorldPosition position)
    {
        if (!Spherical) return position.Elevation <= LowCeiling;
        foreach (var well in _wells)
            if (Distance2(position, well) <= Square((long)well.SolidRadius + LowCeiling)) return true;
        return false;
    }

    private static long Square(long x) => x*x;
    private static long Distance2(WorldPosition p, in GravityWell w) =>
        Square((long)p.X-w.X) + Square((long)p.Y-w.Y) + Square((long)p.Elevation-w.Elevation);

    // The true surface blocks sensors and direct fire. Neither the gravity well nor
    // the navigation margin obscures a ray. A tangent ray just clears the surface.
    public bool Blocks(WorldPosition from, WorldPosition to) =>
        Spherical && FirstHit(from,to,anyHit: true) <= 65536;

    internal bool ClearsProfile(WorldPosition from, WorldPosition to, int lift) =>
        FirstHit(from,to,anyHit: true,padding: lift) > 65536;

    internal int FirstHit(WorldPosition from, WorldPosition to, bool anyHit = false, int padding = 0)
    {
        long dx = (long)to.X-from.X, dy = (long)to.Y-from.Y, dz = (long)to.Elevation-from.Elevation;
        long length = Square(dx)+Square(dy)+Square(dz);
        int first = 65537;
        foreach (ref readonly var w in Wells)
        {
            long radius = (long)w.SolidRadius + padding;
            // Minimap rays share a horizontal plane. Reject moons entirely
            // above or below it before the segment/sphere intersection test.
            if (dz == 0 && Math.Abs((long)from.Elevation-w.Elevation) >= radius) continue;
            long margin = Distance2(from,w)-Square(radius);
            if (margin < 0) return 0;
            long dot = ((long)w.X-from.X)*dx + ((long)w.Y-from.Y)*dy + ((long)w.Elevation-from.Elevation)*dz;
            if (dot <= 0) continue;
            if (dot >= length ? Distance2(to,w) >= Square(radius) :
                (Int128)margin*length >= (Int128)dot*dot) continue;
            if (anyHit) return 0;

            // Search the decreasing half of the squared distance function in the
            // same 16-bit segment fraction used for swept projectile collisions.
            int low = 0, high = (int)Int128.Min(65536, ((Int128)dot*65536 + length-1)/length);
            while (low+1 < high)
            {
                int t = (low+high)/2;
                if ((Int128)margin*65536*65536 + (Int128)length*t*t > (Int128)2*dot*65536*t) low=t;
                else high=t;
            }
            first = Math.Min(first,high);
        }
        return first;
    }

    // The minimap projects a horizontal slice through each observer. Live
    // contacts and combat effects use their own elevations instead.
    internal bool HorizonChanged(VisionSource source)
    {
        foreach (var well in _wells)
        {
            if (!well.Moving || well.Center == well.PreviousCenter) continue;
            long reach = (long)source.Radius+well.SolidRadius;
            // Only invalidate the horizontal slice if the old or the new
            // silhouette can reach it. Live observation still uses a 3D ray.
            bool Near(WorldPosition p) =>
                Math.Abs((long)(source.SightElevation ?? 0)-p.Elevation) < well.SolidRadius &&
                Square((long)source.X-p.X)+Square((long)source.Y-p.Y) <= reach*reach;
            if (Near(well.Center) || Near(well.PreviousCenter)) return true;
        }
        return false;
    }

    internal bool MapVisibility(VisionSource source, int x, int y)
    {
        int z = source.SightElevation ?? 0;
        return !Blocks(new(source.X,source.Y,z),new(x,y,z));
    }

    internal bool Observed(uint viewer, WorldPosition target, ReadOnlySpan<VisionSource> observers)
    {
        foreach (var source in observers)
        {
            if (source.Owner != viewer) continue;
            var eye = new WorldPosition(source.X,source.Y,source.SightElevation ?? 0);
            if (MovementMath.DistanceSquared(eye,target) + Square((long)eye.Elevation-target.Elevation)
                <= Square(source.Radius) && !Blocks(eye,target)) return true;
        }
        return false;
    }

    public const int GravityScale = 256;

    // Subtract the inverse-square value at the field edge, then normalize at the
    // surface. As with ship drag, overlapping fields use the strongest source.
    public WorldPosition ProjectileAcceleration(WorldPosition position)
    {
        int strongest = 0;
        WorldPosition acceleration = default;
        foreach (var well in _wells)
        {
            if (well.SurfaceGravity == 0) continue;
            long outer = Square(well.Radius), surface = Square(well.SolidRadius);
            long d2 = Distance2(position,well);
            if (d2 == 0 || d2 >= outer) continue;
            long r2 = Math.Max(d2,surface);
            int strength = (int)((Int128)well.SurfaceGravity*surface*(outer-r2) / ((Int128)r2*(outer-surface)));
            if (strength <= strongest) continue;
            strongest = strength;
            long distance = (long)IntegerMath.SquareRoot((ulong)d2);
            int Component(long axis) => (int)((axis*strength + Math.Sign(axis)*distance/2)/distance);
            acceleration = new(Component(well.X-position.X),Component(well.Y-position.Y),Component(well.Elevation-position.Elevation));
        }
        return acceleration;
    }

    public int SpeedFactor(WorldPosition position)
    {
        if (!Spherical && !CanDock(position)) return 1024;
        int drag = 0;
        foreach (var well in _wells)
        {
            long r2 = Square(well.Radius);
            long distance = Spherical ? Distance2(position, well) : MovementMath.DistanceSquared(position,well.Center);
            if (distance >= r2) continue;
            long span = r2 - Square(well.SolidRadius);
            drag = Math.Max(drag, (int)((Int128)Math.Min(span,r2-distance) * well.PeakDrag / span));
        }
        return 1024 - drag;
    }

    // Resolve impossible endpoints once (including individual formation slots and hangar exits).
    public WorldPosition Accessible(WorldPosition p)
    {
        if (!Spherical) return p;
        foreach (var w in _wells)
        {
            int radius = w.SolidRadius + Clearance;
            long d2 = Distance2(p,w);
            if (d2 >= Square(radius)) continue;
            if (d2 == 0) return new(w.X,w.Y,w.Elevation+radius);
            long x = p.X-w.X, y = p.Y-w.Y, z = p.Elevation-w.Elevation;
            // Keep fractional precision even for targets only a few raw units from the centre.
            if (d2 < 1L << 30) { x <<= 16; y <<= 16; z <<= 16; d2 <<= 32; }
            long d = (long)IntegerMath.SquareRoot((ulong)d2);
            long length = radius + 2;
            return new(w.X + (int)(x*length/d),w.Y + (int)(y*length/d),w.Elevation+(int)(z*length/d));
        }
        return p;
    }

    // Find the first obstructing sphere on the entire segment, not just at the next tick.
    // Aim along its tangent, then follow the great circle until the destination clears the limb.
    // The detour is derived entirely from the current pose and final order, including after restore.
    public WorldPosition Course(WorldPosition from, WorldPosition goal)
    {
        if (!Spherical) return goal;
        long dx = (long)goal.X-from.X, dy = (long)goal.Y-from.Y, dz = (long)goal.Elevation-from.Elevation;
        long length2 = Square(dx)+Square(dy)+Square(dz);
        long nearest = long.MaxValue;
        GravityWell obstacle = default;
        foreach (var w in _wells)
        {
            long along = (w.X-from.X)*dx + (w.Y-from.Y)*dy + ((long)w.Elevation-from.Elevation)*dz;
            if (along <= 0 || along >= length2 || along >= nearest) continue;
            long margin = Distance2(from,w)-Square((long)w.SolidRadius+Clearance);
            if ((Int128)margin*length2 >= (Int128)along*along) continue;
            nearest = along;
            obstacle = w;
        }
        if (nearest == long.MaxValue) return goal;

        long x = from.X-obstacle.X, y = from.Y-obstacle.Y, z = from.Elevation-obstacle.Elevation;
        long d2 = Square(x)+Square(y)+Square(z);
        long d = (long)IntegerMath.SquareRoot((ulong)d2);
        // Remove the inward component of the course. For an antipodal order prefer
        // a turn in the map plane, with a fixed fallback on the polar axis.
        long tx = dx + (long)((Int128)x*nearest/d2);
        long ty = dy + (long)((Int128)y*nearest/d2);
        long tz = dz + (long)((Int128)z*nearest/d2);
        if (Math.Abs(tx)+Math.Abs(ty)+Math.Abs(tz) <= 3)
            (tx,ty,tz) = x == 0 && y == 0 ? (1L,0L,0L) : (-y,x,0L);
        long tangent = (long)IntegerMath.SquareRoot((ulong)(Square(tx)+Square(ty)+Square(tz)));
        long radius = obstacle.SolidRadius + Clearance + WorldPosition.UnitsPerCell/2;
        long radial = Math.Min(radius,Square(radius)/d);
        long side = Math.Max(WorldPosition.UnitsPerCell*3,
            (long)IntegerMath.SquareRoot((ulong)(Square(radius)-Square(radial))));
        int Offset(long axis,long turn) => (int)(axis*radial/d + turn*side/tangent);
        return new(obstacle.X+Offset(x,tx),obstacle.Y+Offset(y,ty),obstacle.Elevation+Offset(z,tz));
    }

    public WorldPosition Step(WorldPosition from, WorldPosition destination, int budget)
    {
        if (!Spherical) return MovementMath.SpatialStep(from,destination,budget);
        var goal = Accessible(destination);
        return Accessible(MovementMath.SpatialStep(from,Course(from,goal),budget));
    }

    internal void WriteConfiguration(BinaryWriter writer)
    {
        if (Propulsion != null)
        {
            writer.Write(-66);
            Propulsion.WriteConfiguration(writer);
        }
        if (Surface is { } surface)
        {
            writer.Write(-59);
            writer.Write(surface.Unit);
            writer.Write(surface.MineEquipment);
        }
        if (Spherical)
        {
            writer.Write(-60);
            writer.Write(Clearance);
            if (IndirectWeapon != null) { writer.Write(-61); writer.Write(IndirectWeapon); }
            if (_wells.Any(w => w.RotationTicks > 0))
            {
                writer.Write(-62);
                foreach (var well in _wells)
                {
                    writer.Write(well.RotationTicks);
                    writer.Write(well.SyncMin);
                    writer.Write(well.SyncMax);
                }
            }
            if (ProjectileGravity)
            {
                writer.Write(-64);
                foreach (var well in _wells) writer.Write(well.SurfaceGravity);
            }
            if (Dynamic)
            {
                writer.Write(-63);
                foreach (var well in _wells)
                {
                    writer.Write(well.OrbitTicks);
                    writer.Write(well.OrbitFocus.X);
                    writer.Write(well.OrbitFocus.Y);
                }
            }
            if (_wells.Any(w => w.Track != null))
            {
                writer.Write(-65);
                foreach (var well in _wells)
                {
                    writer.Write(well.Track != null);
                    well.Track?.WriteConfiguration(writer);
                }
            }
            foreach (var well in _wells) writer.Write(well.SolidRadius);
        }
        writer.Write(LowCeiling);
        writer.Write(_wells.Length);
        foreach (var well in _wells)
        {
            writer.Write(well.X);
            writer.Write(well.Y);
            writer.Write(well.Radius);
            writer.Write(well.PeakDrag);
        }
    }
}
