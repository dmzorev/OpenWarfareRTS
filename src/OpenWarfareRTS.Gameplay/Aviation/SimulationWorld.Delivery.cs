using Frent;
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

// The order owns the load until Produced. Its stable id distinguishes an outgoing
// empty aircraft from the next arrival, even when both orders are identical.
internal sealed class DeliveryFlight
{
    internal EntityId Terminal;
    internal long Order;
    internal int Queue, Duration, Time, Heading;
    internal WorldPosition Origin, Pad;

    internal static WorldPosition Nearest(WorldPosition p, int width, int depth)
    {
        int distance = Math.Min(Math.Min(p.X, width - p.X), Math.Min(p.Y, depth - p.Y));
        if (p.Y == distance) return p with { Y = 0 };
        if (width - p.X == distance) return p with { X = width };
        if (depth - p.Y == distance) return p with { Y = depth };
        return p with { X = 0 };
    }

    internal void Write(BinaryWriter w)
    {
        w.Write(Terminal.Value); w.Write(Order); w.Write(Queue);
        w.Write(Duration); w.Write(Time); w.Write(Heading);
        w.Write(Origin.X); w.Write(Origin.Y); w.Write(Origin.Elevation);
        w.Write(Pad.X); w.Write(Pad.Y); w.Write(Pad.Elevation);
    }
}

public sealed partial class SimulationWorld
{
    void IProductionWorld.DispatchAircraft(EntityId terminal, int queue, long order, int carrier, int duration)
    {
        var host = _entityHandles[_indices[terminal]];
        var pad = host.Get<SpatialState>().Position;
        uint owner = host.Get<OwnershipState>().Owner;
        var type = _types[carrier];
        var edge = DeliveryFlight.Nearest(pad, Width, Depth);
        var body = type.Body;
        var origin = new WorldPosition(Math.Clamp(edge.X, body.HalfWidth, Width - body.HalfWidth),
            Math.Clamp(edge.Y, body.HalfHeight, Depth - body.HalfHeight));
        InitializeFlightTerrain();
        origin = origin with { Elevation = Math.Max(FlightCruiseAt(origin, type), pad.Elevation + type.Flight!.CruiseAltitude) };
        int heading = AirMovement.Heading(pad.X - edge.X, pad.Y - edge.Y);
        var route = new DeliveryFlight { Terminal = terminal, Queue = queue, Order = order, Pad = pad,
            Origin = origin, Heading = RotationOf(host) * 256, Duration = duration, Time = -duration };
        var id = Spawn(carrier, origin, owner, initialize: actor =>
        {
            var flight = actor.Get<FlightState>();
            flight.Delivery = route;
            FaceFlight(actor, flight, heading);
            actor.Get<PresentationState>().PreviousBodyFacing = AirMovement.Direction(heading);
        });
        EmitEvent(new(Tick, WorldEventKind.Spawned, id, origin, carrier, Owner: owner));
    }

    // Fixed point smoothstep. All poses, including target altitude and orientation,
    // belong to the simulation before sensors and combat run.
    private static int EaseDelivery(int from, int to, int step, int length)
    {
        long t = Math.Clamp(step, 0, length);
        return from + (int)((long)(to - from) * t * t * (3 * length - 2 * t) / ((long)length * length * length));
    }

    private void FlyDelivery(Entity actor, FlightState flight, DeliveryFlight trip)
    {
        var type = TypeOf(actor);
        var spec = type.Flight!;
        var pos = actor.Get<SpatialState>().Position;
        var pad = trip.Pad;
        WorldPosition next;
        if (trip.Time <= 0 && TryGetEntity(trip.Terminal, out var host) && host.Has<ProducerState>() &&
            host.Get<ProducerState>().Queues[trip.Queue] is [var head, ..] && head.Id == trip.Order)
        {
            // This movement precedes the production phase by one tick.
            int build = _buildRecipes[host.Get<EntityIdentity>().Type, head.Product].Build.Ticks;
            trip.Time = Math.Min(0, head.Progress + 1 - build - trip.Duration);
            int remaining = -trip.Time;
            // Blend constant-speed cruise into linear braking over 50 ticks.
            int horizontal = Math.Max(0, remaining - 150);
            long weight = horizontal < 50 ? horizontal * horizontal : 100L * (horizontal - 25);
            long total = 100L * (trip.Duration - 175);
            int Along(int a, int b) => b + (int)((a - (long)b) * weight / total);
            int hover = pad.Elevation + spec.CruiseAltitude;
            next = new(Along(trip.Origin.X, pad.X), Along(trip.Origin.Y, pad.Y),
                EaseDelivery(pad.Elevation, hover, remaining - 98, 52));
            if (horizontal > 0) next = FollowFlightRelief(pos, next, type);
            if (remaining <= 205)
            {
                int entry = AirMovement.Heading(pad.X - trip.Origin.X, pad.Y - trip.Origin.Y);
                int arc = ((trip.Heading - entry + 512) & 1023) - 512;
                int desired = EaseDelivery(entry, entry + arc, 205 - remaining, 55);
                FaceFlight(actor, flight, AirMovement.Turn(flight.Heading, desired, spec.TurnRate));
            }
            flight.Phase = horizontal > 0 ? FlightPhase.Approaching :
                remaining > 98 ? FlightPhase.Landing : FlightPhase.Landed;
        }
        else
        {
            // Cancellation, capture or terminal loss must not teleport the aircraft to the pad.
            if (trip.Time <= 0)
            {
                trip.Origin = pos;
                // An aborted cruise never reaches the ring or opens the ramp.
                trip.Time = trip.Time < -150 ? 101 : trip.Time < -96 ? 30 : 0;
            }
            int t = ++trip.Time;
            int rise = Math.Max(trip.Origin.Elevation, pad.Elevation + spec.CruiseAltitude);
            next = pos with { Elevation = EaseDelivery(trip.Origin.Elevation, rise, t - 30, 55) };
            flight.Phase = t <= 30 ? FlightPhase.Landed : FlightPhase.TakingOff;
            if (t > 80)
            {
                flight.Phase = FlightPhase.Flying;
                flight.Speed = Math.Min(spec.Speed, flight.Speed + spec.Acceleration);
                var dir = AirMovement.Direction(flight.Heading);
                next = next with { X = pos.X + (int)((long)dir.X * flight.Speed / 65536),
                    Y = pos.Y + (int)((long)dir.Y * flight.Speed / 65536) };
                if (next.X < type.Body.HalfWidth || next.Y < type.Body.HalfHeight ||
                    next.X > Width - type.Body.HalfWidth || next.Y > Depth - type.Body.HalfHeight)
                {
                    DestroyIndex(_indices[actor.Get<EntityIdentity>().Id], wreck: false);
                    return;
                }
                next = FollowFlightRelief(pos, next, type);
            }
        }
        actor.Get<SpatialState>().Position = next;
        actor.Get<MotionState>().Moving = next != pos;
    }
}
