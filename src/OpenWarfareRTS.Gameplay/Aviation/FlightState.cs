using System.Text.Json.Serialization;

namespace OpenWarfareRTS.Core;

internal sealed class FlightState
{
    internal FlightPhase Phase;
    internal int Heading, Speed;
    internal DeliveryFlight? Delivery;
    internal bool LowerFlight;
    internal int Descent;
    internal FlightSnapshot Snapshot(bool airborne) => new(Phase, Delivery?.Terminal ?? Base, Slot, airborne)
    {
        DeliveryTick = Delivery?.Time, LowerFlight = LowerFlight, Descent = Descent
    };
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
        if (LowerFlight || Descent != 0) { w.Write(-44); w.Write(LowerFlight); w.Write(Descent); }
        if (Delivery != null) { w.Write(-43); Delivery.Write(w); }
        if (ServiceResume is { } point)
        { w.Write(-42); w.Write(point.X); w.Write(point.Y); w.Write(point.Elevation); }
    }
}

public readonly record struct FlightSnapshot(FlightPhase Phase, EntityId Airbase, int Slot, bool Airborne = false)
{
    /// <summary>Negative on approach, zero at handoff, positive on departure. Airbase identifies the visible terminal.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int? DeliveryTick { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LowerFlight { get; init; }
    /// <summary>Requested clearance reduction in world units, independent of terrain avoidance.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Descent { get; init; }
}
