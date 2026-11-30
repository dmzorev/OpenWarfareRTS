using System.Diagnostics;

namespace OpenWarfareRTS.Core.Navigation.Routing;

// Experimental cache. A certified terrain tile is clear for every body center inside it.
internal sealed class AddressedClearance
{
    private readonly NavigationGrid _terrain;
    private readonly Locomotor _profile;
    private readonly int _paddingX, _paddingY;
    private readonly byte[] _points, _horizontal, _vertical, _tiles;
    private long _ticks;
    private int _sweeps, _tileChecks;

    internal AddressedClearance(NavigationGrid terrain, Locomotor profile, int nodeCount)
    {
        long started = Stopwatch.GetTimestamp();
        _terrain = terrain;
        _profile = profile;
        _points = new byte[nodeCount];
        _horizontal = new byte[nodeCount];
        _vertical = new byte[nodeCount];
        _paddingX = (profile.Body.HalfWidth + terrain.CellSize - 1) / terrain.CellSize;
        _paddingY = (profile.Body.HalfHeight + terrain.CellSize - 1) / terrain.CellSize;
        _tiles = terrain.HasGeometry || terrain.SolidCliffs || terrain.CellSize < RouteGeometry.ExactStep
            ? [] : new byte[terrain.CellCount];
        _ticks = Stopwatch.GetTimestamp() - started;
    }

    internal int Bytes => _points.Length + _horizontal.Length + _vertical.Length + _tiles.Length;
    internal long Ticks => Interlocked.Read(ref _ticks);
    internal int Sweeps => _sweeps;
    internal int TileChecks => _tileChecks;

    internal bool Open(RouteGeometry geometry, int cell, CancellationToken token)
    {
        ref byte entry = ref _points[cell];
        byte value = Volatile.Read(ref entry);
        if (value != 0) return value == 2;
        token.ThrowIfCancellationRequested();
        var point = geometry.Point(cell);
        bool clear = Certified(point) || Sweep(point, point);
        Volatile.Write(ref entry, clear ? (byte)2 : (byte)1);
        return clear;
    }

    internal bool Edge(RouteGeometry geometry, int a, int b, CancellationToken token)
    {
        // The full mask computes each edge once, in the positive X or Y direction.
        int from = Math.Min(a, b), to = Math.Max(a, b);
        ref byte entry = ref (to - from == geometry.Nodes.Width ? ref _vertical[from] : ref _horizontal[from]);
        byte value = Volatile.Read(ref entry);
        if (value != 0) return value == 2;
        token.ThrowIfCancellationRequested();
        var start = geometry.Point(from);
        var end = geometry.Point(to);
        bool clear = Certified(start) && Certified(end) || Sweep(start, end);
        Volatile.Write(ref entry, clear ? (byte)2 : (byte)1);
        return clear;
    }

    private bool Certified(WorldPosition point)
    {
        if (_tiles.Length == 0) return false;
        int size = _terrain.CellSize;
        int x = point.X / size, y = point.Y / size;
        if (x < _paddingX || y < _paddingY || x >= _terrain.Width - _paddingX || y >= _terrain.Height - _paddingY)
            return false;
        ref byte entry = ref _tiles[y * _terrain.Width + x];
        byte value = Volatile.Read(ref entry);
        if (value != 0) return value == 2;
        long started = Stopwatch.GetTimestamp();
        bool clear = TileClear(x, y);
        Interlocked.Add(ref _ticks, Stopwatch.GetTimestamp() - started);
        Interlocked.Increment(ref _tileChecks);
        Volatile.Write(ref entry, clear ? (byte)2 : (byte)1);
        return clear;
    }

    private bool TileClear(int x, int y)
    {
        for (int row = y - _paddingY; row <= y + _paddingY; row++)
            for (int col = x - _paddingX; col <= x + _paddingX; col++)
            {
                int cell = row * _terrain.Width + col;
                if (_terrain.IsBlocked(cell) || !_profile.Rules[_terrain.TerrainAt(cell)].Traverse) return false;
            }
        return true;
    }

    private bool Sweep(WorldPosition from, WorldPosition to)
    {
        long started = Stopwatch.GetTimestamp();
        bool clear = TerrainGeometry.Clear(_terrain, from, to, _profile.Body, _profile);
        Interlocked.Add(ref _ticks, Stopwatch.GetTimestamp() - started);
        Interlocked.Increment(ref _sweeps);
        return clear;
    }
}
