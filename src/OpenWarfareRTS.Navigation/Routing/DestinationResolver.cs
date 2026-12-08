using System.Buffers;

namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Static reachability and nearest legal stopping points; mobile occupancy is deliberately excluded.</summary>
public sealed class DestinationResolver
{
    public NavigationGrid Grid { get; }
    public Locomotor Profile { get; }
    internal RouteGeometry Geometry { get; }
    internal long ComponentBuildTicks { get; private set; }
    internal int ComponentFloods { get; private set; }
    internal int ComponentNodes { get; private set; }
    public int NodeAt(WorldPosition point, CancellationToken token = default) => Geometry.Anchor(point, token);
    public int ComponentAt(WorldPosition point, CancellationToken token = default) { int n = NodeAt(point, token); return n < 0 ? 0 : Component(n, token); }
    private int[]? _components;
    private bool[] _stoppable = [];
    private readonly Dictionary<int, bool>? _addressedStops;
    private Dictionary<int, int>? _partitionOrdinals;
    private int _partitionCursor;
    private readonly Dictionary<(int Component, int X, int Y), WorldPosition?> _cache = new();
    private readonly Queue<(int Component, int X, int Y)> _cacheOrder = new();
    public DestinationResolver(NavigationGrid grid, Locomotor profile, bool exactGeometry = false)
        : this(grid, profile, exactGeometry, addressed: false) { }

    internal DestinationResolver(NavigationGrid grid, Locomotor profile, bool exactGeometry, bool addressed)
    {
        ArgumentNullException.ThrowIfNull(grid); ArgumentNullException.ThrowIfNull(profile);
        if (profile.Rules.Count <= grid.MaximumTerrain) throw new ArgumentException("Profile does not cover this terrain.");
        Grid = grid; Profile = profile; Geometry = new(grid, profile, exactGeometry || grid.HasSplitTerrain, addressed);
        if (addressed && Geometry.Exact) _addressedStops = new();
    }
    public int Component(int cell, CancellationToken token = default)
    {
        if ((uint)cell >= Geometry.Nodes.CellCount) throw new ArgumentOutOfRangeException(nameof(cell));
        token.ThrowIfCancellationRequested();
        if (_addressedStops is not null) return PrepareComponent(cell, token);
        if (_components is null)
        {
            long clearanceBefore = Geometry.ClearanceBuildTicks;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var labels = new int[Geometry.Nodes.CellCount]; int component = 0, nodes = 0; var stoppable = new List<bool> { false };
            int[] queue = ArrayPool<int>.Shared.Rent(Geometry.Nodes.CellCount);
            try
            {
                for (int seed = 0; seed < labels.Length; seed++)
                {
                    if ((seed & 4095) == 0) token.ThrowIfCancellationRequested();
                    if (labels[seed] != 0 || !Geometry.Open(seed, token)) continue;
                    int tail = 0;
                    stoppable.Add(Flood(seed, ++component, labels, queue, ref tail, token));
                    nodes += tail;
                }
            }
            finally { ArrayPool<int>.Shared.Return(queue); }
            _stoppable = stoppable.ToArray(); _components = labels;
            ComponentFloods = component;
            ComponentNodes = nodes;
            RecordBuildTime(started, clearanceBefore);
        }
        return _components[cell];
    }

    private int PrepareComponent(int cell, CancellationToken token)
    {
        var labels = _components ??= new int[Geometry.Nodes.CellCount];
        if (labels[cell] != 0) return labels[cell];
        if (!Geometry.Open(cell, token)) return 0;
        long clearanceBefore = Geometry.ClearanceBuildTicks;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int[] queue = ArrayPool<int>.Shared.Rent(labels.Length);
        int count = 0;
        int label = 0;
        try
        {
            bool hasStop = Flood(cell, -1, labels, queue, ref count, token);
            // Preserve the ordering of the full pass independently of the order of requests.
            int first = cell;
            for (int i = 1; i < count; i++) first = Math.Min(first, queue[i]);
            _addressedStops!.Add(first + 1, hasStop);
            label = first + 1;
            ComponentFloods++;
            ComponentNodes += count;
        }
        finally
        {
            // An interrupted flood leaves its labels available for a later retry.
            for (int i = 0; i < count; i++) labels[queue[i]] = label;
            ArrayPool<int>.Shared.Return(queue);
        }
        RecordBuildTime(started, clearanceBefore);
        return label;
    }

