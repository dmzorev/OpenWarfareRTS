using Frent;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private enum SortiePhase { Ready, AttackPass, ExitPass, Returning, Reloading }

    private sealed class EscortSortie
    {
        public SortiePhase Phase;
        public long OrderTick, ReadyTick;
        public WorldPosition Exit;
    }

    private readonly Dictionary<EntityId, EscortSortie> _escortSorties = new();

    private void UpdateEscortSortie(int index, Entity controller, UnitDefinition droneType, EscortSortie sortie, WorldPosition patrol)
    {
        var drone = _entityHandles[index];
        var position = drone.Get<SpatialState>().Position;
        var flight = drone.Get<FlightState>();
        ref var droneOrders = ref drone.Get<OrderState>();
        var goal = patrol;
        var anchor = controller.Get<SpatialState>().Position;
        var servicePoint = ClampEscortPoint(anchor with { X = anchor.X - 768 }, droneType);
        droneOrders.CombatTarget = default;
        var attack = EscortAttackTarget(controller, index, droneType.Weapon!, out int victim);
        long orderTick = controller.Get<OrderState>().OrderStarted;
        if (sortie.Phase is SortiePhase.AttackPass or SortiePhase.ExitPass && (attack == default || sortie.OrderTick != orderTick))
            sortie.Phase = SortiePhase.Returning;
        if (sortie.Phase == SortiePhase.Returning && DistanceSquared(position, servicePoint) <= 512L * 512)
        {
            sortie.Phase = SortiePhase.Reloading;
            sortie.ReadyTick = Tick + TypeOf(controller).DroneEscort!.ReloadTicks;
        }
        if (sortie.Phase == SortiePhase.Reloading)
        {
            if (DistanceSquared(position, servicePoint) > 1024L * 1024) sortie.Phase = SortiePhase.Returning;
            else if (Tick >= sortie.ReadyTick)
            {
                sortie.Phase = SortiePhase.Ready;
                flight.Ammo = droneType.Flight!.Ammo;
            }
        }
        if (sortie.Phase == SortiePhase.Ready && attack != default && sortie.OrderTick != orderTick)
        {
            sortie.OrderTick = orderTick;
            sortie.Phase = SortiePhase.AttackPass;
        }
        if (sortie.Phase == SortiePhase.ExitPass && DistanceSquared(position, sortie.Exit) <= 384L * 384)
            sortie.Phase = SortiePhase.AttackPass;
        if (sortie.Phase == SortiePhase.AttackPass)
        {
            droneOrders.CombatTarget = attack;
            goal = _entityHandles[victim].Get<SpatialState>().Position;
        }
        else if (sortie.Phase == SortiePhase.ExitPass) goal = sortie.Exit;
        else if (sortie.Phase is SortiePhase.Returning or SortiePhase.Reloading) goal = servicePoint;
        MoveEscort(index, goal, sortie.Phase == SortiePhase.AttackPass);
    }

    private void EscortGrenadeReleased(EntityId droneId, WorldPosition target, WorldPosition position, int remaining)
    {
        var sortie = _escortSorties[droneId];
        if (remaining == 0) { sortie.Phase = SortiePhase.Returning; return; }
        var type = TypeOf(_entityHandles[_indices[droneId]]);
        int heading = AirMovement.Heading((long)target.X - position.X, (long)target.Y - position.Y);
        var exit = Exit(heading + 96);
        if (DistanceSquared(exit, target) < 3072L * 3072) exit = Exit(heading - 256);
        if (DistanceSquared(exit, target) < 3072L * 3072) exit = Exit(heading + 256);
        if (DistanceSquared(exit, target) < 3072L * 3072) exit = Exit(heading + 512);
        sortie.Exit = exit;
        sortie.Phase = SortiePhase.ExitPass;

        WorldPosition Exit(int direction)
        {
            var vector = AirMovement.Direction(direction);
            return ClampEscortPoint(target with { X = target.X + vector.X / 16, Y = target.Y + vector.Y / 16 }, type);
        }
    }

    private void WriteEscortSorties(BinaryWriter writer)
    {
        writer.Write(_escortSorties.Count);
        foreach (var (drone, sortie) in _escortSorties.OrderBy(pair => pair.Key.Value))
        {
            writer.Write(drone.Value); writer.Write((int)sortie.Phase);
            writer.Write(sortie.OrderTick); writer.Write(sortie.ReadyTick);
            writer.Write(sortie.Exit.X); writer.Write(sortie.Exit.Y); writer.Write(sortie.Exit.Elevation);
        }
    }

    private void RestoreEscortSorties(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        int expected = _droneControllers.Values.Count(link => TypeOf(_entityHandles[_indices[link.Controller]]).DroneEscort!.ReloadTicks != 0);
        if (count != expected) throw new InvalidDataException("Invalid drone sortie count.");
        uint previous = 0;
        for (int i = 0; i < count; i++)
        {
            var id = new EntityId(reader.ReadUInt32());
            var phase = (SortiePhase)reader.ReadInt32();
            long order = reader.ReadInt64(), ready = reader.ReadInt64();
            var exit = new WorldPosition(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            if (id.Value <= previous || !Enum.IsDefined(phase) || order < 0 || order > Tick || ready < 0 || ready > Tick + 1000000 ||
                !_droneControllers.TryGetValue(id, out var link) || TypeOf(_entityHandles[_indices[link.Controller]]).DroneEscort!.ReloadTicks == 0 ||
                !_escortSorties.TryAdd(id, new() { Phase = phase, OrderTick = order, ReadyTick = ready, Exit = exit }))
                throw new InvalidDataException("Invalid drone sortie state.");
            previous = id.Value;
        }
    }
}
