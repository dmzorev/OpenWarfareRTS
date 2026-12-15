namespace OpenWarfareRTS.Core;

internal sealed class FlightState
{
    internal FlightPhase Phase;
    internal int Heading, Speed;
    internal FlightSnapshot Snapshot(bool airborne) => new(Phase, Base, Slot, airborne);
    internal EntityId Base;
    internal int Slot = -1;
    internal bool ReturnRequested, LandRequested, MovementRequested;
    internal bool RunwayReserved, TaxiToParking;
    internal uint BoardingRevision;
    internal EntityId WorkTarget;
    internal long WorkStart;
    internal WorldPosition WorkAnchor;
    internal long WorkingTick = -1; // Derived within the current tick, like MovementRequested; never used on later ticks.
    internal WorldPosition LandingPoint, ExitPoint;
    internal WorldPosition? ServiceResume;
    internal long RequestTick, RetryTick;
    internal void Write(BinaryWriter w)
    {
        w.Write((int)Phase); w.Write(Heading); w.Write(Speed);
        w.Write(Base.Value); w.Write(Slot); w.Write(ReturnRequested); w.Write(LandRequested);
        w.Write(LandingPoint.X); w.Write(LandingPoint.Y); w.Write(LandingPoint.Elevation);
        w.Write(ExitPoint.X); w.Write(ExitPoint.Y); w.Write(ExitPoint.Elevation);
        w.Write(RequestTick); w.Write(RetryTick); w.Write(RunwayReserved); w.Write(TaxiToParking);
        w.Write(BoardingRevision);
        w.Write(WorkTarget.Value); w.Write(WorkStart);
        w.Write(WorkAnchor.X); w.Write(WorkAnchor.Y); w.Write(WorkAnchor.Elevation);
        if (ServiceResume is { } point)
        { w.Write(-42); w.Write(point.X); w.Write(point.Y); w.Write(point.Elevation); }
    }
}

public readonly record struct FlightSnapshot(FlightPhase Phase, EntityId Airbase, int Slot, bool Airborne = false);
