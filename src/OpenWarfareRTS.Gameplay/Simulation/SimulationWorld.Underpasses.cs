using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int BridgeSlabThickness = 256;
    private EntityId _underpassBridge;
    private int _underpassDeckElevation;
    private NavigationGrid? _underpassBase;
    private TerrainRoutePlanner? _underpassNavigation;
    private HashSet<EntityId> _lowerRoutes = [];

    /// <summary>Adds an elevated bridge and its independent lower route projection. The grids share all cells outside the deck.</summary>
    public void AddInitialBridgeWithUnderpass(EntityId actor, IEnumerable<GridCell> deck, NavigationGrid lower, byte terrain = 0,
        int workers = 1, bool reverseJobs = false)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(deck);
        ArgumentNullException.ThrowIfNull(lower);
        if (_underpassNavigation is not null || _baseGrid is not { HasSurface: true, SolidCliffs: true } upper ||
            !lower.HasSurface || !lower.SolidCliffs || upper.Width != lower.Width || upper.Height != lower.Height ||
            upper.CellSize != lower.CellSize || _mechanics.GridPathfinder is not null)
            throw new ArgumentException("A single underpass requires matching relief grids with solid cliffs and built-in navigation.", nameof(lower));

        int[] cells = deck.Select(upper.Index).Distinct().Order().ToArray();
        if (cells.Length == 0) throw new ArgumentException("An underpass must have a deck.", nameof(deck));
        var covered = cells.ToHashSet();
        int level = upper.SurfaceAt(cells[0]).Elevation;
        bool hasFloor = false;
        for (int i = 0; i < upper.CellCount; i++)
        {
            if (covered.Contains(i))
            {
                if (upper.SurfaceAt(i).Elevation != level || upper.SurfaceRiseAt(i) != default ||
                    upper.SurfaceCutAt(i) != default || lower.SurfaceRiseAt(i) != default || lower.SurfaceCutAt(i) != default ||
                    lower.SurfaceAt(i).Elevation > level - 1024)
                    throw new ArgumentException("The deck and lower floor must be flat with at least 1024 units of height difference.", nameof(lower));
                hasFloor |= !lower.IsBlocked(i);
            }
            else if (upper.SurfaceAt(i) != lower.SurfaceAt(i) || upper.SurfaceRiseAt(i) != lower.SurfaceRiseAt(i) ||
                upper.SurfaceCutAt(i) != lower.SurfaceCutAt(i) || upper.IsBlocked(i) != lower.IsBlocked(i) ||
                upper.CanStop(i) != lower.CanStop(i) || upper.TerrainAt(i) != lower.TerrainAt(i))
                throw new ArgumentException("The two projections must agree outside the deck.", nameof(lower));
        }
        if (!hasFloor || !upper.Obstacles.SequenceEqual(lower.Obstacles) || cells.Any(cell => upper.ObstaclesAt(cell).Length != 0))
            throw new ArgumentException("The underpass requires an open floor and shared obstacles outside the deck.", nameof(lower));

        var planner = new TerrainRoutePlanner(lower, GameplayNavigation.Build(lower, _types), workers, 2, 8, reverseJobs, null,
            _mechanics.UseCoarseCorridors);
        AddInitialBridge(actor, cells.Select(cell => new GridCell(cell % upper.Width, cell / upper.Width)), terrain);
        _underpassBase = lower;
        _underpassBridge = actor;
        _underpassDeckElevation = level;
        _underpassNavigation = planner;
        _bridgeCombatTerrain = null;
        _motion!.SeparateElevations = true;
        RefreshUnderpassGrid();
    }

    private bool IsUnderpassCell(WorldPosition point) => _underpassNavigation is not null &&
        (uint)point.X <= Width && (uint)point.Y <= Depth &&
        Array.BinarySearch(_bridgeDecks[_underpassBridge.Value].Cells, _baseGrid!.CellAt(point)) >= 0;

    private bool OnLowerSurface(WorldPosition point) =>
        IsUnderpassCell(point) && point.Elevation <= _underpassDeckElevation - 1024;

    private bool UnderBridge(Entity actor) => _underpassNavigation is not null && !_closedBridges.ContainsKey(_underpassBridge) &&
        IsOnMap(actor) && OnLowerSurface(actor.Get<SpatialState>().Position);

    private bool BridgeOccludes(WorldPosition source, WorldPosition target) =>
        _underpassNavigation is not null && BridgeSlabHit(source with { Elevation = source.Elevation + 128 },
            target with { Elevation = target.Elevation + 128 }) <= 65536;

    private int BridgeSlabHit(WorldPosition from, WorldPosition to)
    {
        if (_underpassNavigation is null || _closedBridges.ContainsKey(_underpassBridge) ||
            Math.Min(from.Elevation, to.Elevation) > _underpassDeckElevation ||
            Math.Max(from.Elevation, to.Elevation) < _underpassDeckElevation - BridgeSlabThickness) return 65537;
        int hit = 65537;
        foreach (int cell in _bridgeDecks[_underpassBridge.Value].Cells)
            hit = Math.Min(hit, SpatialBoxHit(from, to, BridgeCellBounds(cell),
                _underpassDeckElevation - BridgeSlabThickness, _underpassDeckElevation));
        return hit;
    }

    private NavigationGrid GroundGrid(WorldPosition point) =>
        OnLowerSurface(point) ? _underpassNavigation!.Grid : _navigation!.Grid;

    private TerrainRoutePlanner RoutePlanner(Entity actor) =>
        _underpassNavigation is not null && (_lowerRoutes.Contains(actor.Get<EntityIdentity>().Id) ||
            OnLowerSurface(actor.Get<SpatialState>().Position)) ? _underpassNavigation : _navigation!;

    private TerrainRoutePlanner SelectRoutePlanner(int type, WorldPosition from, WorldPosition goal)
    {
        var upper = _navigation!;
        if (_underpassNavigation is not { } lower) return upper;
        if (IsUnderpassCell(from)) return OnLowerSurface(from) ? lower : upper;
        if (IsUnderpassCell(goal)) return OnLowerSurface(goal) ? lower : upper;
        var profile = _types[type].Locomotor;
        var ordinary = upper.Resolver(type, profile);
        if (ordinary.CanStop(goal) && ordinary.CanReach(from, goal, StepCancellation)) return upper;
        var below = lower.Resolver(type, profile);
        return below.CanStop(goal) && below.CanReach(from, goal, StepCancellation) ? lower : upper;
    }

    private void RefreshUnderpassGrid()
    {
        if (_underpassNavigation is not { } navigation) return;
        var grid = ComposeFootprints(_underpassBase!, lower: true);
        if (!ReferenceEquals(grid, navigation.Grid)) navigation.SetGrid(grid);
    }

    private void WriteUnderpass(BinaryWriter writer)
    {
        if (_underpassNavigation is null) return;
        writer.Write(-38); writer.Write(_underpassBridge.Value);
        _underpassBase!.WriteState(writer);
        _underpassNavigation.Grid.WriteState(writer);
        _underpassNavigation.WriteState(writer);
        _underpassNavigation.WriteGroupState(writer);
        writer.Write(_lowerRoutes.Count);
        foreach (var actor in _lowerRoutes.OrderBy(id => id.Value)) writer.Write(actor.Value);
    }

    private void SnapshotUnderpass(RuntimeArchive archive)
    {
        if (_underpassNavigation is not { } navigation) throw new InvalidDataException("The snapshot requires an underpass.");
        if (archive.Reading)
        {
            _underpassBase = _underpassBase!.ReadRuntimeState(archive.Reader!);
            navigation.SetGrid(_underpassBase.ReadRuntimeState(archive.Reader!));
        }
        else
        {
            _underpassBase!.WriteRuntimeState(archive.Writer!);
            navigation.Grid.WriteRuntimeState(archive.Writer!);
        }
        archive.Fields(this, nameof(_lowerRoutes));
        navigation.Snapshot(archive);
        if (_lowerRoutes.Any(id => !_indices.ContainsKey(id))) throw new InvalidDataException("Invalid lower route actor.");
    }
}
