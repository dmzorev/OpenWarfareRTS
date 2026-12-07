using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private void UpdateTerrainSeeker(int index, WeaponDefinition weapon)
    {
        var actor = _entityHandles[index];
        ref var orders = ref actor.Get<OrderState>();
        int target;
        if (orders.CombatTarget != default)
        {
            if (!ValidTarget(index, orders.CombatTarget, weapon, out target) ||
                !InGuardRange(index, target, weapon.AcquireRange, weapon, out _))
            {
                orders.CombatTarget = default;
                Halt(index);
                return;
            }
        }
        else
        {
            target = AcquireWeaponTarget(index, weapon, weapon.AcquireRange, guard: true);
            if (target < 0) return;
            orders.CombatTarget = _entityHandles[target].Get<EntityIdentity>().Id;
        }

        if (InWeaponRange(index, target, weapon.Range, weapon)) Halt(index);
        else if (!actor.Get<MotionState>().Moving || (Tick + actor.Get<EntityIdentity>().Id.Value) % 4 == 0)
            SetTarget(index, TargetContact(target, actor.Get<SpatialState>().Position), preservePursuitRoute: true);
    }
}
