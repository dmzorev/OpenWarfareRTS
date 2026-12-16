using OpenWarfareRTS.Godot.Controls;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Rendering;
using OpenWarfareRTS.Samples;

public partial class Sandbox
{
    private const string BridgeType = "road-bridge";
    private const int BridgeWest = 9, BridgeNorth = 8, BridgeWidth = 2, SectionLength = 2, BridgeMapDepth = 18, BridgeUnitCount = 6;
    private static readonly EntityId BridgeId = new(1), CrossBridgeId = new(6);
    private static readonly (string Type, float X, float Y)[] BridgeSquad =
    [
        ("tank", 5.5f, 8.5f), ("rifleman", 6.75f, 8.5f),
        ("rifleman", 6.75f, 9.5f), ("engineer", 6.25f, 11.5f)
    ];

    private sealed class BridgeVisual(MapBridgeDeck deck, int elevation, Node3D[] states)
    {
        public MapBridgeDeck Deck { get; } = deck;
        public int Elevation { get; } = elevation;
        public Node3D[] States { get; } = states;
        public int Row { get; private set; }

        public void Show(int row)
        {
            if (row == Row) return;
            States[Row].Visible = false;
            States[row].Visible = true;
            Row = row;
        }
    }

    private bool _bridges, _verifyBridges;
    private bool _underpassScenario, _verifyUnderpass, _pickUnderpassFloor;
    private int _bridgeSections = 4;
    private NavigationGrid? _bridgeGrid;
    private NavigationGrid? _underpassFloor;
    private readonly Dictionary<EntityId, BridgeVisual> _bridgeViews = new();

    private int BridgeEast => BridgeWest + _bridgeSections * SectionLength;
    private int BridgeMapWidth => BridgeEast + 9;
    private MapBridgeDeck LabDeck => new(BridgeWest, BridgeNorth, BridgeEast - BridgeWest, BridgeWidth);
    private MapBridgeDeck LabCrossDeck => new(BridgeEast + 3, 3, 4, BridgeWidth, AlongY: true);
    private bool BridgeOpen => IsBridgeOpen(BridgeId);
    private int _bridgeArtRow => _bridgeViews[BridgeId].Row;
    private static WorldPosition BridgePoint(float x, float y) =>
        new(Mathf.RoundToInt(x * WorldPosition.UnitsPerCell), Mathf.RoundToInt(y * WorldPosition.UnitsPerCell));

    private (EntityId Actor, MapBridgeDeck Deck)[] LabBridges() => _underpassScenario
        ? [(BridgeId, new(UnderpassScenario.West, UnderpassScenario.North,
            UnderpassScenario.East - UnderpassScenario.West, UnderpassScenario.South - UnderpassScenario.North))]
        : [(BridgeId, LabDeck), (CrossBridgeId, LabCrossDeck)];

    private string BridgeTerrainAt(int x, int y)
    {
        if (_underpassScenario) return UnderpassScenario.LowLane(x) ||
            y is >= UnderpassScenario.North and < UnderpassScenario.South ? "road" : "grass";
        var cross = LabCrossDeck;
        if (x >= BridgeWest && x < BridgeEast || x >= BridgeEast && y >= cross.Y && y < cross.Y + cross.Rows) return "water";
        if (y >= BridgeNorth && y < BridgeNorth + BridgeWidth || x >= cross.X && x < cross.X + cross.Columns) return "road";
        return x == BridgeWest - 1 || x == BridgeEast ? "mud" : "grass";
    }

    private NavigationGrid BuildBridgeGrid(LocomotionCatalog terrain)
    {
        if (_underpassScenario)
        {
            byte road = terrain.TerrainIndex("road"), grass = terrain.TerrainIndex("grass");
            _underpassFloor = UnderpassScenario.Grid(lower: true, road, grass);
            return UnderpassScenario.Grid(lower: false, road, grass);
        }
        var cells = (from y in Enumerable.Range(0, BridgeMapDepth)
                     from x in Enumerable.Range(0, BridgeMapWidth)
                     select (Cell: new GridCell(x, y), Terrain: BridgeTerrainAt(x, y))).ToArray();
        return new(BridgeMapWidth, BridgeMapDepth, cells.Where(cell => cell.Terrain == "water").Select(cell => cell.Cell),
            terrain: cells.Select(cell => terrain.TerrainIndex(cell.Terrain)));
    }

