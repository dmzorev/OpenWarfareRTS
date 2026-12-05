using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Construction;
namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private NavigationGrid? _baseGrid;
    // Derived index of immobile stamps; packed entity storage never defines their priority.
    private readonly SortedSet<EntityId> _footprints = new(Comparer<EntityId>.Create((a, b) => a.Value.CompareTo(b.Value)));
    private readonly Dictionary<int, CellOverride> _cellOverrides = new();

    private bool FootprintFits(FootprintDefinition footprint, WorldPosition position)
    {
        int left = position.X - footprint.HalfWidth, top = position.Y - footprint.HalfHeight;
        if (left < 0 || top < 0 || position.X + footprint.HalfWidth > Width || position.Y + footprint.HalfHeight > Depth) return false;
        if (FootprintOverBridge(footprint, position)) return false;
        return _baseGrid is null || left % _baseGrid.CellSize == 0 && top % _baseGrid.CellSize == 0 && footprint.CellSize % _baseGrid.CellSize == 0;
    }
    private bool InitialMapFootprintClear(FootprintDefinition footprint, WorldPosition position)
    {
        var nearby = new List<EntityId>();
        _motion!.Query(position, position, Math.Max(footprint.HalfWidth, footprint.HalfHeight), nearby);
        foreach (var id in nearby)
        {
            var other = _entityHandles[_indices[id]];
            if (TypeOf(other).Footprint is { } existing &&
                ConstructionGeometry.Overlaps(footprint, position, existing, other.Get<SpatialState>().Position))
                return false;
        }
        return true;
    }
    private NavigationGrid ComposeFootprints(NavigationGrid basis, FootprintDefinition? extra = null, WorldPosition position = default,
        EntityId exclude = default, bool lower = false)
    {
        _cellOverrides.Clear();
        StampBridgeDecks(_cellOverrides, lower ? _underpassBridge : default);
        foreach (var id in _footprints)
        {
            if (id == exclude) continue;
            ref var entity = ref _entityHandles[_indices[id]];
            Stamp(TypeOf(entity).Footprint!, entity.Get<SpatialState>().Position);
        }
        if (extra is not null) Stamp(extra, position);
        return basis.Compose(_cellOverrides, (lower ? _underpassNavigation : _navigation)!.Grid);
        void Stamp(FootprintDefinition footprint, WorldPosition center)
        {
            foreach (var cell in footprint.Cells)
            {
                var box = footprint.Bounds(cell, center); var next = cell.Navigation;
                for (int y = box.MinY / basis.CellSize; y < box.MaxY / basis.CellSize; y++)
                    for (int x = box.MinX / basis.CellSize; x < box.MaxX / basis.CellSize; x++)
                    {
                        int index = y * basis.Width + x; _cellOverrides.TryGetValue(index, out var lower);
                        _cellOverrides[index] = new(next.Traverse ?? lower.Traverse, next.CanStop ?? lower.CanStop, next.Terrain ?? lower.Terrain);
                    }
            }
        }
    }
    private bool SafeGrid(NavigationGrid candidate, out EntityId occupant, EntityId exclude = default, NavigationGrid? lower = null)
    {
        occupant = default;
        for (int i = 0; i < Count; i++)
        {
            ref var entity = ref _entityHandles[i];
            ref var entitySpatial = ref entity.Get<SpatialState>();
            var entityIdentity = entity.Get<EntityIdentity>();
            ref var entityMotion = ref entity.Get<MotionState>();
            var type = _types[entityIdentity.Type]; if (entityIdentity.Id == exclude || type.Footprint is not null || !IsOnMap(entity)) continue;
            var movementGrid = OnLowerSurface(entitySpatial.Position) ? lower ?? _underpassNavigation!.Grid : candidate;
            if (IsAircraft(entity))
            {
                if (GroundContact(entity) && !TerrainGeometry.Clear(candidate, entitySpatial.Position, entitySpatial.Position, type.Body, type.Locomotor) &&
                    TerrainGeometry.Clear(_navigation!.Grid, entitySpatial.Position, entitySpatial.Position, type.Body, type.Locomotor) &&
                    (occupant.Value == 0 || entityIdentity.Id.Value < occupant.Value)) occupant = entityIdentity.Id;
                continue;
            }
            bool clear = TerrainGeometry.Clear(movementGrid, entitySpatial.Position, entitySpatial.Position, type.Body, type.Locomotor);
            bool newNoStop = !TerrainGeometry.CanStop(movementGrid, entitySpatial.Position, type.Body, type.Locomotor) &&
                TerrainGeometry.CanStop(GroundGrid(entitySpatial.Position), entitySpatial.Position, type.Body, type.Locomotor) && !entityMotion.Moving;
            if ((!clear || newNoStop) && (occupant.Value == 0 || entityIdentity.Id.Value < occupant.Value)) occupant = entityIdentity.Id;
        }
        return occupant.Value == 0;
    }
    private bool PrepareFootprint(UnitDefinition type, WorldPosition position, out NavigationGrid? candidate)
    {
        candidate = null; var footprint = type.Footprint;
        if (footprint is null) return true;
        if (!FootprintFits(footprint, position)) return false;
        if (_baseGrid is null) return true;
        candidate = ComposeFootprints(_baseGrid, footprint, position);
        var lower = _underpassBase is null ? null : ComposeFootprints(_underpassBase, footprint, position, lower: true);
        return SafeGrid(candidate, out _, lower: lower);
    }
    private void CommitGrid(NavigationGrid candidate, bool bridgeChanged = false, HashSet<EntityId>? collapseVictims = null)
    {
        RefreshUnderpassGrid();
        if (ReferenceEquals(candidate, _navigation!.Grid)) return;
        _navigation.UpdateGrid(candidate);
        _groundMovement.InvalidateGroupTranslation();
        // Local paths and exact destinations are also invalidated, not only shared global fields.
        for (int i = 0; i < Count; i++)
        {
            ref var entity = ref _entityHandles[i];
            ref var entitySpatial = ref entity.Get<SpatialState>();
            var entityIdentity = entity.Get<EntityIdentity>();
            if (collapseVictims?.Contains(entityIdentity.Id) == true) continue;
            ref var entityMotion = ref entity.Get<MotionState>();
            ref var entityOrders = ref entity.Get<OrderState>();
            GroundMovement.ClearLocalDetour(entity);
            var type = _types[entityIdentity.Type]; if (type.Footprint is not null || !IsOnMap(entity) || IsAircraft(entity)) continue;
            bool wasStranded = GroundMovement.IsStranded(entity);
            bool stranded = !TerrainGeometry.Clear(GroundGrid(entitySpatial.Position), entitySpatial.Position, entitySpatial.Position, type.Body, type.Locomotor);
            GroundMovement.SetStranded(entity, stranded);
            if (stranded)
            {
                entityMotion.Moving = false; entityOrders.OrderPhase = OrderPhase.Waiting;
                if (!wasStranded) EmitEvent(new(Tick, WorldEventKind.TerrainStranded, entityIdentity.Id, entitySpatial.Position, entityIdentity.Type));
            }
            else if (entityOrders.HasOrder && entityOrders.ActiveOrder.GlobalRoute)
                entityOrders.OrderPhase = OrderPhase.Waiting;
            else if (_bridgeDecks.Count != 0 && !_journeys.ContainsKey(entityIdentity.Id.Value) && entityOrders.HasOrder && entityOrders.CombatTarget == default &&
                (bridgeChanged && entityMotion.Moving || entityOrders.OrderPhase == OrderPhase.Waiting) &&
                entityOrders.ActiveOrder.Kind is UnitActionKind.Move or UnitActionKind.AttackMove or UnitActionKind.Patrol)
                ReplanBridgeMove(i, entityOrders.ActiveOrder);
            else if ((wasStranded || entityMotion.Moving) && type.Movable)
            {
                var goal = entityMotion.Target;
                if (!StopAllowed(entityIdentity.Type, goal)) SetTarget(i, goal);
                else entityMotion.Moving = entitySpatial.Position != goal;
            }
        }
    }
    private void SetBaseBlocked(int cell, bool blocked)
    {
        if (IsBridgeCell(cell))
        {
            EmitEvent(new(Tick, WorldEventKind.ActionUnavailable, default, _baseGrid!.Center(cell)));
            return;
        }
        var candidateBase = _baseGrid!.WithBlocked(cell, blocked);
        if (ReferenceEquals(candidateBase, _baseGrid)) return;
        var candidate = ComposeFootprints(candidateBase);
        var lowerBasis = _underpassBase?.WithBlocked(cell, blocked);
        var lower = lowerBasis is null ? null : ComposeFootprints(lowerBasis, lower: true);
        if (!SafeGrid(candidate, out var occupant, lower: lower))
        { EmitEvent(new(Tick, WorldEventKind.CellOccupied, occupant, _navigation!.Grid.Center(cell))); return; }
        _baseGrid = candidateBase;
        _underpassBase = lowerBasis;
        _bridgeCombatTerrain = null;
        CommitGrid(candidate);
    }

}
