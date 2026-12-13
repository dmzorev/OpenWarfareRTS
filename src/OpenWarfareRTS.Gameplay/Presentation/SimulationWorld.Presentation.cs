using Frent;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private OrderGuide? ReadOrderGuide(Entity entity, EntityId id, in OrderState orders, WorldPosition movementTarget, SupplyPose supply)
    {
        if (orders.HasOrder)
        {
            var order = orders.ActiveOrder;
            var target = order.Target;
            bool ordinaryMove = order.Kind == UnitActionKind.Move && !order.GlobalRoute &&
                (_journeys.Count == 0 || !_journeys.ContainsKey(id.Value));
            var position = ordinaryMove ? movementTarget : order.Position;
            if (order.Kind is UnitActionKind.ReturnToBase or UnitActionKind.Land)
            {
                var flight = entity.Get<FlightState>();
                if (order.Kind == UnitActionKind.ReturnToBase && target == default) target = flight.Base;
                if (order.Kind == UnitActionKind.Land && target == default) position = flight.LandingPoint;
            }
            return GuideFor(order with { Position = position, Target = target }, orders.OrderStarted);
        }
        if (supply.Automatic)
        {
            // Mine and Depot are optional player assignments. Station is the current leg, including automatic choices.
            var target = supply.Station != default ? supply.Station :
                entity.Get<TruckState>().Returning ? supply.Depot : supply.Mine;
            if (target != default)
                return new OrderGuide(UnitActionKind.Ability, orders.OrderStarted, default, target);
        }
        return null;
    }

    private static OrderGuide? GuideFor(in UnitOrder order, long startedTick = 0) =>
        order.Target != default || order.ContactId != 0 || order.Kind is UnitActionKind.Move or UnitActionKind.AttackMove or
            UnitActionKind.ForceFire or UnitActionKind.Defend or UnitActionKind.Patrol or UnitActionKind.UnloadAt or
            UnitActionKind.Land or UnitActionKind.Ability
            ? new OrderGuide(order.Kind, startedTick, order.Position, order.Target, order.Ability, order.ContactId, order.Cohort) : null;

    private static void CopyPendingOrderGuides(EntityId id, in OrderState orders, OrderGuide? active, FrameExchange.OrderGuideBuffer guides)
    {
        int start = guides.Count;
        if (orders.PendingOrders is { Count: > 0 } queue)
        {
            if (active is null && orders.HasOrder && orders.ActiveOrder.Kind == UnitActionKind.ReturnToBase)
                guides.Add(null);
            int remaining = queue.Count;
            foreach (var order in queue)
            {
                if (GuideFor(order) is { } guide) guides.Add(guide);
                else if (order.Kind == UnitActionKind.ReturnToBase) guides.Add(null);
                // A patrol yields to another queued order on reaching its first waypoint.
                if (--remaining == 0 && order.PatrolRoute is { Count: > 1 } route)
                    for (int i = 1; i < route.Count; i++)
                        guides.Add(new OrderGuide(UnitActionKind.Patrol, 0, route[i]));
            }
        }
        else if (orders.HasOrder && orders.ActiveOrder.PatrolRoute is { Count: > 1 } route)
        {
            int current = orders.ActiveOrder.PatrolPoint;
            for (int i = 1; i < route.Count; i++)
                guides.Add(new OrderGuide(UnitActionKind.Patrol, 0, route[(current + i) % route.Count]));
        }
        guides.Finish(id, start);
    }

    private void ApplyPresentation(int index, WorldCommand command)
    {
        ref var entity = ref _entityHandles[index];
        var entityIdentity = entity.Get<EntityIdentity>();
        ref var entityPresentation = ref entity.Get<PresentationState>();
        var type = _types[entityIdentity.Type];
        if (command.Kind is CommandKind.SetVisualStates or CommandKind.ToggleVisualState)
        {
            if ((command.States & ~type.AllowedStateMask) != 0) { Reject(); return; }
            entityPresentation.VisualStates = command.Kind == CommandKind.ToggleVisualState ? entityPresentation.VisualStates ^ command.States : command.States;
        }
        else if (command.Kind == CommandKind.PlayAnimation)
        {
            if ((uint)command.Animation >= (uint)type.Animations.Count) { Reject(); return; }
            var playback = new AnimationPlayback(command.Animation, Tick, command.DurationTicks);
            if (command.Track == AnimationTrack.Body) { entityPresentation.BodyAnimation = playback; entityPresentation.BodyAnimationOverride = true; }
            else entityPresentation.WeaponAnimation = playback;
            EmitEvent(new(Tick, WorldEventKind.AnimationPlayed, entityIdentity.Id, entity.Get<SpatialState>().Position, entityIdentity.Type,
                command.Animation, command.DurationTicks, command.Track));
        }
        else if (command.Kind == CommandKind.Aim)
        {
            if (command.TargetEntity.Value != 0 && !_indices.ContainsKey(command.TargetEntity))
            { EmitEvent(new(Tick, WorldEventKind.MissingEntity, command.TargetEntity)); return; }
            entityPresentation.HasAim = true; entityPresentation.AimPoint = command.Position; entityPresentation.AimEntity = command.TargetEntity;
        }
        else { entityPresentation.HasAim = false; entityPresentation.AimEntity = default; entityPresentation.AimPoint = default; }
        void Reject() => EmitEvent(new(Tick, WorldEventKind.InvalidPresentation, command.Entity));
    }

    private void UpdatePresentation()
    {
        if (ExistingStorage is null) return;
        lock (StorageGate)
        {
            foreach (var (presentation, combat, motion, position, definition) in
                ExistingStorage.Query<PresentationState, CombatState, MotionState, SpatialState, EntityDefinition>())
            {
                ref var entityPresentation = ref presentation.Value;
                ref var entityCombat = ref combat.Value;
                ref var entityMotion = ref motion.Value;
                ref var spatial = ref position.Value;
                var type = definition.Value.Presentation!;
                int dx = spatial.Position.X - spatial.Previous.X, dy = spatial.Position.Y - spatial.Previous.Y;
                if (definition.Value.Flight is null && definition.Value.Spatial!.Locomotor.Drive is null && (dx != 0 || dy != 0))
                    entityPresentation.BodyFacing = TurnBody(entityPresentation.BodyFacing, new(dx, dy), definition.Value.Spatial!.TurnRate);
                if (entityPresentation.BodyAnimationOverride && !entityPresentation.BodyAnimation.IsActive(Tick)) entityPresentation.BodyAnimationOverride = false;
                if (!entityPresentation.BodyAnimationOverride)
                {
                    bool moved = dx != 0 || dy != 0 || _mechanics.SpatialMovement && spatial.Position.Elevation != spatial.Previous.Elevation;
                    int animation = moved && type.MoveAnimation >= 0 ? type.MoveAnimation : type.IdleAnimation;
                    if (entityPresentation.BodyAnimation.Animation != animation || entityPresentation.BodyAnimation.DurationTicks != 0)
                        entityPresentation.BodyAnimation = new(animation, Tick, 0);
                }
                if (!entityPresentation.WeaponAnimation.IsActive(Tick)) entityPresentation.WeaponAnimation = AnimationPlayback.None;
                var aim = entityMotion.Target;
                if (entityPresentation.HasAim)
                {
                    if (entityPresentation.AimEntity.Value != 0)
                    {
                        if (_indices.TryGetValue(entityPresentation.AimEntity, out int target)) aim = DisplayAimPoint(target, spatial.Position);
                        else { entityPresentation.HasAim = false; entityPresentation.AimEntity = default; entityPresentation.AimPoint = default; }
                    }
                    else aim = entityPresentation.AimPoint;
                }
                if (entityPresentation.HasAim || entityMotion.Moving)
                {
                    dx = aim.X - spatial.Position.X; dy = aim.Y - spatial.Position.Y;
                    if (dx != 0 || dy != 0) entityPresentation.WeaponFacing = new(dx, dy);
                }
                else entityPresentation.WeaponFacing = entityPresentation.BodyFacing;
                var mounts = definition.Value.Armament?.Weapons;
                bool aimed = false;
                for (int i = 0; i < entityCombat.Weapons.Length; i++)
                {
                    ref var mount = ref entityCombat.Weapons[i];
                    if (mount.Aiming)
                    {
                        if (!aimed && (mount.Target == default || mounts![i].TurnRate != 0))
                        { entityPresentation.WeaponFacing = mount.Facing; aimed = true; }
                    }
                    else if (mounts![i].TurnRate == 0) mount.Facing = entityPresentation.WeaponFacing;
                    else
                    {
                        if (mount.Facing != entityPresentation.BodyFacing)
                            mount.Facing = TurnBody(mount.Facing, entityPresentation.BodyFacing, mounts[i].TurnRate);
                        if (i == 0) entityPresentation.WeaponFacing = mount.Facing;
                    }
                }
            }
        }
    }

    private static FacingDirection TurnBody(FacingDirection current, FacingDirection course, int turnRate)
    {
        if (turnRate == 0) return course;
        int heading = AirMovement.Heading(current.X, current.Y);
        int desired = AirMovement.Heading(course.X, course.Y);
        return AirMovement.Direction(AirMovement.Turn(heading, desired, turnRate));
    }

    private static void WritePresentation(BinaryWriter writer, Frent.Entity entity)
    {
        ref var entityOwnership = ref entity.Get<OwnershipState>();
        ref var entityPresentation = ref entity.Get<PresentationState>();
        writer.Write(entityOwnership.Owner); writer.Write(entityPresentation.VisualStates);
        writer.Write(entityPresentation.BodyFacing.X); writer.Write(entityPresentation.BodyFacing.Y);
        writer.Write(entityPresentation.WeaponFacing.X); writer.Write(entityPresentation.WeaponFacing.Y);
        Write(entityPresentation.BodyAnimation); Write(entityPresentation.WeaponAnimation); writer.Write(entityPresentation.BodyAnimationOverride);
        writer.Write(entityPresentation.HasAim); writer.Write(entityPresentation.AimEntity.Value); writer.Write(entityPresentation.AimPoint.X); writer.Write(entityPresentation.AimPoint.Y);
        void Write(AnimationPlayback value) { writer.Write(value.Animation); writer.Write(value.StartTick); writer.Write(value.DurationTicks); }
    }
}