    private bool Flood(int seed, int label, int[] labels, int[] queue, ref int tail, CancellationToken token)
    {
        int head = 0;
        queue[tail++] = seed;
        labels[seed] = label;
        bool hasStop = false;
        while (head < tail)
        {
            if ((head & 4095) == 0) token.ThrowIfCancellationRequested();
            int current = queue[head++];
            hasStop = hasStop || Geometry.Stop(current);
            for (int d = 0; d < 4; d++)
            {
                int next = Geometry.Neighbor(current, d);
                if (next < 0 || labels[next] != 0 || !Geometry.Edge(current, next, token)) continue;
                labels[next] = label; queue[tail++] = next;
            }
        }
        return hasStop;
    }

    private void RecordBuildTime(long started, long clearanceBefore) =>
        ComponentBuildTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started -
            (Geometry.ClearanceBuildTicks - clearanceBefore);

    private bool HasStop(int component) => _addressedStops is null ? _stoppable[component] : _addressedStops[component];

    // Callers supply a fully flooded component from Component or ComponentAt.
    internal bool InComponent(int node, int component, CancellationToken token)
    {
        if (node < 0) return false;
        token.ThrowIfCancellationRequested();
        return _components![node] == component;
    }
    internal bool InComponent(WorldPosition point, int component, CancellationToken token) =>
        InComponent(NodeAt(point, token), component, token);

    internal int ComponentForPartition(int node, CancellationToken token)
    {
        if (node < 0) return 0;
        int label = Component(node, token);
        if (_addressedStops is null || label == 0) return label;
        // Group splitting can compare ordinals from different bodies sharing a locomotor ID.
        var ordinals = _partitionOrdinals ??= new();
        while (_partitionCursor < label)
        {
            int first = _partitionCursor + 1;
            if (Component(_partitionCursor, token) == first) ordinals.Add(first, ordinals.Count + 1);
            _partitionCursor++;
        }
        return ordinals[label];
    }

    public bool CanStop(WorldPosition point) => TerrainGeometry.CanStop(Grid, point, Profile.Body, Profile);
    public bool CanReach(WorldPosition source, WorldPosition destination, CancellationToken token = default)
    {
        if (TerrainGeometry.Clear(Grid, source, destination, Profile.Body, Profile)) return true;
        int component = ComponentAt(source, token);
        return component > 0 && InComponent(destination, component, token);
    }
    public bool HasStoppingTerrain(WorldPosition source, CancellationToken token = default)
    { int component = ComponentAt(source, token); return component > 0 && HasStop(component); }
    public bool Resolve(WorldPosition source, WorldPosition requested, out WorldPosition result, CancellationToken token = default)
    {
        result = default;
        bool canStop = CanStop(requested);
        if (canStop && TerrainGeometry.Clear(Grid, source, requested, Profile.Body, Profile)) { result = requested; return true; }
        int component = ComponentAt(source, token);
        if (component == 0 || !HasStop(component)) return false;
        var key = (component, requested.X, requested.Y);
        if (!_cache.TryGetValue(key, out var cached))
        {
            if (canStop && InComponent(requested, component, token)) { result = requested; return true; }
            cached = Nearest(Grid, requested, p => CanStop(p) && InComponent(p, component, token), token, Profile.Body);
            if (_cacheOrder.Count == 128) _cache.Remove(_cacheOrder.Dequeue());
            _cacheOrder.Enqueue(key); _cache.Add(key, cached);
        }
        if (cached is not { } point) return false;
        result = point with { Elevation = requested.Elevation }; return true;
    }
    internal bool ResolveWithin(WorldPosition source, WorldPosition requested, int radius,
        Func<WorldPosition, bool> accept, out WorldPosition result, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        var nearest = Nearest(Grid, requested, point => CanStop(point) && accept(point) &&
            CanReach(source, point, token), token, Profile.Body, radius);
        result = nearest.GetValueOrDefault();
        return nearest.HasValue;
    }

