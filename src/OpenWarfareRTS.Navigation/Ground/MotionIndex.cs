namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Multi-bin spatial index; broad extents and physical collision shapes are independent.</summary>
public sealed class MotionIndex(int maximumStep)
{
    internal readonly record struct BodyToken(int Index, int Generation);
    internal const int BodyRadius = 256;
    internal bool SeparateElevations { get; set; }

    public void EnableElevationSeparation() => SeparateElevations = true;
    private const int BinSize = 1024;
    private struct Body { internal EntityId Id; internal WorldPosition Start, End; internal BodyShape Shape; internal WorldBox Bins; }
    private readonly record struct Entry(int Body, int Next);
    private Body[] _bodies = [];
    private Entry[] _entries = [];
    private int[] _seen = [];
    private bool[] _cohort = [];
    private int _entryCount, _stamp, _bodyCount, _generation;
    private readonly Dictionary<EntityId, int> _byId = new();
    // Int64's default hash is X ^ Y for our packed keys, producing long chains on square maps.
    private readonly Dictionary<long, int> _heads = new(BinKeyComparer.Instance);
    private readonly List<int> _candidates = [];

    private sealed class BinKeyComparer : IEqualityComparer<long>
    {
        internal static readonly BinKeyComparer Instance = new();
        public bool Equals(long x, long y) => x == y;
        public int GetHashCode(long key)
        {
            ulong value = unchecked((ulong)key);
            value = unchecked((value ^ (value >> 30)) * 0xbf58476d1ce4e5b9UL);
            value = unchecked((value ^ (value >> 27)) * 0x94d049bb133111ebUL);
            return unchecked((int)(value ^ (value >> 31)));
        }
    }

