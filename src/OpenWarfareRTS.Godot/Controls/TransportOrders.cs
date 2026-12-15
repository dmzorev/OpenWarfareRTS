using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Passenger poses and seat counts from the current observation, excluding docked escorts.</summary>
internal sealed class TransportRoster
{
    internal List<EntityPose> Passengers { get; } = [];
    private readonly Dictionary<EntityId, int> _seats = [];
    internal IEnumerable<EntityId> Carriers => _seats.Keys;
    internal int Used(EntityId id) => _seats.GetValueOrDefault(id);
    internal bool Loaded(EntityId id) => _seats.ContainsKey(id);

    internal void Clear()
    {
        Passengers.Clear();
        _seats.Clear();
    }

    internal void Add(EntityPose pose, UnitDefinition type)
    {
        if (pose.Carrier == pose.DroneController || type.Passenger is not { } passenger) return;
        Passengers.Add(pose);
        _seats[pose.Carrier] = Used(pose.Carrier) + passenger.Slots;
    }
}

internal sealed class EnterAction() : OrderAction(UnitActionKind.Enter, RtsCursor.Enter)
{
    internal override bool Supports(OrderTargets targets, EntityPose actor) =>
        targets.Type(actor).Passenger is not null && !targets.Transport.Loaded(actor.Id);

    internal override OrderAim? OnGround(WorldPosition point) => null;
    internal override OrderAim? OnActor(OrderTargets targets, EntityPose hit, WorldPosition? point, uint owner) =>
        new(Kind, default, hit.Id);

    internal override bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose carrier)
    {
        var type = targets.Type(carrier);
        var passenger = targets.Type(actor).Passenger!;
        return actor.Id != carrier.Id && !carrier.Construction.Active && carrier.Carrier == default &&
            (type.Flight is null || carrier.Flight.Phase is FlightPhase.Landed or FlightPhase.Servicing || type.Flight.Mode == FlightMode.Hover) &&
            type.TransportFor(carrier.Upgrade.Completed) is { UsesPickupOrder: false } transport &&
            passenger.Slots + targets.Transport.Used(carrier.Id) <= transport.Slots && transport.Accepts.Contains(passenger.Type) &&
            (carrier.Presentation.Owner == actor.Presentation.Owner || carrier.Presentation.Owner == 0 && !type.Movable);
    }
}

internal sealed class UnloadAction(bool atPoint) : OrderAction(atPoint ? UnitActionKind.UnloadAt : UnitActionKind.Unload,
    atPoint ? RtsCursor.UnloadAt : RtsCursor.Unload)
{
    internal override bool RequiresTarget => atPoint;
    internal override bool Supports(OrderTargets targets, EntityPose actor) => targets.Transport.Loaded(actor.Id);
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, WorldPosition point) => true;
    // A context click unloads only the clicked carrier, even in a multi-selection.
    internal override bool CanTarget(OrderTargets targets, EntityPose actor, EntityPose target) => !atPoint && actor.Id == target.Id;
    internal override void Submit(IOrderView view, UnitAction action) =>
        base.Submit(view, action with { Target = default });
}
