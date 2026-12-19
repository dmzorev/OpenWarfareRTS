namespace OpenWarfareRTS.Core;

/// <summary>Speed and acceleration in millionths of a world unit per tick and per tick squared.</summary>
public readonly record struct OrbitalThrust(int Speed, int Acceleration)
{
    public const int Scale = 1_000_000;
    internal void Validate()
    {
        if (Speed is <= 0 or > 1500*Scale || Acceleration is <= 0 or > 32*Scale)
            throw new ArgumentOutOfRangeException(nameof(OrbitalThrust));
    }
}

public sealed class OrbitalPropulsion
{
    private readonly Dictionary<string,OrbitalThrust> _profiles;
    public OrbitalThrust Missile { get; }
    public int ElevationLimit { get; }

    public OrbitalPropulsion(int elevationLimit, OrbitalThrust missile, Dictionary<string,OrbitalThrust> profiles)
    {
        missile.Validate();
        if (elevationLimit <= 0) throw new ArgumentOutOfRangeException(nameof(elevationLimit));
        ElevationLimit = elevationLimit;
        Missile = missile;
        _profiles = new(profiles,StringComparer.Ordinal);
        foreach (var engine in _profiles.Values) engine.Validate();
    }

    public OrbitalMotor? CreateMotor(string id) => _profiles.TryGetValue(id,out var profile) ? new(profile) : null;

    internal void WriteConfiguration(BinaryWriter w)
    {
        w.Write(ElevationLimit);
        w.Write(Missile.Speed);
        w.Write(Missile.Acceleration);
        w.Write(_profiles.Count);
        foreach (var (id,engine) in _profiles.OrderBy(p=>p.Key,StringComparer.Ordinal))
        {
            w.Write(id);
            w.Write(engine.Speed);
            w.Write(engine.Acceleration);
        }
    }
}

/// <summary>Persisted by the unit's systems trait. Cancelling an order never resets momentum.</summary>
public sealed class OrbitalMotor
{
    private const int One = OrbitalThrust.Scale;
    private readonly OrbitalThrust _engine;
    private Vector _velocity, _fraction;
    private readonly record struct Vector(long X, long Y, long Z)
    {
        public static Vector operator +(Vector a,Vector b) => new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
        public static Vector operator -(Vector a,Vector b) => new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
        public static Vector From(WorldPosition p) => new((long)p.X*One,(long)p.Y*One,(long)p.Elevation*One);
        public WorldPosition Raw => new(checked((int)X),checked((int)Y),checked((int)Z));
        private static int Round(long x) => (int)((x+Math.Sign(x)*One/2)/One);
        public WorldPosition Rounded => new(Round(X),Round(Y),Round(Z));
        public long Length
        {
            get
            {
                // Positions use more bits than speeds. Retain at least 29 significant bits.
                long max = Math.Max(Math.Abs(X),Math.Max(Math.Abs(Y),Math.Abs(Z)));
                int shift = Math.Max(0,System.Numerics.BitOperations.Log2((ulong)max)-29);
                long x=X>>shift,y=Y>>shift,z=Z>>shift;
                return (long)IntegerMath.SquareRoot((ulong)(x*x+y*y+z*z))<<shift;
            }
        }
        public Vector Scale(long n,long d) =>
            new((long)((Int128)X*n/d),(long)((Int128)Y*n/d),(long)((Int128)Z*n/d));
        public Vector Limit(long speed)
        {
            long length = Length;
            return length <= speed ? this : Scale(speed,length);
        }
    }

    internal OrbitalMotor(OrbitalThrust engine) => _engine = engine;
    public bool Moving => _velocity != default;
    public WorldPosition Velocity => _velocity.Raw;
    public WorldPosition StoppingOffset => (_fraction+_velocity.Scale(_velocity.Length,2L*_engine.Acceleration)).Rounded;
    public void Inherit(OrbitalMotor source) => _velocity = source._velocity.Limit(_engine.Speed);

    private static long SpeedForDistance(long acceleration, long distance)
    {
        // Long interplanetary legs and high thrust can exceed a 64-bit product.
        UInt128 value = (UInt128)acceleration * (ulong)distance;
        int shift = 0;
        while (value > ulong.MaxValue) { value >>= 2; shift++; }
        return (long)IntegerMath.SquareRoot((ulong)value) << shift;
    }