    public void Clear(int capacity)
    {
        _heads.Clear(); _heads.EnsureCapacity(capacity); _entryCount = _bodyCount = 0;
        _byId.Clear(); _byId.EnsureCapacity(capacity);
        _generation = unchecked(_generation + 1);
        EnsureCapacity(capacity);
    }
    private void EnsureCapacity(int capacity)
    {
        if (_bodies.Length >= capacity) return;
        Array.Resize(ref _bodies, Math.Max(capacity, Math.Max(16, _bodies.Length * 2)));
        Array.Resize(ref _seen, _bodies.Length); Array.Resize(ref _cohort, _bodies.Length);
    }
    public void Add(EntityId id, WorldPosition position, BodyShape? shape = null, int broadX = -1, int broadY = -1)
    {
        int index = _bodyCount;
        EnsureCapacity(index + 1);
        _byId.Add(id, index); _bodyCount++;
        var body = shape ?? BodyShape.Default;
        if (broadX < 0) broadX = body.HalfWidth; if (broadY < 0) broadY = body.HalfHeight;
        var bins = new WorldBox(Floor(position.X - broadX), Floor(position.Y - broadY), Floor(position.X + broadX), Floor(position.Y + broadY));
        _bodies[index] = new() { Id = id, Start = position, End = position, Shape = body, Bins = bins };
        for (int y = bins.MinY; y <= bins.MaxY; y++)
            for (int x = bins.MinX; x <= bins.MaxX; x++)
            {
                if (_entries.Length == _entryCount) Array.Resize(ref _entries, Math.Max(64, _entries.Length * 2));
                long key = Key(x, y); int next = _heads.TryGetValue(key, out int head) ? head : -1;
                _entries[_entryCount] = new(index, next); _heads[key] = _entryCount++;
            }
    }
    // Tokens expire on Clear/rebuild; they never name a Frent row or a game-handle slot.
    internal BodyToken Resolve(EntityId id) => new(_byId[id], _generation);
    private ref Body BodyAt(BodyToken token)
    {
        System.Diagnostics.Debug.Assert(token.Generation == _generation && (uint)token.Index < _bodyCount);
        return ref _bodies[token.Index];
    }
    internal WorldPosition Start(EntityId id) => _bodies[_byId[id]].Start;
    internal void SetEnd(EntityId id, WorldPosition position) => SetEnd(Resolve(id), position);
    internal void SetEnd(BodyToken token, WorldPosition position) => BodyAt(token).End = position;
    internal BodyShape Shape(BodyToken token) => BodyAt(token).Shape;
    internal void SetCohort(ReadOnlySpan<EntityId> members)
    {
        Array.Clear(_cohort, 0, _bodyCount);
        foreach (var id in members) _cohort[_byId[id]] = true;
    }
    public void Query(WorldPosition from, WorldPosition to, int radius, List<EntityId> result)
    {
        QuerySlots(from, to, radius, _candidates); result.Clear();
        foreach (int index in _candidates) result.Add(_bodies[index].Id);
    }
    // Only for soft avoidance on an index built in canonical ID order. Exact physical queries remain unlimited.
    internal void QueryLimited(WorldPosition point, int radius, int limit, List<EntityId> result)
    {
        QuerySlots(point, point, radius, _candidates, limit); result.Clear();
        foreach (int index in _candidates) result.Add(_bodies[index].Id);
    }
    private void QuerySlots(WorldPosition from, WorldPosition to, int radius, List<int> result, int limit = int.MaxValue)
    {
        result.Clear(); int padding = radius + maximumStep;
        int minX = Floor(Math.Min(from.X, to.X) - padding), maxX = Floor(Math.Max(from.X, to.X) + padding);
        int minY = Floor(Math.Min(from.Y, to.Y) - padding), maxY = Floor(Math.Max(from.Y, to.Y) + padding);
        long area = (long)(maxX - minX + 1) * (maxY - minY + 1);
        // Large sparse queries can test each indexed extent once instead of visiting empty bins.
        if (limit == int.MaxValue && area > Math.Max(4096, 4L * _bodyCount))
        {
            for (int i = 0; i < _bodyCount; i++)
            {
                var bins = _bodies[i].Bins;
                if (bins.MinX <= maxX && bins.MaxX >= minX && bins.MinY <= maxY && bins.MaxY >= minY)
                    result.Add(i);
            }
            return;
        }
        if (_stamp == int.MaxValue) { Array.Clear(_seen); _stamp = 0; } _stamp++;
        for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                if (!_heads.TryGetValue(Key(x, y), out int next)) continue;
                for (; next >= 0; next = _entries[next].Next)
                {
                    int index = _entries[next].Body;
                    if (_seen[index] == _stamp) continue;
                    _seen[index] = _stamp; result.Add(index);
                    if (result.Count == limit) return;
                }
            }
    }
    internal bool ClearSegment(BodyToken token, WorldPosition from, WorldPosition to, EntityId ignore = default)
    {
        int index = token.Index;
        var shape = BodyAt(token).Shape; QuerySlots(from, to, Math.Max(shape.HalfWidth, shape.HalfHeight), _candidates);
        foreach (int other in _candidates)
            if (other != index && _bodies[other].Id != ignore && HeightsOverlap(from, to, _bodies[other].End, _bodies[other].End) &&
                BodyGeometry.Overlap(from, to, shape, _bodies[other].End, _bodies[other].End, _bodies[other].Shape)) return false;
        return true;
    }

    internal readonly record struct CollisionBody(WorldPosition End, BodyShape Shape, WorldBox Bins);

    internal int CopyCollisionWindow(BodyToken token, WorldBox region, Span<CollisionBody> destination)
    {
        int index = token.Index;
        var shape = BodyAt(token).Shape;
        QuerySlots(new(region.MinX, region.MinY), new(region.MaxX, region.MaxY),
            Math.Max(shape.HalfWidth, shape.HalfHeight), _candidates);
        int count = 0;
        foreach (int candidate in _candidates)
        {
            if (candidate == index) continue;
            ref var body = ref _bodies[candidate];
            int x = shape.HalfWidth + body.Shape.HalfWidth, y = shape.HalfHeight + body.Shape.HalfHeight;
            if (body.End.X + x < region.MinX || body.End.X - x > region.MaxX ||
                body.End.Y + y < region.MinY || body.End.Y - y > region.MaxY) continue;
            if (count == destination.Length) return -1;
            destination[count++] = new(body.End, body.Shape, body.Bins);
        }
        return count;
    }

    internal bool ClearMove(EntityId id, WorldPosition destination, out EntityId blocker, bool ignoreCohort = false)
        => ClearMove(Resolve(id), destination, out blocker, ignoreCohort);
    internal bool ClearMove(BodyToken token, WorldPosition destination, out EntityId blocker, bool ignoreCohort = false)
    {
        int index = token.Index; var actor = BodyAt(token);
        QuerySlots(actor.Start, destination, Math.Max(actor.Shape.HalfWidth, actor.Shape.HalfHeight), _candidates); blocker = default;
        foreach (int other in _candidates)
        {
            if (other == index || ignoreCohort && _cohort[other]) continue;
            ref var body = ref _bodies[other];
            if (HeightsOverlap(actor.Start, destination, body.Start, body.End) &&
                BodyGeometry.Overlap(actor.Start, destination, actor.Shape, body.Start, body.End, body.Shape) &&
                (blocker.Value == 0 || body.Id.Value < blocker.Value)) blocker = body.Id;
        }
        return blocker.Value == 0;
    }
    public bool ClearPlacement(WorldPosition position, out EntityId blocker, BodyShape? shape = null, EntityId ignore = default,
        Predicate<EntityId>? blocks = null)
    {
        var actor = shape ?? BodyShape.Default;
        QuerySlots(position, position, Math.Max(actor.HalfWidth, actor.HalfHeight), _candidates); blocker = default;
        foreach (int other in _candidates)
            if (_bodies[other].Id != ignore && HeightsOverlap(position, position, _bodies[other].End, _bodies[other].End) &&
                BodyGeometry.Overlap(position, position, actor, _bodies[other].End, _bodies[other].End, _bodies[other].Shape) &&
                (blocker.Value == 0 || _bodies[other].Id.Value < blocker.Value) && blocks?.Invoke(_bodies[other].Id) != false) blocker = _bodies[other].Id;
        return blocker.Value == 0;
    }
    private bool HeightsOverlap(WorldPosition a0, WorldPosition a1, WorldPosition b0, WorldPosition b1) =>
        !SeparateElevations ||
        Math.Max(a0.Elevation, a1.Elevation) + 512 > Math.Min(b0.Elevation, b1.Elevation) &&
        Math.Max(b0.Elevation, b1.Elevation) + 512 > Math.Min(a0.Elevation, a1.Elevation);
    private static int Floor(int value) => value >= 0 ? value / BinSize : (value - BinSize + 1) / BinSize;
    private static long Key(int x, int y) => ((long)x << 32) | (uint)y;
}
