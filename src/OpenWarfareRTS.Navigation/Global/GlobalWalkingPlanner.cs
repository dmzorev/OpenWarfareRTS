namespace OpenWarfareRTS.Core.Navigation.Global;

internal sealed class GlobalWalkingPlanner(NavigationGrid grid)
{
    private const int SearchBudget = 131_072;
    private const int RetainedPoints = 32_768;
    private readonly Dictionary<(Locomotor Profile, bool TerrainSamples), RouteGeometry> _geometries = [];
    private readonly Dictionary<(Locomotor Profile, WorldPosition From, WorldPosition To), WorldPosition[]> _middle = [];
    private int _retainedPoints;
    private RouteAStar? _exactSearch, _terrainSearch;

    internal GlobalWalkingRoute? Plan(GlobalNavigationCache cache, Locomotor profile, WorldPosition from,
        WorldPosition destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (CheapLine(profile, from, destination)) return new(grid, [destination], []);

        // With default zone options a single terrain type has no inter-zone gates.
        if (grid.MaximumTerrain != 0 &&
            cache.Get(grid, profile, SizeFor(profile.Body), token: token).TryGroundCrossings(grid.CellAt(from), grid.CellAt(destination), out var gates, token) && gates.Count > 0)
        {
            var points = new List<WorldPosition>();
            var crossings = new List<int>();
            var previous = from;
            foreach (var (entry, exit) in gates)
            {
                if (!Append(entry, cacheMiddle: crossings.Count != 0) || !Clear(profile, entry, exit)) break;
                crossings.Add(points.Count - 1);
                points.Add(exit);
                crossings.Add(points.Count - 1);
                previous = exit;
            }
            if (crossings.Count == gates.Count * 2 && Append(destination, cacheMiddle: false))
                return new(grid, points.ToArray(), crossings.ToArray());

            bool Append(WorldPosition target, bool cacheMiddle)
            {
                var section = Section(profile, previous, target, cacheMiddle, token);
                if (section is null) return false;
                points.AddRange(section);
                return true;
            }
        }

        // Cell-center gates are approximate. Exact search can still find a physically usable route.
        var fallback = Section(profile, from, destination, cacheMiddle: false, token);
        return fallback is null ? null : new(grid, fallback, []);
    }

    private WorldPosition[]? Section(Locomotor profile, WorldPosition from, WorldPosition to, bool cacheMiddle, CancellationToken token)
    {
        if (CheapLine(profile, from, to)) return [to];
        var key = (profile, from, to);
        if (cacheMiddle && _middle.TryGetValue(key, out var cached)) return cached;

        int step = RouteGeometry.ExactStep;
        long columns = ((long)grid.Width * grid.CellSize + step - 1) / step;
        long rows = ((long)grid.Height * grid.CellSize + step - 1) / step;
        bool terrainFirst = !grid.HasGeometry && grid.CellSize >= 514 && profile.Body == BodyShape.Default &&
            profile.MaximumSlope == int.MaxValue && profile.MaximumStep == int.MaxValue && profile.MaximumDepth == int.MaxValue;
        var result = terrainFirst ? Search(profile, from, to, terrainSamples: true, token) : null;
        if (result is null && columns * rows <= NavigationGrid.MaximumCells)
            result = Search(profile, from, to, terrainSamples: false, token);
        // A better-fitting terrain center can lie between the nodes of the 512-unit lattice.
        if (!terrainFirst) result ??= Search(profile, from, to, terrainSamples: true, token);
        if (result is null) return null;
        if (cacheMiddle && result.Length <= RetainedPoints)
        {
            if (_retainedPoints + result.Length > RetainedPoints) { _middle.Clear(); _retainedPoints = 0; }
            _middle.Add(key, result);
            _retainedPoints += result.Length;
        }
        return result;
    }

    private WorldPosition[]? Search(Locomotor profile, WorldPosition from, WorldPosition to, bool terrainSamples, CancellationToken token)
    {
        var key = (profile, terrainSamples);
        if (!_geometries.TryGetValue(key, out var geometry))
        {
            geometry = new(grid, profile, exact: true, addressed: true, useTerrainSamples: terrainSamples);
            _geometries.Add(key, geometry);
        }
        ref var search = ref (terrainSamples ? ref _terrainSearch : ref _exactSearch);
        int start = geometry.Anchor(from, token), goal = geometry.Anchor(to, token);
        if (start < 0 || goal < 0) return null;
        search ??= new(geometry.Nodes.CellCount);
        var nodes = search.Find(geometry, start, goal, SearchBudget, out _, out _, token: token);
        if (nodes is null) return null;
        var points = new List<WorldPosition>();
        var previous = from;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (i > 1 && i + 2 < nodes.Length)
            {
                int direction = nodes[i] - nodes[i - 1];
                if (nodes[i - 1] - nodes[i - 2] == direction && nodes[i + 1] - nodes[i] == direction &&
                    nodes[i + 2] - nodes[i + 1] == direction) continue;
            }
            var point = GroundMovement.GroundPosition(geometry.Point(nodes[i]), to.Elevation, grid);
            if (!Clear(profile, previous, point)) return null;
            previous = point;
            points.Add(point);
        }
        if (previous != to)
        {
            if (!Clear(profile, previous, to)) return null;
            points.Add(to);
        }
        return points.ToArray();
    }

    private bool CheapLine(Locomotor profile, WorldPosition from, WorldPosition to)
    {
        if (!Clear(profile, from, to)) return false;
        long squared = DistanceSquared(from, to);
        long length = (long)IntegerMath.SquareRoot((ulong)squared);
        if (length * length < squared) length++;
        return TerrainCost.Segment(grid, profile, from, to) <= length * profile.MinimumCost * 2;
    }

    private bool Clear(Locomotor profile, WorldPosition from, WorldPosition to) =>
        TerrainGeometry.Clear(grid, from, to, profile.Body, profile);

    private static NavigationSizeClass SizeFor(BodyShape body)
    {
        int extent = Math.Max(body.HalfWidth, body.HalfHeight);
        return extent <= 256 ? NavigationSizeClass.HalfCell : extent <= 512 ? NavigationSizeClass.Cell : NavigationSizeClass.DoubleCell;
    }
}