    private SimulationWorld CreateBridgeWorld(UnitCatalog catalog)
    {
        if (_underpassScenario) return CreateUnderpassWorld(catalog);
        var grid = _bridgeGrid!;
        var world = SimulationWorld.CreateWithMechanics(new(), catalog.Units,
            grid.Width * grid.CellSize, grid.Height * grid.CellSize, initialCapacity: BridgeUnitCount,
            speedPerTick: _manifest.Settings.Simulation.SpeedPerTick, tickRate: _manifest.Settings.Simulation.TickRate,
            navigationGrid: grid, navigationWorkers: _workers, reverseNavigationJobs: _reverseJobs,
            players: [new(1, Loc.Text("colors.blue"))]);
        try
        {
            int Type(string id) => catalog.Units.Select((unit, index) => (unit.Id, index)).Single(unit => unit.Id == id).index;
            int anchorType = Type(BridgeType);
            uint state = catalog.Units[anchorType].StateMask("bridge-deck");
            byte road = catalog.Locomotion!.TerrainIndex("road");
            var anchor = world.AddInitialUnit(anchorType, BridgePoint(8.5f, 7.5f), states: state);
            world.AddInitialBridge(anchor, LabDeck.Cells(), road);
            foreach (var (id, x, y) in BridgeSquad) world.AddInitialUnit(Type(id), BridgePoint(x, y), 1);
            var cross = LabCrossDeck;
            var crossAnchor = world.AddInitialUnit(anchorType, BridgePoint(cross.X - 0.5f, cross.Y + cross.Rows + 0.5f), states: state);
            world.AddInitialBridge(crossAnchor, cross.Cells(), road);
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    private SimulationWorld CreateUnderpassWorld(UnitCatalog catalog)
    {
        int Type(string id) => catalog.Units.Select((unit, index) => (unit.Id, index)).Single(unit => unit.Id == id).index;
        byte road = catalog.Locomotion!.TerrainIndex("road"), grass = catalog.Locomotion.TerrainIndex("grass");
        var world = UnderpassScenario.Create(catalog.Units.ToArray(), Type(BridgeType), out _, road: road, grass: grass,
            speed: _manifest.Settings.Simulation.SpeedPerTick, tickRate: _manifest.Settings.Simulation.TickRate, workers: _workers, credits: 5000);
        try
        {
            world.AddInitialUnit(Type("rifleman"), UnderpassScenario.Point(5.5f, 8.5f, UnderpassScenario.DeckLevel), 1);
            world.AddInitialUnit(Type("rifleman"), UnderpassScenario.Point(10.5f, 4.5f), 1);
            world.AddInitialUnit(Type("tank"), UnderpassScenario.Point(5.5f, 7.5f, UnderpassScenario.DeckLevel), 1);
            world.AddInitialUnit(Type("construction-engineer"), UnderpassScenario.Point(6.5f, 10.5f, UnderpassScenario.DeckLevel), 1);
            world.AddInitialUnit(Type("rifleman"), UnderpassScenario.Point(11.5f, 15.5f), 2);
            world.AddInitialUnit(Type("tank"), UnderpassScenario.Point(20.5f, 8.5f, UnderpassScenario.CliffLevel), 2);
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    private bool FootprintOverBridge(FootprintDefinition footprint, WorldPosition position)
    {
        int size = _displayGrid?.CellSize ?? WorldPosition.UnitsPerCell;
        foreach (var view in _bridgeViews.Values)
        {
            var deck = view.Deck;
            var area = new WorldBox(deck.X * size, deck.Y * size,
                (deck.X + deck.Columns) * size, (deck.Y + deck.Rows) * size);
            if (footprint.Overlaps(position, area)) return true;
        }
        return false;
    }

    private TerrainView BuildBridgeTerrain(Func<string, Texture2D> textureFor) =>
        new(BridgeMapWidth, BridgeMapDepth, 1, ["water", "road", "mud", "grass"], BridgeTerrainAt, textureFor);

    private bool IsBridgeTarget(EntityPose pose) => _bridgeViews.ContainsKey(pose.Id);

    private EntityPose? PickBridge(WorldPosition point)
    {
        int x = point.X / WorldPosition.UnitsPerCell, y = point.Y / WorldPosition.UnitsPerCell;
        foreach (var (id, view) in _bridgeViews)
            if (view.Deck.Contains(x, y) && point.Elevation >= view.Elevation &&
                _selectionPoses.TryGetValue(id, out var pose)) return pose;
        return null;
    }

    private bool IsBridgeOpen(EntityId id) => _displayGrid is { } grid && _bridgeViews.TryGetValue(id, out var view) &&
        !grid.IsBlocked(grid.Index(new(view.Deck.X, view.Deck.Y)));

    private void UpdateBridgeArtwork()
    {
        foreach (var (id, view) in _bridgeViews)
        {
            if (!_selectionPoses.TryGetValue(id, out var bridge)) continue;
            int row = !IsBridgeOpen(id) ? 2 : bridge.Health <= _catalog!.Units[bridge.UnitType].MaxHealth / 2 ? 1 : 0;
            view.Show(row);
        }
    }

    private void ResetBridgeArtwork()
    {
        foreach (var view in _bridgeViews.Values) view.Show(0);
    }

    // Raised bridge cells use the deck elevation for movement and a lower water plane for presentation.
    private WorldPosition? BridgeSurfacePoint(Vector2 pixel, bool preferWater = false)
    {
        var camera = _camera!;
        if (_bridgeViews.Count == 0) return null;
        var origin = camera.ProjectRayOrigin(pixel);
        var direction = camera.ProjectRayNormal(pixel);
        WorldPosition? hit = null;
        float nearest = float.PositiveInfinity;
        foreach (var view in _bridgeViews.Values)
        {
            if (!_bridges && view.Elevation == 0) continue;
            float distance = (view.Elevation / 1024f - origin.Y) / direction.Y;
            if (distance < 0 || distance >= nearest) continue;
            var intersection = origin + distance * direction;
            var point = BridgePoint(intersection.X, intersection.Z);
            if (point.X < 0 || point.Y < 0 || !view.Deck.Contains(point.X / 1024, point.Y / 1024)) continue;
            nearest = distance;
            int elevation = preferWater && _mapMatch?.Map.HasWaterUnderpass(view.Deck) == true
                ? _mapMatch.Map.WaterBridgeFloor!.SurfaceElevationAt(point) : view.Elevation;
            hit = point with { Elevation = elevation };
        }
        return hit;
    }

    private void BuildBridgeArtwork(IReadOnlyList<(EntityId Actor, MapBridgeDeck Deck)> bridges, NavigationGrid? grid)
    {
        _bridgeViews.Clear();
        if (bridges.Count == 0) return;
        var texture = GD.Load<Texture2D>("res://assets/buildings/isometric/bridge/sections.png")
            ?? throw new InvalidOperationException(Loc.Text("orders.bridge-atlas-failed-to-load"));
        var renderer = new BridgeArtwork(texture, _fogView);
        foreach (var (id, deck) in bridges)
        {
            int elevation = grid!.SurfaceAt(grid.Index(new(deck.X, deck.Y))).Elevation;
            var states = renderer.Build(deck, elevation / 1024f, _underpassScenario);
            foreach (var node in states) AddChild(node);
            _bridgeViews.Add(id, new(deck, elevation, states));
        }
    }
}
