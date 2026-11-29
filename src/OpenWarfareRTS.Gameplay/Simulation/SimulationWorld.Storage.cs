using Frent;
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
        if (ExistingStorage is null) return;
        lock (StorageGate)
        {
            foreach (var (spatial, motion, identity) in ExistingStorage.Query<SpatialState, MotionState, EntityIdentity>())
                _groundMovement.StepDirect(ref spatial.Value, ref motion.Value, identity.Value.Type, SpeedPerTick, _mechanics.SpatialMovement);
        }
    }
}
