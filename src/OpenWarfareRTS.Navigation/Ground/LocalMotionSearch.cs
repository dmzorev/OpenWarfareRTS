namespace OpenWarfareRTS.Core.Navigation.Ground;

/// <summary>Bounded short search in world-space samples, independent of the terrain grid resolution.</summary>
internal sealed class LocalMotionSearch
{
    internal const int PathCapacity = 16;
    private const int Radius = 16, Side = Radius * 2 + 1;
    private const int FailureSlots = 2048, MaximumCachedBodies = 96;
    private readonly int[] _queue = new int[Side * Side], _parents = new int[Side * Side], _depth = new int[Side * Side];
    private readonly long[] _costs = new long[Side * Side];
    private readonly PriorityQueue<int, (long Cost, int Node)> _weightedQueue = new();
    private readonly FailedSearch?[] _failures = new FailedSearch?[FailureSlots];
    private readonly MotionIndex.CollisionBody[] _collisionWindow = new MotionIndex.CollisionBody[MaximumCachedBodies];
    private NavigationGrid? _upper, _lower;

    private readonly record struct SearchKey(EntityId Actor, NavigationGrid Grid, Locomotor? Locomotor, BodyShape Body,
        WorldPosition Start, WorldPosition Goal, WorldPosition? YieldFor, BodyShape? RequesterBody, bool SeparateElevations, int Sample);

    private sealed class FailedSearch
    {
        internal SearchKey Key;
        internal WorldBox Region;
        internal MotionIndex.CollisionBody[] Bodies = [];
        internal int Count;
    }

    internal bool MeasureSearch { get; set; }
    internal long SearchTicks { get; private set; }
    internal int Attempts { get; private set; }
    internal int Searches { get; private set; }
    internal int ExpandedNodes { get; private set; }
    internal int ReusedFailures { get; private set; }

    internal void BeginTick(NavigationGrid upper, NavigationGrid? lower)
    {
        Attempts = Searches = ReusedFailures = ExpandedNodes = 0;
        if (ReferenceEquals(_upper, upper) && ReferenceEquals(_lower, lower)) return;
        _upper = upper; _lower = lower;
        // Keep the buffers, but release all references to the previous terrain.
        foreach (var failure in _failures)
            if (failure is not null) failure.Key = default;
    }

    internal int Find(NavigationGrid grid, MotionIndex bodies, EntityId id, WorldPosition start, WorldPosition goal,
        Span<WorldPosition> path, WorldPosition? yieldFor = null, Locomotor? locomotor = null, BodyShape? requesterBody = null, int sample = MotionIndex.BodyRadius)
    {
        // Even a cheap rejection uses a scheduled attempt so cold and warm worlds behave alike.
        Attempts++;
        var token = bodies.Resolve(id);
        // Every detour must reach this exact endpoint. A yield can end at any suitable sample.
        if (!yieldFor.HasValue && !bodies.ClearSegment(token, goal, goal)) return 0;
        var body = bodies.Shape(token);
        var key = new SearchKey(id, grid, locomotor, body, start, yieldFor.HasValue ? default : goal,
            yieldFor, requesterBody, bodies.SeparateElevations, sample);
        int slot = (int)(id.Value % (FailureSlots / 2)) * 2 + (yieldFor.HasValue ? 1 : 0);
        var failure = _failures[slot];
        if (failure is not null && failure.Key == key &&
            bodies.CopyCollisionWindow(token, failure.Region, _collisionWindow) == failure.Count &&
            _collisionWindow.AsSpan(0, failure.Count).SequenceEqual(failure.Bodies.AsSpan(0, failure.Count)))
        {
            ReusedFailures++;
            return 0;
        }

        Searches++;
        long before = MeasureSearch ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        int length = Search(grid, bodies, token, body, start, goal, path, yieldFor, locomotor, requesterBody, sample, out var region);
        if (before != 0) SearchTicks += System.Diagnostics.Stopwatch.GetTimestamp() - before;
        if (length != 0) return length;
        int count = bodies.CopyCollisionWindow(token, region, _collisionWindow);
        if (count < 0) return 0;

        failure ??= _failures[slot] = new();
        if (failure.Bodies.Length < count)
            Array.Resize(ref failure.Bodies, Math.Min(MaximumCachedBodies, Math.Max(count, failure.Bodies.Length * 2)));
        _collisionWindow.AsSpan(0, count).CopyTo(failure.Bodies);
        failure.Key = key;
        failure.Region = region;
        failure.Count = count;
        return 0;
    }

