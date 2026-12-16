using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private bool CanUseCustomAction(Entity entity) => IsOnMap(entity) && !IsConstructing(entity) &&
        !UpgradeImmobilizes(entity) && !IsTransformationLocked(entity) &&
        TypeOf(entity).TerrainSeeker == null && !_droneControllers.ContainsKey(entity.Get<EntityIdentity>().Id);

    private ulong ReadyActions(Entity entity, EntityIdentity identity)
    {
        if (_mechanics.UnitCommands is not { } commands) return 0;
        var entries = commands.ForType(identity.Type);
        if (entries.IsEmpty || !CanUseCustomAction(entity)) return 0;
        ulong mask = 0;
        for (int i = 0; i < entries.Length; i++)
            if (_unitTraits!.TryGet<IUnitTrait>(identity.Id, entries[i].TraitKey, out var trait) && entries[i].Ready(trait, Tick))
                mask |= 1UL << i;
        return mask;
    }

    private void ApplyCustomAction(WorldCommand input)
    {
        UnitActor? target = null;
        var destination = input.Position;
        if (input.TargetEntity != default)
        {
            if (!TryGetEntity(input.TargetEntity, out var other) || !IsOnMap(other))
            {
                RejectAction(input.Entity, input.Issuer);
                return;
            }
            target = new(input.TargetEntity, other.Get<EntityIdentity>().Type, other.Get<OwnershipState>().Owner);
            destination = other.Get<SpatialState>().Position;
        }
        foreach (int index in _orders.Recipients(input))
        {
            var entity = _entityHandles[index];
            var identity = entity.Get<EntityIdentity>();
            if (!TryApplyCustom(index, entity, identity, input, destination, target)) RejectAction(identity.Id, input.Issuer);
        }
    }

    private bool TryApplyCustom(int index, Entity entity, EntityIdentity identity, WorldCommand input,
        WorldPosition destination, UnitActor? target)
    {
        if (_mechanics.UnitCommands is not { } commands || !CanUseCustomAction(entity)) return false;
        var entries = commands.ForType(identity.Type);
        for (int slot = 0; slot < entries.Length; slot++)
        {
            var command = entries[slot];
            if (command.Id != input.Action) continue;
            if (!command.Accepts(input.Position, input.TargetEntity)) return false;
            if (command.IsOrder)
            {
                _orders.IssueOrder(index, new(UnitActionKind.Custom, input.Position, input.TargetEntity, Ability: slot), input.Queued);
                return true;
            }
            if (input.Queued || !_unitTraits!.TryGet<IUnitTrait>(identity.Id, command.TraitKey, out var trait) ||
                !command.Ready(trait, Tick)) return false;
            var self = new UnitActor(identity.Id, identity.Type, entity.Get<OwnershipState>().Owner);
            return command.Execute!(trait, new(this, self, entity.Get<SpatialState>().Position, destination, target));
        }
        return false;
    }
}
