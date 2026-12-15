namespace OpenWarfareRTS.Core.Navigation.Routing;

/// <summary>Reusable configuration-space samples. Terrain sampling does not choose the exact-mode route lattice.</summary>
internal sealed class RouteGeometry
{
    internal const int ExactStep = 512;
    internal NavigationGrid Terrain { get; }
    internal NavigationGrid Nodes { get; }
    internal Locomotor Profile { get; }
    internal bool Exact { get; }
    internal long ClearanceBuildTicks => _clearanceBuildTicks + (_addressed?.Ticks ?? 0);
    internal int ClearanceBytes => _clearance?.Length ?? _addressed?.Bytes ?? 0;
    internal int AddressedSweeps => _addressed?.Sweeps ?? 0;
    internal int AddressedTileChecks => _addressed?.TileChecks ?? 0;
    private long _clearanceBuildTicks;
    private readonly bool _useAddressed;
    private readonly int _offset;
    private AddressedClearance? _addressed;
    private byte[]? _clearance;
    internal RouteGeometry(NavigationGrid terrain, Locomotor profile, bool exact = false, bool addressed = false, bool useTerrainSamples = false)
    {
        Terrain = terrain; Profile = profile; Exact = exact;
        _useAddressed = addressed;
        if (!exact || useTerrainSamples) { Nodes = terrain; return; }
        // Quarter-cell samples both clip the walls of a one-cell lane for these bodies.
        // Shift the same lattice onto cell centers and edges, keeping its size and stride.
        if (terrain.CellSize == 2 * ExactStep && profile.CenterRouteSamples)
            _offset = ExactStep / 2;
        int width = terrain.Width * terrain.CellSize, height = terrain.Height * terrain.CellSize;
        // A fixed lattice is a bounded planner, not a complete continuous visibility graph.
        Nodes = new((width + ExactStep - 1) / ExactStep, (height + ExactStep - 1) / ExactStep, cellSize: ExactStep);
    }
    internal int Neighbor(int cell, int direction) => GridNeighbors.Neighbor(Nodes, cell, direction);
    internal WorldPosition Point(int cell)
    {
        var p = Nodes.Center(cell);
        return new(p.X + _offset, p.Y + _offset);
    }
    internal int Cell(WorldPosition point) => _offset == 0 ? Nodes.CellAt(point) :
        Nodes.CellAt(new(Math.Max(0, point.X - _offset), Math.Max(0, point.Y - _offset)));
    internal bool Open(int cell, CancellationToken token = default)
    {
        if (!Exact) return !Terrain.IsBlocked(cell) && Profile.At(Terrain, cell).Traverse;
        Prepare(token);
        return _addressed?.Open(this, cell, token) ?? ((_clearance![cell] & 1) != 0);
    }
    internal bool Edge(int a, int b, CancellationToken token = default)
    {
        if (b < 0 || !Open(a, token) || !Open(b, token)) return false;
        if (!Exact) return true;
        if (_addressed is { } addressed) return addressed.Edge(this, a, b, token);
        int d = b - a; int direction = d == -Nodes.Width ? 0 : d == -1 ? 1 : d == 1 ? 2 : 3;
        return (_clearance![a] & (2 << direction)) != 0;
    }
    internal long Cost(int a, int b) => !Exact ? TerrainCost.Edge(Terrain, Profile, a, b) : TerrainCost.Segment(Terrain, Profile, Point(a), Point(b));
    internal bool Stop(int cell) => Open(cell) && (Exact ? TerrainGeometry.CanStop(Terrain, Point(cell), Profile.Body, Profile) : Profile.At(Terrain, cell).CanStop);
    internal void Prepare(CancellationToken token)
    {
        if (!Exact || _clearance is not null || _addressed is not null) return;
        if (_useAddressed)
        {
            token.ThrowIfCancellationRequested();
            _addressed = new(Terrain, Profile, Nodes.CellCount);
            return;
        }
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        var cells = new byte[Nodes.CellCount];
        for (int i = 0; i < cells.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var p = Point(i); if (TerrainGeometry.Clear(Terrain, p, p, Profile.Body, Profile)) cells[i] = 1;
        }
        for (int i = 0; i < cells.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            if ((cells[i] & 1) == 0) continue;
            for (int d = 2; d <= 3; d++)
            {
                int next = Neighbor(i, d); if (next < 0 || (cells[next] & 1) == 0) continue;
                if (!TerrainGeometry.Clear(Terrain, Point(i), Point(next), Profile.Body, Profile)) continue;
                cells[i] |= (byte)(2 << d); cells[next] |= (byte)(2 << (d == 2 ? 1 : 0));
            }
        }
        _clearance = cells;
        _clearanceBuildTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
    }
    internal int Anchor(WorldPosition point, CancellationToken token = default)
    {
        if (!Exact) return Cell(point);
        int root = Cell(point), rootX = root % Nodes.Width, rootY = root / Nodes.Width;
        int step = Nodes.CellSize;
        int nearest = NearestSample(point, root);
        if (Open(nearest, token) && TerrainGeometry.Clear(Terrain, point, Point(nearest), Profile.Body, Profile)) return nearest;

        int best = -1; long distance = long.MaxValue;
        int reach = Math.Max(2, (Math.Max(Profile.Body.HalfWidth, Profile.Body.HalfHeight) + step - 1) / step + 1);
        for (int y = Math.Max(0, rootY - reach); y <= Math.Min(Nodes.Height - 1, rootY + reach); y++)
            for (int x = Math.Max(0, rootX - reach); x <= Math.Min(Nodes.Width - 1, rootX + reach); x++)
            {
                int cell = y * Nodes.Width + x;
                if (cell == nearest) continue;
                var p = Point(cell); long dx = (long)p.X - point.X, dy = (long)p.Y - point.Y, squared = dx * dx + dy * dy;
                if (squared > distance || squared == distance && cell >= best || !Open(cell, token) ||
                    !TerrainGeometry.Clear(Terrain, point, p, Profile.Body, Profile)) continue;
                best = cell; distance = squared;
            }
        return best;
    }

    internal int NearestSampleIfClear(WorldPosition point)
    {
        int cell = NearestSample(point, Cell(point));
        var sample = Point(cell);
        return TerrainGeometry.Clear(Terrain, sample, sample, Profile.Body, Profile) &&
            TerrainGeometry.Clear(Terrain, point, sample, Profile.Body, Profile) ? cell : -1;
    }

    private int NearestSample(WorldPosition point, int root)
    {
        int step = Nodes.CellSize;
        if ((step & 1) != 0) return root;
        int x = root % Nodes.Width, y = root / Nodes.Width;
        // A point on a boundary between equally close samples prefers the lower row, then the lower column.
        if (y > 0 && point.Y == y * step + _offset) root -= Nodes.Width;
        if (x > 0 && point.X == x * step + _offset) root--;
        return root;
    }
}
