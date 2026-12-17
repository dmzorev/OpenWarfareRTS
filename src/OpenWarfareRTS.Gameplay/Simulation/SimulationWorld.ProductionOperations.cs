using Frent;
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    public int TaskCount
    {
        get
        {
            ThrowIfDisposed();
            return _production.TaskCount(ExistingStorage);
        }
    }

    public void CopyTaskPoses(Span<TaskPose> destination)
    {
        ThrowIfDisposed();
        if (_failed) throw new InvalidOperationException("An interrupted world cannot publish a frame.");
        _production.CopyTaskPoses(destination, ExistingStorage);
    }

    bool IProductionWorld.TryGetEntity(EntityId id, out Entity entity) => TryGetEntity(id, out entity);
    Entity IProductionWorld.GetEntity(EntityId id) => _entityHandles[_indices[id]];
    bool IProductionWorld.IsConstructing(Entity actor) => IsConstructing(actor) || Offline(actor.Get<EntityIdentity>().Id);
    bool IProductionWorld.IsUpgrading(Entity actor) => IsUpgrading(actor);
    bool IProductionWorld.ProductEnabled(Entity actor, int product)
    {
        if (!TypeOf(actor).ProductEnabled(product, CompletedUpgrade(actor))) return false;
        if (!_mechanics.Buildings.HasRequirements) return true;
        var access = _economy.Access(actor.Get<OwnershipState>().Owner, ExistingStorage);
        return access.MissingBuilding(_buildRecipes[actor.Get<EntityIdentity>().Type, product].UnitType) == null;
    }
    GameplayConditions IProductionWorld.ReadConditions(UnitDefinition type, uint owner) => ReadConditions(type, owner);
    void IProductionWorld.RebuildMotionIndex() => RebuildMotionIndex();

    bool IProductionWorld.TryFindExitPlacement(Entity producer, int type, WorldPosition origin, int radius, out WorldPosition exit)
    {
        var position = producer.Get<Simulation.SpatialState>().Position;
        if (_mechanics.SpatialMovement) origin = origin with { Elevation = position.Elevation };
        return TryFindExitPlacement(type, origin, radius, out exit, TypeOf(producer), position);
    }
    void IProductionWorld.ClearExit(Entity producer, WorldPosition exit) => ClearExit(producer, exit);

    UnitDefinition IProductionWorld.TypeOf(Entity actor) => TypeOf(actor);
    int IProductionWorld.RotationOf(Entity actor) => RotationOf(actor);

    bool IProductionWorld.TryPlaceBuilding(int type, WorldPosition position, uint owner, int quarterTurns, out EntityId created)
    {
        created = default;
        var target = _types[type].WithRotation(quarterTurns);
        if (target.Footprint is not { } footprint || !SiteTerrainAllows(target, position)) return false;
        foreach (var id in _footprints)
        {
            var other = _entityHandles[_indices[id]];
            if (footprint.Overlaps(position, TypeOf(other).Footprint!, other.Get<SpatialState>().Position))
                return false;
        }
        if (!PrepareFootprint(target, position, out var grid)) return false;
        created = Spawn(type, position, owner, quarterTurns: quarterTurns);
        if (grid is not null) CommitGrid(grid);
        return true;
    }

    EntityId IProductionWorld.SpawnUnit(Entity producer, int type, WorldPosition position)
    {
        var id = Spawn(type, position, producer.Get<OwnershipState>().Owner);
        if (_types[type].Locomotor.Drive.HasValue)
            FaceDriveExit(_entityHandles[_indices[id]], producer.Get<SpatialState>().Position, position);
        return id;
    }

    bool IProductionWorld.TryProduceAircraft(Entity producer, int type, out EntityId created) => TryProduceAircraft(producer, type, out created);

    void IProductionWorld.PlayExitAnimation(EntityId actor, int animation, int duration) =>
        ApplyPresentation(_indices[actor], new(Tick, 0, 1, CommandKind.PlayAnimation, actor,
            Animation: animation, DurationTicks: duration, Track: AnimationTrack.Body));

    void IProductionWorld.IssueRallyOrder(EntityId actor, WorldPosition point, EntityId target)
    {
        int index = _indices[actor];
        var unit = _entityHandles[index];
        uint owner = unit.Get<OwnershipState>().Owner;
        if (target != default && TryGetEntity(target, out var destination) && IsOnMap(destination) && IsVisible(owner, target))
        {
            uint targetOwner = destination.Get<OwnershipState>().Owner;
            if (_transport?.CanBoardAtRally(unit, target) == true &&
                _orders.StartOrder(index, new(UnitActionKind.Enter, default, target))) return;
            if (targetOwner != 0)
            {
                var kind = AreAllied(owner, targetOwner) ? UnitActionKind.Defend : UnitActionKind.Attack;
                var position = destination.Get<SpatialState>().Position;
                if (_orders.StartOrder(index, new(kind, position, target))) return;
            }
        }
        _orders.IssueOrder(index, new(UnitActionKind.Move, point), false);
    }

    void IProductionWorld.Emit(WorldEvent value) => EmitEvent(value);
}