    internal static WorldPosition? Nearest(NavigationGrid grid, WorldPosition requested, Func<WorldPosition, bool> valid,
        CancellationToken token, BodyShape? body = null, int? radius = null)
    {
        WorldPosition? best = null;
        long distance = radius is { } limit ? (long)limit * limit : long.MaxValue;
        int size = grid.CellSize, inset = Math.Min(size / 2, Math.Max((body ?? BodyShape.Default).HalfWidth, (body ?? BodyShape.Default).HalfHeight) + 1);
        int visited = 0;
        if (inset == 0)
        {
            // On a one-unit grid the inset samples can extend across a cell edge. Keep their original scan order.
            int minX = 0, minY = 0, maxX = grid.Width - 1, maxY = grid.Height - 1;
            if (radius is { } reach)
            {
                minX = (int)Math.Max(0, (long)requested.X - reach - 1);
                minY = (int)Math.Max(0, (long)requested.Y - reach - 1);
                maxX = (int)Math.Min(maxX, (long)requested.X + reach);
                maxY = (int)Math.Min(maxY, (long)requested.Y + reach);
            }
            for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                    Visit(x, y);
            return best;
        }

        int left = Math.Clamp(requested.X / size, 0, grid.Width - 1), right = left;
        int top = Math.Clamp(requested.Y / size, 0, grid.Height - 1), bottom = top;
        Visit(left, top);
        while (true)
        {
            long outside = long.MaxValue;
            if (left > 0) outside = (long)requested.X - (left * size - 1);
            if (right < grid.Width - 1) outside = Math.Min(outside, (long)(right + 1) * size - requested.X);
            if (top > 0) outside = Math.Min(outside, (long)requested.Y - (top * size - 1));
            if (bottom < grid.Height - 1) outside = Math.Min(outside, (long)(bottom + 1) * size - requested.Y);
            // The nearest unvisited strip bounds every remaining sample. Keep ties for the Y/X rule.
            if (outside == long.MaxValue || outside * outside > distance) return best;

            if (left > 0)
            {
                left--;
                for (int y = top; y <= bottom; y++) Visit(left, y);
            }
            if (right < grid.Width - 1)
            {
                right++;
                for (int y = top; y <= bottom; y++) Visit(right, y);
            }
            if (top > 0)
            {
                top--;
                for (int x = left; x <= right; x++) Visit(x, top);
            }
            if (bottom < grid.Height - 1)
            {
                bottom++;
                for (int x = left; x <= right; x++) Visit(x, bottom);
            }
        }

        void Visit(int cellX, int cellY)
        {
            if ((visited++ & 1023) == 0) token.ThrowIfCancellationRequested();
            int left = cellX * size, top = cellY * size;
            Span<int> xs = stackalloc int[3], ys = stackalloc int[3];
            xs[0] = Math.Clamp(requested.X, left, left + size - 1); ys[0] = Math.Clamp(requested.Y, top, top + size - 1);
            long dx = (long)xs[0] - requested.X, dy = (long)ys[0] - requested.Y;
            if (dx * dx + dy * dy > distance) return;
            int columns = 1, rows = 1;
            AddSample(xs, ref columns, Math.Clamp(requested.X, left + inset, left + size - inset));
            AddSample(xs, ref columns, left + size / 2);
            AddSample(ys, ref rows, Math.Clamp(requested.Y, top + inset, top + size - inset));
            AddSample(ys, ref rows, top + size / 2);
            for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
            {
                var candidate = new WorldPosition(xs[x], ys[y], requested.Elevation);
                dx = (long)candidate.X - requested.X; dy = (long)candidate.Y - requested.Y; long next = dx * dx + dy * dy;
                if (next > distance || next == distance && best is { } old && (candidate.Y > old.Y || candidate.Y == old.Y && candidate.X >= old.X)) continue;
                if (!valid(candidate)) continue;
                best = candidate; distance = next;
            }
        }

        static void AddSample(Span<int> samples, ref int count, int point)
        {
            if (!samples[..count].Contains(point)) samples[count++] = point;
        }
    }
}
