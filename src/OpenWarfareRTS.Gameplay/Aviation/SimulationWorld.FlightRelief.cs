namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private FlightRelief? _flightRelief;
    private FlightRelief FlightRelief => _flightRelief ??= new(GroundHeight);

    private void InitializeFlightTerrain() => FlightRelief.Initialize(_baseGrid);

    private bool FlightSupportClear(WorldPosition point, BodyShape body) => FlightRelief.SupportClear(point, body);

    private int FlightCruiseAt(WorldPosition point, UnitDefinition type) =>
        FlightRelief.CruiseAt(point, type.Body, type.Flight!.Motion);

    private WorldPosition FollowFlightRelief(WorldPosition from, WorldPosition next, UnitDefinition type) =>
        FlightRelief.Follow(from, next, type.Body, type.Flight!.Motion, FlightGroundContactHeight);
}
