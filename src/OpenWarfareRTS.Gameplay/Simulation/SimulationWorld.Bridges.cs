using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly record struct BridgeApproach(int Cell, WorldBox Edge, int OffsetX, int OffsetY);
    private readonly SortedDictionary<uint, (int[] Cells, byte Terrain, BridgeApproach[] Approaches)> _bridgeDecks = new();
    private Dictionary<EntityId, long> _closedBridges = new();
    private NavigationGrid? _bridgeCombatTerrain;

    /// <summary>Attaches a bridge at the map surface to a destructible bank actor. Register before placing units on the deck.</summary>
    public void AddInitialBridge(EntityId actor, IEnumerable<GridCell> deck, byte terrain = 0) =>
        AddInitialBridge(actor, deck, terrain, admitTraffic: true);

    private void AddInitialBridge(EntityId actor, IEnumerable<GridCell> deck, byte terrain, bool admitTraffic)
    {
        ThrowIfDisposed();
        if (Tick != 0 || _baseGrid is not { } grid) throw new InvalidOperationException("Bridges require an initial navigation map.");
        if (IsBridge(actor) || !TryGetEntity(actor, out var entity) || TypeOf(entity) is not
            { Movable: false, Flight: null, Footprint: null, Destruction: DestructionPolicy.Destroy, Weapon: null,
                Airbase: null, Economy: null, Supply: null, Transport: null, Capturable: null, VisionRadius: 0, Sensors: null,
                TaskQueues.Count: 0, Upgrades.Count: 0 } type ||
            entity.Get<HealthState>().Current <= 0)
            throw new ArgumentException("A bridge needs a distinct, passive, destructible bank actor.", nameof(actor));
        var position = entity.Get<SpatialState>().Position;
        if (!TerrainGeometry.CanStop(grid, position, type.Body, type.Locomotor))
            throw new ArgumentException("The bridge actor must stand on the base terrain.", nameof(actor));
        ArgumentNullException.ThrowIfNull(deck);
        int[] cells = deck.Select(grid.Index).Distinct().Order().ToArray();
        if (cells.Length == 0 || terrain > grid.MaximumTerrain ||
            cells.Any(cell => !grid.IsBlocked(cell) || IsBridgeCell(cell) || !_navigation!.Grid.IsBlocked(cell) ||
                grid.SurfaceAt(cell).Depth != 0))
            throw new ArgumentException("A bridge needs exclusive, blocked base cells without locomotor depth and a known terrain type.", nameof(deck));
        foreach (var id in _footprints)
        {
            var structure = _entityHandles[_indices[id]];
            if (FootprintTouchesDeck(TypeOf(structure).Footprint!, structure.Get<SpatialState>().Position, cells))
                throw new ArgumentException("A bridge deck cannot overlap a building footprint.", nameof(deck));
        }
        _bridgeDecks.Add(actor.Value, (cells, terrain, BridgeApproaches(grid, cells)));
        if (admitTraffic) AddBridgeAdmission(actor, grid, cells);
        _bridgeCombatTerrain = null;
        CommitGrid(ComposeFootprints(grid));
    }

    private void AddBridgeAdmission(EntityId actor, NavigationGrid grid, int[] cells)
    {
        int left = cells.Min(cell => cell % grid.Width), right = cells.Max(cell => cell % grid.Width);
        int top = cells[0] / grid.Width, bottom = cells[^1] / grid.Width;
        int columns = right - left + 1, rows = bottom - top + 1;
        if ((long)columns * rows != cells.Length) return;

        bool west = Enumerable.Range(top, rows).Any(y => OpenBank(left - 1, y));
        bool east = Enumerable.Range(top, rows).Any(y => OpenBank(right + 1, y));
        bool north = Enumerable.Range(left, columns).Any(x => OpenBank(x, top - 1));
        bool south = Enumerable.Range(left, columns).Any(x => OpenBank(x, bottom + 1));
        bool alongX = rows <= 3 && west && east && !north && !south;
        bool alongY = columns <= 3 && north && south && !west && !east;
        if (alongX || alongY)
        {
            int size = grid.CellSize;
            _groundMovement.AddBridgePassage(actor, new(left * size, top * size, (right + 1) * size,
                (bottom + 1) * size), size, alongY);
        }

        bool OpenBank(int x, int y) => (uint)x < (uint)grid.Width && (uint)y < (uint)grid.Height &&
            !grid.IsBlocked(y * grid.Width + x);
    }

    private BridgeApproach[] BridgeApproaches(NavigationGrid grid, int[] cells)
    {
        var approaches = new List<BridgeApproach>();
        int inset = grid.CellSize > 2 ? 1 : 0;
        int forward = grid.CellSize > 1 ? 1 : 0;
        foreach (int cell in cells)
        {
            var edges = BridgeCellBounds(cell);
            int x = cell % grid.Width, y = cell / grid.Width;
            Add(x - 1, y, edges with { MaxX = edges.MinX, MinY = edges.MinY + inset, MaxY = edges.MaxY - 1 }, -1, 0);
            Add(x + 1, y, edges with { MinX = edges.MaxX, MinY = edges.MinY + inset, MaxY = edges.MaxY - 1 }, forward, 0);
            Add(x, y - 1, edges with { MaxY = edges.MinY, MinX = edges.MinX + inset, MaxX = edges.MaxX - 1 }, 0, -1);
            Add(x, y + 1, edges with { MinY = edges.MaxY, MinX = edges.MinX + inset, MaxX = edges.MaxX - 1 }, 0, forward);

            void Add(int bx, int by, WorldBox edge, int dx, int dy)
            {
                if ((uint)bx >= grid.Width || (uint)by >= grid.Height) return;
                int bank = by * grid.Width + bx;
                if (Array.BinarySearch(cells, bank) < 0) approaches.Add(new(cell, edge, dx, dy));
            }
        }
        return approaches.ToArray();
    }

    private WorldPosition BridgeAimPoint(WorldPosition source, WorldPosition anchor, UnitDefinition type, BridgeApproach[] approaches)
    {
        var grid = _baseGrid!;
        var best = ObjectGeometry.ClosestPoint(type, anchor, source);
        long distance = ProjectileDistanceSquared(source, best, spatial: true);
        foreach (var approach in approaches)
        {
            var edge = approach.Edge.Closest(source);
            // Place contact just outside the deck so a destroyed crossing can still be repaired.
            var point = new WorldPosition(edge.X + approach.OffsetX, edge.Y + approach.OffsetY);
            int bank = grid.CellAt(point);
            if (!type.Locomotor.RuleAt(grid, point).CanStop ||
                grid.SurfaceElevationAt(bank, edge.X, edge.Y) != grid.SurfaceElevationAt(approach.Cell, edge.X, edge.Y)) continue;
            point = point with { Elevation = grid.SurfaceElevationAt(bank, point.X, point.Y) };
            long next = ProjectileDistanceSquared(source, point, spatial: true);
            if (next < distance) { best = point; distance = next; }
        }
        return best;
    }

    public bool TryGetBridge(EntityId id, out bool open)
    {
        ThrowIfDisposed();
        bool registered = IsBridge(id);
        open = registered && !_closedBridges.ContainsKey(id);
        return registered;
    }

    public EntityId BridgeSupportOf(EntityId actor)
    {
        ThrowIfDisposed();
        if (!TryGetEntity(actor, out var entity) || !IsOnMap(entity) || !UsesDeckSupport(entity)) return default;
        foreach (var (id, deck) in _bridgeDecks)
            if (!_closedBridges.ContainsKey(new(id)) && !BelowBridge(id, entity.Get<SpatialState>().Position) &&
                DependsOnDeck(entity, deck.Cells)) return new(id);
        return default;
    }

    private bool IsBridge(EntityId id) => _bridgeDecks.ContainsKey(id.Value);
    private bool IsBridgeCell(int cell) => _bridgeDecks.Values.Any(deck => Array.BinarySearch(deck.Cells, cell) >= 0);

    private bool UsesDeckSupport(Entity actor)
    {
        var position = actor.Get<SpatialState>().Position;
        return !IsAircraft(actor) || position.Elevation == GroundHeight(position);
    }

    private WorldBox BridgeCellBounds(int cell)
    {
        var grid = _baseGrid!;
        int size = grid.CellSize;
        int x = cell % grid.Width * size, y = cell / grid.Width * size;
        return new(x, y, x + size, y + size);
    }

    private bool DependsOnDeck(Entity entity, int[] cells)
    {
        var position = entity.Get<SpatialState>().Position;
        var body = TypeOf(entity).Body;
        return cells.Any(cell => BodyGeometry.SweptBox(position, position, BridgeCellBounds(cell), body));
    }

    private bool FootprintOverBridge(FootprintDefinition footprint, WorldPosition position)
    {
        foreach (var deck in _bridgeDecks.Values)
            if (FootprintTouchesDeck(footprint, position, deck.Cells)) return true;
        return false;
    }

    private bool FootprintTouchesDeck(FootprintDefinition footprint, WorldPosition position, int[] cells)
    {
        foreach (int cell in cells)
            if (footprint.Overlaps(position, BridgeCellBounds(cell))) return true;
        return false;
    }

    private NavigationGrid? CombatTerrain()
    {
        if ((_underpassBase ?? _baseGrid) is not { } grid || _bridgeDecks.Count == 0) return _baseGrid;
        if (_bridgeCombatTerrain is not null) return _bridgeCombatTerrain;
        // Buildings intercept projectiles as entities. Only open bridges modify terrain cover.
        var patches = new Dictionary<int, CellOverride>();
        StampBridgeDecks(patches, lower: true);
        return _bridgeCombatTerrain = patches.Count == 0 ? grid : grid.Compose(patches, grid);
    }

    private void StampBridgeDecks(Dictionary<int, CellOverride> patches, bool lower)
    {
        foreach (var (id, deck) in _bridgeDecks)
            if ((!lower || !_underpassDecks.ContainsKey(id)) && !_closedBridges.ContainsKey(new(id)))
                foreach (int cell in deck.Cells) patches.Add(cell, new(true, true, deck.Terrain));
    }

    private void CollapseBridge(EntityId id, Entity bridge)
    {
        bridge.Get<HealthState>().Current = 0;
        if (!_closedBridges.TryAdd(id, Tick))
        {
            _closedBridges[id] = Tick;
            return;
        }

        var point = bridge.Get<SpatialState>().Position;
        _groundMovement.SetBridgePassageOpen(id, false);
        int type = bridge.Get<EntityIdentity>().Type;
        var cells = _bridgeDecks[id.Value].Cells;
        // Snapshot IDs before removals can relocate ECS rows.
        var occupants = _entityHandles.AsSpan(0, Count).ToArray()
            .Where(e => IsOnMap(e) && UsesDeckSupport(e) &&
                !BelowBridge(id.Value, e.Get<SpatialState>().Position) && DependsOnDeck(e, cells))
            .Select(e => e.Get<EntityIdentity>().Id).OrderBy(e => e.Value).ToArray();
        _bridgeCombatTerrain = null;
        CommitGrid(ComposeFootprints(_baseGrid!), bridgeChanged: true, collapseVictims: occupants.ToHashSet());
        EmitEvent(new(Tick, WorldEventKind.BridgeCollapsed, id, point, type));
        foreach (var occupant in occupants)
            if (_indices.TryGetValue(occupant, out int index))
            {
                var location = _entityHandles[index].Get<SpatialState>().Position;
                var surface = TryGetUnderpass(location, out var span) && span.Bridge == id
                    ? _underpassNavigation!.Grid : _navigation!.Grid;
                DestroyIndex(index, collapsedDeckSurface: surface);
            }
    }

    private void ReopenBridge(EntityId id, Entity bridge)
    {
        if (!_closedBridges.Remove(id)) return;
        _groundMovement.SetBridgePassageOpen(id, true);
        _bridgeCombatTerrain = null;
        CommitGrid(ComposeFootprints(_baseGrid!), bridgeChanged: true);
        EmitEvent(new(Tick, WorldEventKind.BridgeRestored, id, bridge.Get<SpatialState>().Position, bridge.Get<EntityIdentity>().Type));
    }

    private void WaitForBridgeMove(int index, WorldPosition goal)
    {
        Halt(index);
        var actor = _entityHandles[index];
        actor.Get<MotionState>().Target = GroundPosition(goal, actor.Get<SpatialState>().Position.Elevation);
    }

    private bool ShouldWaitForBridgeMove(int index, WorldPosition goal)
    {
        if (_closedBridges.Count == 0 || IsAircraft(_entityHandles[index])) return false;
        var actor = _entityHandles[index];
        int type = actor.Get<EntityIdentity>().Type;
        var from = actor.Get<SpatialState>().Position;
        var planner = SelectRoutePlanner(type, from, goal);
        var locomotor = _types[type].Locomotor;
        if (planner.CanStop(type, locomotor, goal)) return !planner.CanReach(type, locomotor, from, goal, StepCancellation);
        if (planner == _underpassNavigation && OnLowerSurface(goal)) return false;
        int cell = _navigation!.Grid.CellAt(goal);
        return _closedBridges.Keys.Any(id => Array.BinarySearch(_bridgeDecks[id.Value].Cells, cell) >= 0);
    }

    private void ReplanBridgeMove(int index, UnitOrder order)
    {
        if (order.Kind == UnitActionKind.Patrol)
        {
            _orders.Patrol.AdvancePatrol(index, order.PatrolPoint, arrived: false);
            return;
        }
        var actor = _entityHandles[index];
        int type = actor.Get<EntityIdentity>().Type;
        var planner = SelectRoutePlanner(type, actor.Get<SpatialState>().Position, order.Position);
        var locomotor = _types[type].Locomotor;
        ref var orders = ref actor.Get<OrderState>();
        if (!planner.CanStop(type, locomotor, order.Position) ||
            !planner.CanReach(type, locomotor, actor.Get<SpatialState>().Position, order.Position, StepCancellation))
        {
            WaitForBridgeMove(index, order.Position);
            orders.OrderPhase = OrderPhase.Waiting;
            return;
        }
        if (!SetTarget(index, order.Position)) return;
        GroundMovement.AssignCohort(actor, order.Group, order.Cohort);
        orders.OrderPhase = actor.Get<MotionState>().Moving ? OrderPhase.Moving : OrderPhase.Idle;
    }

    private void WriteBridges(BinaryWriter writer)
    {
        if (_bridgeDecks.Count == 0) return;
        writer.Write(-37);
        writer.Write(_bridgeDecks.Count);
        foreach (var (id, deck) in _bridgeDecks)
        {
            writer.Write(id); writer.Write(deck.Terrain); writer.Write(deck.Cells.Length);
            foreach (int cell in deck.Cells) writer.Write(cell);
            bool closed = _closedBridges.TryGetValue(new(id), out long tick);
            writer.Write(closed);
            if (closed) writer.Write(tick);
        }
        WriteUnderpass(writer);
        _groundMovement.WriteBridgePassages(writer);
    }

    private void SnapshotBridges(RuntimeArchive archive, bool hasAdmission)
    {
        archive.Fields(this, nameof(_closedBridges));
        if (archive.Reading) _bridgeCombatTerrain = null;
        if (_closedBridges is null || _closedBridges.Any(p => !IsBridge(p.Key) || p.Value < 1 || p.Value > Tick) ||
            _bridgeDecks.Keys.Any(id => !_indices.ContainsKey(new(id))))
            throw new InvalidDataException("Invalid bridge state in the runtime snapshot.");
        if (archive.Reading)
            foreach (uint id in _bridgeDecks.Keys)
                _groundMovement.SetBridgePassageOpen(new(id), !_closedBridges.ContainsKey(new(id)));
        if (hasAdmission) _groundMovement.SnapshotBridgePassages(archive);
    }
}