    private int Search(NavigationGrid grid, MotionIndex bodies, MotionIndex.BodyToken token, BodyShape body, WorldPosition start,
        WorldPosition goal, Span<WorldPosition> path, WorldPosition? yieldFor, Locomotor? locomotor, BodyShape? requesterBody, int sample, out WorldBox region)
    {
        region = default;
        // The spacing changes the reach, never the node budget or the swept checks.
        int minX = start.X, maxX = start.X, minY = start.Y, maxY = start.Y;
        Array.Fill(_parents, -2);
        int origin = Radius * Side + Radius, head = 0, tail = 1;
        _queue[0] = origin; _parents[origin] = -1; _depth[origin] = 0;
        PriorityQueue<int, (long Cost, int Node)>? pending = null;
        if (locomotor is not null)
        {
            Array.Fill(_costs, long.MaxValue);
            _costs[origin] = 0;
            pending = _weightedQueue;
            pending.Clear();
            pending.Enqueue(origin, (0, origin));
        }
        while (pending is null ? head < tail : pending.Count > 0)
        {
            int node;
            if (pending is null) node = _queue[head];
            else
            {
                pending.TryDequeue(out node, out var priority);
                if (priority.Cost != _costs[node]) continue;
            }
            head++; // Count expanded nodes in both search modes, excluding stale queue entries.
            var point = Position(node);
            minX = Math.Min(minX, point.X); maxX = Math.Max(maxX, point.X);
            minY = Math.Min(minY, point.Y); maxY = Math.Max(maxY, point.Y);
            bool found = false;
            if (node != origin && yieldFor is { } requester)
            {
                long dx = (long)start.X - requester.X, dy = (long)start.Y - requester.Y;
                Int128 cross = ((Int128)point.X - start.X) * dy - ((Int128)point.Y - start.Y) * dx;
                int clearance = Math.Max(body.HalfWidth, body.HalfHeight) + Math.Max((requesterBody ?? BodyShape.Default).HalfWidth, (requesterBody ?? BodyShape.Default).HalfHeight);
                found = cross * cross >= (Int128)clearance * clearance * (dx * dx + dy * dy);
            }
            else if (node != origin)
                found = TerrainGeometry.Clear(grid, point, goal, body, locomotor) && bodies.ClearSegment(token, point, goal);
            if (found && _depth[node] < PathCapacity &&
                (yieldFor is null || locomotor is null || (grid.HasSplitTerrain
                    ? TerrainGeometry.CanStop(grid, point, body, locomotor) : locomotor.At(grid, point).CanStop)))
            {
                int length = _depth[node], cursor = node;
                for (int i = length - 1; i >= 0; i--) { path[i] = Position(cursor); cursor = _parents[cursor]; }
                if (yieldFor is null && point != goal) path[length++] = goal;
                ExpandedNodes += head;
                return length;
            }
            if (_depth[node] >= PathCapacity - 1) continue;
            // Cardinal samples first, then diagonals. Every edge still has an exact swept-body check.
            for (int direction = 0; direction < 8; direction++)
            {
                int x = node % Side + (direction switch { 1 or 4 or 6 => -1, 2 or 5 or 7 => 1, _ => 0 });
                int y = node / Side + (direction switch { 0 or 4 or 5 => -1, 3 or 6 or 7 => 1, _ => 0 });
                if ((uint)x >= Side || (uint)y >= Side) continue;
                int next = y * Side + x;
                // A positive edge cannot improve a sample already reached at this cost or less.
                if (pending is null ? _parents[next] != -2 : _costs[next] <= _costs[node]) continue;
                var target = Position(next);
                if (!TerrainGeometry.Clear(grid, point, target, body, locomotor) || !bodies.ClearSegment(token, point, target)) continue;
                if (pending is not null)
                {
                    long edge = TerrainCost.Segment(grid, locomotor!, point, target);
                    if (edge == long.MaxValue) continue;
                    long cost = _costs[node] + edge;
                    if (cost >= _costs[next]) continue;
                    _costs[next] = cost; pending.Enqueue(next, (cost, next));
                }
                else _queue[tail++] = next;
                _parents[next] = node; _depth[next] = _depth[node] + 1;
            }
        }
        ExpandedNodes += head;
        // Each edge probe goes at most one sample from a visited node. Ordinary detours can also test a segment to the horizon.
        region = yieldFor.HasValue
            ? new(minX - sample, minY - sample, maxX + sample, maxY + sample)
            : new(Math.Min(minX - sample, goal.X), Math.Min(minY - sample, goal.Y),
                Math.Max(maxX + sample, goal.X), Math.Max(maxY + sample, goal.Y));
        return 0;
        WorldPosition Position(int node) => new(start.X + (node % Side - Radius) * sample,
            start.Y + (node / Side - Radius) * sample, start.Elevation);
    }
}
