namespace OpenWarfareRTS.Core.Simulation;

internal struct MotionState(WorldPosition target)
{
    public WorldPosition Target = target;
    public bool Moving;
    public int MovementRemainder;
    public int DriveSpeed;
    public int DriveBackoff;
    public DriveManeuver Maneuver;
}

internal readonly record struct DriveLeg(int Distance, int Turn)
{
    internal const int MaximumDistance = 4096;
    internal const int MaximumArcDistance = 10240;
    internal bool IsValid => Distance is >= -MaximumDistance and <= MaximumDistance && Turn is >= -1 and <= 1 && (Distance != 0 || Turn == 0);
    internal void Write(BinaryWriter writer) { writer.Write(Distance); writer.Write(Turn); }
}

internal readonly record struct DriveManeuver(DriveLeg Current, DriveLeg Next, DriveLeg Last, int BlockedTicks = 0)
{
    internal const int MaximumBlockedTicks = 12;
    internal bool Active => Current.Distance != 0;
    internal bool IsValid => Current.IsValid && Next.IsValid && Last.IsValid &&
        (Active || this == default) && (Next.Distance != 0 || Last.Distance == 0) && BlockedTicks is >= 0 and < MaximumBlockedTicks;

    internal DriveManeuver Advance(int speed) => Current.Distance == speed
        ? new(Next, Last, default)
        : this with { Current = Current with { Distance = Current.Distance - speed }, BlockedTicks = 0 };

    internal void Write(BinaryWriter writer)
    {
        Current.Write(writer); Next.Write(writer); Last.Write(writer); writer.Write(BlockedTicks);
    }
}