    // Estimate a rendezvous window by braking first, then flying a straight
    // rest-to-rest leg. The actual controller can combine braking and turning.
    public long EstimateTicks(WorldPosition from, WorldPosition goal, int speedFactor)
    {
        long a = _engine.Acceleration;
        long speed = (long)_engine.Speed*Math.Clamp(speedFactor,1,1024)/1024;
        long distance = (Vector.From(goal)-Vector.From(from)-Vector.From(StoppingOffset)).Length;
        long peak = SpeedForDistance(a,distance);
        long flight = peak <= speed ? 2*peak/a : distance/Math.Max(1,speed)+speed/a;
        return _velocity.Length/a+flight+4;
    }

    public void Write(BinaryWriter writer)
    {
        Save(_velocity.Raw);
        Save(_fraction.Raw);
        void Save(WorldPosition p)
        {
            writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Elevation);
        }
    }
    public void Read(BinaryReader reader)
    {
        Vector Next() => new(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
        _velocity = Next();
        _fraction = Next();
    }

    // Velocity is stored relative to the carried frame. Transform it at the
    // boundary so leaving Io or entering Europa preserves inertial momentum.
    private static Vector Frame(OrbitalField field,WorldPosition p)
    {
        foreach (ref readonly var w in field.Wells)
        {
            if (w.Track == null) continue;
            long x=p.X-w.X,y=p.Y-w.Y,z=p.Elevation-w.Elevation;
            if (x*x+y*y+z*z > (long)w.Radius*w.Radius) continue;
            return (Vector.From(w.Track.SubunitsAt(field.Tick+8))-
                Vector.From(w.Track.SubunitsAt(field.Tick))).Scale(1,8*1024);
        }
        return default;
    }

    // A drive can thrust in any direction. The budget limits the *vector*
    // change, so reversing or turning cannot discard lateral momentum.
    internal WorldPosition Step(OrbitalField field,WorldPosition from,WorldPosition? destination,
        bool passThrough,int width,int depth,out bool arrived)
    {
        arrived = false;
        long a = _engine.Acceleration;
        var origin = Vector.From(from)+_fraction;
        var frame = Frame(field,from);
        Vector wanted = default;
        if (destination is { } goal)
        {
            goal = field.Accessible(goal);
            var delta = Vector.From(goal)-origin;
            long distance = delta.Length;
            bool waypoint = passThrough && distance <= Math.Max(One,_velocity.Length);
            if (waypoint) arrived = true;
            else if (distance <= One && _velocity.Length <= a)
            {
                _velocity = _fraction = default;
                arrived = true;
                return goal;
            }
            long cap = (long)_engine.Speed*field.SpeedFactor(from)/1024;
            if (waypoint) wanted = _velocity;
            else
            {
                var course = field.Course(from,goal);
                if (course != goal)
                {
                    delta = Vector.From(course)-origin;
                    distance = delta.Length;
                    passThrough = false;
                }

                // v² <= 2 a d. Reserve a tick for the trapezoidal integration.
                long safe = SpeedForDistance(2*a,distance);
                var drift = course == goal ? Frame(field,goal) : frame;
                // A fly-through only works when the waypoint is on course.
                // Full-speed pursuit of a lateral point can orbit it forever.
                var relative = _velocity+frame-drift;
                long closing = relative.Length;
                if (passThrough && closing > safe &&
                    (delta-relative.Scale(distance,closing)).Length > Math.Max(One,closing))
                    passThrough = false;
                // When a single tick can cover several coordinate units, safe-a
                // can vanish outside the arrival tolerance. Close the final gap
                // at most half a thrust increment per tick, keeping room to stop.
                long approach = Math.Max(Math.Min(distance,a/2),safe-a);
                long speed = passThrough ? cap : Math.Min(cap,approach);
                wanted = (delta.Scale(speed,Math.Max(1,distance))+drift).Limit(cap)-frame;
            }
        }
        var previous = _velocity;
        _velocity = previous+(wanted-previous).Limit(a);
        var exact = origin+(previous+_velocity).Scale(1,2);
        var next = exact.Rounded;
        _fraction = exact-Vector.From(next);

        // Physical barriers and map edges are hard constraints even when an
        // emergency retarget leaves insufficient room for an ordinary turn.
        int altitude = field.Propulsion!.ElevationLimit;
        var valid = field.Accessible(new(Math.Clamp(next.X,0,width-1),Math.Clamp(next.Y,0,depth-1),
            Math.Clamp(next.Elevation,-altitude,altitude)));
        // At high speed a small moon may fit between two legal endpoints.
        if (valid == next && field.Blocks(from,next))
        {
            _velocity = _fraction = default;
            return field.Accessible(from);
        }
        if (valid != next)
        {
            _velocity = _fraction = default;
            return valid;
        }
        _velocity += frame-Frame(field,next);
        if (!Moving && destination == null) _fraction = default;
        return next;
    }
}
