using Frent;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly record struct FootprintOrientation(int QuarterTurns);

    private static int RotationOf(Frent.Entity actor) =>
        actor.Has<FootprintOrientation>() ? actor.Get<FootprintOrientation>().QuarterTurns : 0;

    private UnitDefinition TypeOf(Frent.Entity actor)
    {
        var type = _types[actor.Get<EntityIdentity>().Type];
        return type.Footprint is null ? type : type.WithRotation(RotationOf(actor));
    }

    private void CapturePreviousFacings()
    {
        if (ExistingStorage is null) return;
        lock (StorageGate)
        {
            foreach (var (presentation, combat) in ExistingStorage.Query<PresentationState, CombatState>())
            {
                ref var state = ref presentation.Value;
                state.PreviousBodyFacing = state.BodyFacing;
                state.PreviousWeaponFacing = state.WeaponFacing;
                foreach (ref var mount in combat.Value.Weapons.AsSpan()) mount.PreviousFacing = mount.Facing;
            }
        }
    }

    private int CountMoving()
    {
        int count = 0;
        if (CurrentOrbits?.Propulsion != null)
        {
            for (int i=0;i<Count;i++)
            {
                var actor = _entityHandles[i];
                if (IsOnMap(actor) && (actor.Get<MotionState>().Moving ||
                    Systems(actor.Get<EntityIdentity>().Id)?.Motor?.Moving == true)) count++;
            }
            return count;
        }
        if (ExistingStorage is not null)
            lock (StorageGate)
            {
                foreach (ref var motion in ExistingStorage.Query<MotionState>()) if (motion.Moving) count++;
            }
        return count;
    }

    private int CountWeapons()
    {
        int count = 0;
        if (ExistingStorage is not null)
            lock (StorageGate)
            {
                foreach (ref var combat in ExistingStorage.Query<CombatState>()) count += combat.Weapons.Length;
            }
        return count;
    }

    private void UpdateDirectMovement()
    {
        if (CurrentOrbits is not { Propulsion: not null } field)
        {
            _groundMovement.StepDirect(ExistingStorage, SpeedPerTick, _mechanics.SpatialMovement, Width, Depth);
            return;
        }
        for (int i=0;i<Count;i++)
        {
            var actor = _entityHandles[i];
            if (!IsOnMap(actor) || Systems(actor.Get<EntityIdentity>().Id) is not { Motor: { } motor, Autonomous: false }) continue;
            ref var motion = ref actor.Get<MotionState>();
            if (!motion.Moving && !motor.Moving) continue;
            ref var spatial = ref actor.Get<SpatialState>();
            ref var orders = ref actor.Get<OrderState>();
            // Stop and Hold are issued as TryMove(current position). They have
            // no return point, unlike an explicit Move to that same coordinate.
            if (orders.ActiveOrder.Kind is UnitActionKind.Stop or UnitActionKind.HoldPosition)
                motion.Moving = false;
            bool through = orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.Move &&
                orders.PendingOrders is { Count: > 0 } queue && queue.Peek().Kind == UnitActionKind.Move;
            spatial.Position = motor.Step(field,spatial.Position,motion.Moving ? motion.Target : null,
                through,Width,Depth,out bool arrived);
            if (arrived) motion.Moving = false;
            if (!motion.Moving) motion.Target = spatial.Position;
        }
    }
}
