namespace OpenWarfareRTS.Core.Navigation.Routing;

internal sealed class RouteAStar(int nodeCount)
{
    private readonly long[] _cost = new long[nodeCount];
    private readonly int[] _parent = new int[nodeCount];
    private readonly PriorityQueue<int, (long Total, long Remaining, int Cell)> _open = new();

    internal long ArrayBytes => (long)_cost.Length * (sizeof(long) + sizeof(int));

    internal int[]? Find(RouteGeometry graph, int start, int goal, int budget, out int expanded, out long cost,
        bool[]? corridor = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        expanded = 0;
        cost = long.MaxValue;
        if (!graph.Open(start, token) || !graph.Open(goal, token)) return null;
        Array.Fill(_cost, long.MaxValue);
        _open.Clear();
        int width = graph.Nodes.Width;
        int goalX = goal % width, goalY = goal / width;
        long minimumEdge = 2L * graph.Profile.MinimumCost * (graph.Exact ? graph.Nodes.CellSize : 1);
        _cost[start] = 0;
        Enqueue(start, 0);
        while (_open.TryDequeue(out int node, out var priority))
        {
            if (priority.Total - priority.Remaining != _cost[node]) continue;
            if (expanded == budget) return null;
            if ((expanded++ & 1023) == 0) token.ThrowIfCancellationRequested();
            if (node == goal)
            {
                cost = _cost[goal];
                var path = new List<int> { goal };
                while (node != start)
                {
                    if ((path.Count & 1023) == 0) token.ThrowIfCancellationRequested();
                    node = _parent[node];
                    path.Add(node);
                }
                path.Reverse();
                return path.ToArray();
            }
            for (int direction = 0; direction < 4; direction++)
            {
                int next = graph.Neighbor(node, direction);
                if (next < 0 || !graph.Edge(node, next, token) ||
                    corridor is not null && !corridor[graph.Terrain.CellAt(graph.Point(next))]) continue;
                long edge = graph.Cost(node, next);
                if (edge == long.MaxValue) continue;
                long candidate = _cost[node] + edge;
                if (candidate >= _cost[next]) continue;
                _cost[next] = candidate;
                _parent[next] = node;
                Enqueue(next, candidate);
            }
        }
        return null;

        void Enqueue(int node, long distance)
        {
            long remaining = minimumEdge * (Math.Abs(node % width - goalX) + Math.Abs(node / width - goalY));
            _open.Enqueue(node, (distance + remaining, remaining, node));
        }
    }

    internal static void MarkCorridor(RouteGeometry coarse, int[] path, bool[] corridor, CancellationToken token = default)
    {
        Array.Clear(corridor);
        int width = coarse.Nodes.Width, height = coarse.Nodes.Height;
        for (int i = 0; i < path.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            int cell = path[i];
            int x = cell % width, y = cell / width;
            for (int row = Math.Max(0, y - 1); row <= Math.Min(height - 1, y + 1); row++)
                for (int col = Math.Max(0, x - 1); col <= Math.Min(width - 1, x + 1); col++)
                    corridor[row * width + col] = true;
        }
    }
}
