using Frent;
using OpenRTS.Core.Simulation;

namespace OpenRTS.Core;

public sealed partial class SimulationWorld
{
    private readonly SortedDictionary<uint, (int[] Cells, byte Terrain)> _bridgeDecks = new();
    private Dictionary<EntityId, long> _closedBridges = new();

    /// <summary>Attaches a bridge at the map surface to a destructible bank actor. Register before placing units on the deck.</summary>
    public void AddInitialBridge(EntityId actor, IEnumerable<GridCell> deck, byte terrain = 0)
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
        _bridgeDecks.Add(actor.Value, (cells, terrain));
        CommitGrid(ComposeFootprints(grid));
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
            if (!_closedBridges.ContainsKey(new(id)) && DependsOnDeck(entity, deck.Cells)) return new(id);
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

    private bool FootprintTouchesDeck(FootprintDefinition footprint, WorldPosition position, int[] cells)
    {
        foreach (var cell in footprint.Cells)
        {
            var bounds = footprint.Bounds(cell, position);
            foreach (int index in cells)
            {
                var deck = BridgeCellBounds(index);
                if (bounds.MinX < deck.MaxX && bounds.MaxX > deck.MinX &&
                    bounds.MinY < deck.MaxY && bounds.MaxY > deck.MinY) return true;
            }
        }
        return false;
    }

    private void StampBridgeDecks()
    {
        foreach (var (id, deck) in _bridgeDecks)
            if (!_closedBridges.ContainsKey(new(id)))
                foreach (int cell in deck.Cells) _cellOverrides.Add(cell, new(true, true, deck.Terrain));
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
        int type = bridge.Get<EntityIdentity>().Type;
        var cells = _bridgeDecks[id.Value].Cells;
        // Snapshot IDs before removals can relocate ECS rows.
        var occupants = _entityHandles.AsSpan(0, Count).ToArray()
            .Where(e => IsOnMap(e) && UsesDeckSupport(e) && DependsOnDeck(e, cells))
            .Select(e => e.Get<EntityIdentity>().Id).OrderBy(e => e.Value).ToArray();
        CommitGrid(ComposeFootprints(_baseGrid!), bridgeChanged: true, collapseVictims: occupants.ToHashSet());
        EmitEvent(new(Tick, WorldEventKind.BridgeCollapsed, id, point, type));
        foreach (var occupant in occupants)
            if (_indices.TryGetValue(occupant, out int index)) DestroyIndex(index);
    }

    private void ReopenBridge(EntityId id, Entity bridge)
    {
        if (!_closedBridges.Remove(id)) return;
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
        var resolver = Resolver(type);
        if (resolver.CanStop(goal)) return !resolver.CanReach(actor.Get<SpatialState>().Position, goal, StepCancellation);
        int cell = _navigation!.Grid.CellAt(goal);
        return _closedBridges.Keys.Any(id => Array.BinarySearch(_bridgeDecks[id.Value].Cells, cell) >= 0);
    }

    private void ReplanBridgeMove(int index, UnitOrder order)
    {
        var actor = _entityHandles[index];
        int type = actor.Get<EntityIdentity>().Type;
        var resolver = Resolver(type);
        ref var orders = ref actor.Get<OrderState>();
        if (!resolver.CanStop(order.Position) ||
            !resolver.CanReach(actor.Get<SpatialState>().Position, order.Position, StepCancellation))
        {
            WaitForBridgeMove(index, order.Position);
            orders.OrderPhase = OrderPhase.Waiting;
            return;
        }
        if (!SetTarget(index, order.Position)) return;
        ref var agent = ref actor.Get<NavigationAgentState>();
        agent.GroupMember = order.Group;
        agent.OrderGroup = order.Cohort;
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
    }

    private void SnapshotBridges(RuntimeArchive archive)
    {
        archive.Fields(this, nameof(_closedBridges));
        if (_closedBridges is null || _closedBridges.Any(p => !IsBridge(p.Key) || p.Value < 1 || p.Value > Tick) ||
            _bridgeDecks.Keys.Any(id => !_indices.ContainsKey(new(id))))
            throw new InvalidDataException("Invalid bridge state in the runtime snapshot.");
    }
}
