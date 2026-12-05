using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private bool UpdateWithdrawal(int index, int target, WeaponDefinition weapon, bool started, WorldPosition? ground = null)
    {
        var actor = _entityHandles[index];
        var identity = actor.Get<EntityIdentity>();
        var motion = actor.Get<MotionState>();
        bool recheck = started || (Tick + identity.Id.Value) % 4 == 0;
        if (!recheck) return motion.Moving && actor.Get<OrderState>().OrderPhase == OrderPhase.Withdrawing;

        var origin = actor.Get<SpatialState>().Position;
        var body = TypeOf(actor).Body;
        if (2 * body.HalfWidth > Width || 2 * body.HalfHeight > Depth) return false;
        EnsureMotionIndex();
        if (motion.Moving && actor.Get<OrderState>().OrderPhase == OrderPhase.Withdrawing && CanFireFrom(motion.Target))
            return true;
        if (!BelowMinimum(origin)) return false;

        var aim = ground ?? AimPoint(index, target);
        return GroundMovement.TryWithdrawal(origin, aim, ground ?? _entityHandles[target].Get<SpatialState>().Position, body,
            Width, Depth, (point, height) => GroundPosition(point, height), BelowMinimum,
            point => CanFireFrom(point) && SetTarget(index, point));

        bool BelowMinimum(WorldPosition point)
        {
            if (ground is not { } goal)
                return weapon.BelowMinimum(WeaponDistance(index, target, weapon, out _, out _, out _, out _, point));
            ContactInRange(index, goal, weapon, out bool tooClose, point);
            return tooClose;
        }
        bool CanFireFrom(WorldPosition point) =>
            StopAllowed(identity.Type, point) &&
            (ground is { } goal ? ContactInRange(index, goal, weapon, out _, point) :
                InWeaponRange(index, target, weapon.Range, weapon, out _, point)) &&
            (_motion ?? _combatIndex)?.ClearPlacement(point, out _, body, identity.Id) != false &&
            (_navigation is null || CanReach(identity.Type, origin, point, StepCancellation));
    }
}
