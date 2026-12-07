using Frent;
using OpenWarfareRTS.Core.Simulation;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private const int BridgeSlabThickness = 256;
    private const int MinimumUnderpassHeight = 1024;
    private readonly record struct UnderpassCell(EntityId Bridge, int Elevation);
    private readonly SortedDictionary<uint, (int Elevation, WorldBox Bounds)> _underpassDecks = [];
    private readonly Dictionary<int, UnderpassCell> _underpassCells = [];
    private NavigationGrid? _underpassBase;
    private NavigationMap? _underpassNavigation;
    private HashSet<EntityId> _lowerRoutes = [];

    /// <summary>Adds one elevated bridge with an independent lower route projection.</summary>
    public void AddInitialBridgeWithUnderpass(EntityId actor, IEnumerable<GridCell> deck, NavigationGrid lower, byte terrain = 0,
        int workers = 1, bool reverseJobs = false)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(deck);
        if (_baseGrid is not { } upper) throw new InvalidOperationException("Bridges require a navigation map.");
        int[] cells = deck.Select(upper.Index).Distinct().Order().ToArray();
        (EntityId Id, int[] Cells)[] spans = [(actor, cells)];
        ValidateUnderpasses(lower, spans);
        AddInitialBridge(actor, cells.Select(cell => new GridCell(cell % upper.Width, cell / upper.Width)), terrain, admitTraffic: false);
        InstallUnderpasses(lower, spans, workers, reverseJobs);
    }

    /// <summary>Installs the shared lower projection of registered bridges before the first tick.</summary>
    public void SetInitialBridgeUnderpasses(NavigationGrid lower, IEnumerable<EntityId> bridges, int workers = 1)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(bridges);
        var spans = bridges.Distinct().OrderBy(id => id.Value)
            .Select(id => (Id: id, Cells: _bridgeDecks.TryGetValue(id.Value, out var deck) ? deck.Cells :
                throw new ArgumentException("An underpass needs a registered bridge.", nameof(bridges)))).ToArray();
        ValidateUnderpasses(lower, spans);
        InstallUnderpasses(lower, spans, workers, reverseJobs: false);
    }

    private void ValidateUnderpasses(NavigationGrid lower, (EntityId Id, int[] Cells)[] spans)
    {
        ArgumentNullException.ThrowIfNull(lower);
        if (Tick != 0 || _underpassNavigation is not null || _baseGrid is not { HasSurface: true } upper ||
            !lower.HasSurface || upper.Width != lower.Width || upper.Height != lower.Height ||
            upper.CellSize != lower.CellSize || _mechanics.GridPathfinder is not null)
            throw new ArgumentException("Underpasses require matching relief grids and built-in navigation at setup.", nameof(lower));

        if (spans.Length == 0) throw new ArgumentException("An underpass requires at least one bridge.", nameof(spans));
        var covered = new HashSet<int>();
        foreach (var (_, cells) in spans)
        {
            if (cells.Length == 0) throw new ArgumentException("An underpass must have a deck.", nameof(spans));
            int level = upper.SurfaceAt(cells[0]).Elevation;
            bool hasFloor = false;
            foreach (int i in cells)
            {
                if (!covered.Add(i) || upper.SurfaceAt(i).Elevation != level || upper.SurfaceRiseAt(i) != default ||
                    upper.SurfaceCutAt(i) != default || lower.SurfaceRiseAt(i) != default || lower.SurfaceCutAt(i) != default ||
                    !lower.IsCliff(i) && lower.SurfaceAt(i).Elevation > level - MinimumUnderpassHeight)
                    throw new ArgumentException("The deck and lower floor must be flat with at least 1024 units of height difference.", nameof(lower));
                hasFloor |= !lower.IsBlocked(i);
            }
            if (!hasFloor || cells.Any(cell => upper.ObstaclesAt(cell).Length != 0))
                throw new ArgumentException("Each underpass requires an open floor and no partial obstacles.", nameof(lower));
        }
        for (int i = 0; i < upper.CellCount; i++)
            if (!covered.Contains(i) && (upper.SurfaceAt(i) != lower.SurfaceAt(i) || upper.SurfaceRiseAt(i) != lower.SurfaceRiseAt(i) ||
                upper.SurfaceCutAt(i) != lower.SurfaceCutAt(i) || upper.IsCliff(i) != lower.IsCliff(i) ||
                upper.IsBlocked(i) != lower.IsBlocked(i) || upper.CanStop(i) != lower.CanStop(i) ||
                upper.TerrainAt(i) != lower.TerrainAt(i)))
                throw new ArgumentException("The two projections must agree outside the decks.", nameof(lower));
        if (!upper.Obstacles.SequenceEqual(lower.Obstacles))
            throw new ArgumentException("The two projections must share obstacles outside the decks.", nameof(lower));
    }

    private void InstallUnderpasses(NavigationGrid lower, (EntityId Id, int[] Cells)[] spans, int workers, bool reverseJobs)
    {
        var planner = new NavigationMap(lower, GameplayNavigation.Build(lower, _types), workers, 2, 8, reverseJobs, null,
            _mechanics.UseCoarseCorridors);
        foreach (var (id, cells) in spans)
        {
            int level = _baseGrid!.SurfaceAt(cells[0]).Elevation;
            var bounds = BridgeCellBounds(cells[0]);
            foreach (int cell in cells)
            {
                var cellBounds = BridgeCellBounds(cell);
                bounds = new(Math.Min(bounds.MinX, cellBounds.MinX), Math.Min(bounds.MinY, cellBounds.MinY),
                    Math.Max(bounds.MaxX, cellBounds.MaxX), Math.Max(bounds.MaxY, cellBounds.MaxY));
                _underpassCells.Add(cell, new(id, level));
            }
            _underpassDecks.Add(id.Value, (level, bounds));
        }
        _underpassBase = lower;
        _underpassNavigation = planner;
        _bridgeCombatTerrain = null;
        _motion!.EnableElevationSeparation();
        RefreshUnderpassGrid();
    }

    private bool TryGetUnderpass(WorldPosition point, out UnderpassCell cell)
    {
        cell = default;
        return _underpassNavigation is not null && (uint)point.X <= Width && (uint)point.Y <= Depth &&
            _underpassCells.TryGetValue(_baseGrid!.CellAt(point), out cell);
    }

    private bool IsUnderpassCell(WorldPosition point) => TryGetUnderpass(point, out _);

    private bool OnLowerSurface(WorldPosition point) =>
        TryGetUnderpass(point, out var cell) && point.Elevation <= cell.Elevation - MinimumUnderpassHeight;

    private bool BelowBridge(uint bridge, WorldPosition point) =>
        _underpassDecks.TryGetValue(bridge, out var span) && point.Elevation < span.Elevation;

    private bool UnderBridge(Entity actor)
    {
        if (_underpassNavigation is null || !IsOnMap(actor)) return false;
        var point = actor.Get<SpatialState>().Position;
        return TryGetUnderpass(point, out var cell) && point.Elevation <= cell.Elevation - MinimumUnderpassHeight &&
            !_closedBridges.ContainsKey(cell.Bridge);
    }

    private bool BridgeOccludes(WorldPosition source, WorldPosition target) =>
        _underpassNavigation is not null && BridgeSlabHit(source with { Elevation = source.Elevation + 128 },
            target with { Elevation = target.Elevation + 128 }) <= 65536;

    private int BridgeSlabHit(WorldPosition from, WorldPosition to)
    {
        int hit = 65537;
        foreach (var (bridge, span) in _underpassDecks)
        {
            int bottom = span.Elevation - BridgeSlabThickness;
            if (_closedBridges.ContainsKey(new(bridge)) || Math.Min(from.Elevation, to.Elevation) > span.Elevation ||
                Math.Max(from.Elevation, to.Elevation) < bottom ||
                SpatialBoxHit(from, to, span.Bounds, bottom, span.Elevation) >= hit) continue;
            foreach (int cell in _bridgeDecks[bridge].Cells)
                hit = Math.Min(hit, SpatialBoxHit(from, to, BridgeCellBounds(cell), bottom, span.Elevation));
        }
        return hit;
    }

    private NavigationGrid GroundGrid(WorldPosition point) =>
        OnLowerSurface(point) ? _underpassNavigation!.Grid : _navigation!.Grid;

    private NavigationMap RoutePlanner(Entity actor) =>
        _underpassNavigation is not null && (_lowerRoutes.Contains(actor.Get<EntityIdentity>().Id) ||
            OnLowerSurface(actor.Get<SpatialState>().Position)) ? _underpassNavigation : _navigation!;

    private NavigationMap SelectRoutePlanner(int type, WorldPosition from, WorldPosition goal)
    {
        var upper = _navigation!;
        if (_underpassNavigation is not { } lower) return upper;
        if (IsUnderpassCell(from)) return OnLowerSurface(from) ? lower : upper;
        if (IsUnderpassCell(goal)) return OnLowerSurface(goal) ? lower : upper;
        var profile = _types[type].Locomotor;
        if (upper.CanStop(type, profile, goal) && upper.CanReach(type, profile, from, goal, StepCancellation)) return upper;
        return lower.CanStop(type, profile, goal) && lower.CanReach(type, profile, from, goal, StepCancellation) ? lower : upper;
    }

    private void RefreshUnderpassGrid()
    {
        if (_underpassNavigation is not { } navigation) return;
        var grid = ComposeFootprints(_underpassBase!, lower: true);
        if (!ReferenceEquals(grid, navigation.Grid)) navigation.UpdateGrid(grid);
    }

    private void WriteUnderpass(BinaryWriter writer)
    {
        if (_underpassNavigation is null) return;
        writer.Write(-38);
        if (_underpassDecks.Count == 1) writer.Write(_underpassDecks.First().Key);
        else
        {
            writer.Write(0u);
            writer.Write(_underpassDecks.Count);
            foreach (uint bridge in _underpassDecks.Keys) writer.Write(bridge);
        }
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
            navigation.UpdateGrid(_underpassBase.ReadRuntimeState(archive.Reader!));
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
