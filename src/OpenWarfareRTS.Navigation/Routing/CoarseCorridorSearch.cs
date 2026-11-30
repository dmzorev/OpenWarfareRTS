namespace OpenWarfareRTS.Core.Navigation.Routing;

internal sealed class CoarseCorridorSearch(int exactNodes, int terrainCells)
{
    private const int ExpansionBudget = 131_072;
    private readonly RouteAStar _coarse = new(terrainCells);
    private readonly RouteAStar _exact = new(exactNodes);
    private readonly bool[] _corridor = new bool[terrainCells];

    internal WorldPosition[]? Find(RouteGeometry geometry, int start, int goal, WorldPosition origin, WorldPosition target,
        CancellationToken token)
    {
        var coarse = new RouteGeometry(geometry.Terrain, geometry.Profile);
        var rough = _coarse.Find(coarse, coarse.Cell(origin), coarse.Cell(target), ExpansionBudget, out int used, out _, token: token);
        int[]? path = null;
        if (rough is not null && used < ExpansionBudget)
        {
            RouteAStar.MarkCorridor(coarse, rough, _corridor, token);
            path = _exact.Find(geometry, start, goal, Math.Min(ExpansionBudget / 2, ExpansionBudget - used),
                out int detail, out _, _corridor, token);
            used += detail;
        }
        if (path is null && used < ExpansionBudget)
            path = _exact.Find(geometry, start, goal, ExpansionBudget - used, out _, out _, token: token);
        if (path is null) return null;

        var points = new List<WorldPosition>();
        for (int i = 0; i < path.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            if (i == 0 || i == path.Length - 1 || path[i] - path[i - 1] != path[i + 1] - path[i])
                points.Add(geometry.Point(path[i]) with { Elevation = target.Elevation });
        }
        // The exact goal can sit away from the last lattice node, including across a sample boundary.
        if (points[^1] != target) points.Add(target);
        return points.ToArray();
    }
}
