using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Rendering;

/// <summary>Local match history. Only the last destroyed footprint on each patch of ground survives.</summary>
internal sealed class TerrainFoundations
{
    private readonly record struct Patch(WorldPosition Center, Rect2 Pad, TerrainFoundationMesh.Debris? Debris,
        TerrainFoundationSlab.Piece? Slab, int Turns);

    private sealed class History
    {
        public readonly Dictionary<Vector2I, Patch> Known = [], Unseen = [];
        public long Tick = -1;
        public bool Changed;
    }

    private const int ChunkSize = 16;
    private readonly Dictionary<uint, History> _histories = [];
    private readonly Dictionary<Vector2I, MeshInstance3D> _meshes = [];
    private Dictionary<Vector2I, Patch> _displayed = [], _next = [];
    private readonly HashSet<Vector2I> _occupied = [], _dirtyChunks = [];
    private readonly List<Vector2I> _changed = [];
    private readonly NavigationGrid _grid;
    private readonly MeshInstance3D _ground;
    private readonly ShaderMaterial _surface;
    private readonly ImageTexture _mask = new();
    private readonly byte[] _pixels;
    private readonly int _width, _height;
    private readonly float _scale;
    private HashSet<Rect2> _pads = [], _pendingPads = [];
    private readonly ShaderMaterial _material;
    private readonly float _size;
    private History? _current;
    internal bool Dirty { get; private set; }
    internal int VisibleCells => _displayed.Count;
    internal IReadOnlySet<Rect2> Pads => _pads;

    internal TerrainFoundations(NavigationGrid grid, MeshInstance3D ground, FogWorldView? fog)
    {
        _grid = grid;
        _ground = ground;
        _size = (float)grid.CellSize / WorldPosition.UnitsPerCell;
        const string path = "res://content/terrain/materials/";
        _material = new() { Shader = GD.Load<Shader>(path + "foundation.gdshader") };
        _material.SetShaderParameter("soil", GD.Load<Texture2D>(path + "loam.png"));
        _material.SetShaderParameter("gravel", GD.Load<Texture2D>(path + "talus.png"));
        _material.SetShaderParameter("map_size", new Vector2(grid.Width, grid.Height) * _size);
        fog?.UseSurfaceFog(_material);

        // A separate mask leaves the authored road atlas intact on observer changes.
        _scale = Math.Min(6f, 1024f / Math.Max(grid.Width, grid.Height));
        _width = Mathf.CeilToInt(grid.Width * _scale);
        _height = Mathf.CeilToInt(grid.Height * _scale);
        _pixels = new byte[_width * _height * 2];
        if (ground.Mesh is not null && ground.GetActiveMaterial(0) is ShaderMaterial terrain &&
            terrain.Shader.ResourcePath == path + "terrain_blend.gdshader")
            _surface = terrain;
        else
        {
            // The procedural sandbox has a plain ground material without the road layer.
            _surface = (ShaderMaterial)_material.Duplicate();
            _surface.SetShaderParameter("overlay", true);
            fog?.UseSurfaceFog(_surface);
            ground.MaterialOverlay = _surface;
        }
    }

    private static Rect2 Pad(FootprintDefinition footprint, WorldPosition point, Rect2 visual)
    {
        var half = new Vector2(footprint.HalfWidth, footprint.HalfHeight) / WorldPosition.UnitsPerCell;
        var center = new Vector2(point.X, point.Y) / WorldPosition.UnitsPerCell;
        var bounds = new Rect2(center - half, 2 * half);
        return (visual.HasArea() ? bounds.Merge(visual) : bounds).Grow(.38f);
    }

    internal Rect2 Pave(FootprintDefinition footprint, WorldPosition point, Rect2 visual)
    {
        var pad = Pad(footprint, point, visual);
        _pendingPads.Add(pad);
        return pad;
    }

    private void UpdatePads()
    {
        if (_dirtyChunks.Count != 0 || !_pads.SetEquals(_pendingPads))
        {
            (_pads, _pendingPads) = (_pendingPads, _pads);
            Array.Clear(_pixels);
            foreach (var pad in _pads)
                RoadMask.PaintYard(new(pad.Position / _size, pad.Size / _size), _pixels, _width, _height, _scale, 2);
            // Green is a soft contact shadow, limited to visible piles of debris.
            foreach (var (cell, patch) in _displayed)
            {
                if (patch.Debris is not { } debris) continue;
                var center = (Vector2)cell + debris.Offset;
                RoadMask.PaintYard(new(center - Vector2.One * .12f, Vector2.One * .24f),
                    _pixels.AsSpan(1), _width, _height, _scale, 2);
            }
            using var image = Image.CreateFromData(_width, _height, false, Image.Format.Rg8, _pixels);
            if (_mask.GetWidth() == 0)
            {
                _mask.SetImage(image);
                _surface.SetShaderParameter("foundation_mask", _mask);
                _material.SetShaderParameter("foundation_mask", _mask);
            }
            else _mask.Update(image);
            _surface.SetShaderParameter("has_foundations", _pads.Count > 0);
        }
        _pendingPads.Clear();
    }

    private History For(uint viewer)
    {
        if (!_histories.TryGetValue(viewer, out var history)) _histories.Add(viewer, history = new());
        return history;
    }

    internal void Destroy(WorldEvent e, UnitDefinition type, Rect2 visual, TerrainFoundationSlab? slab)
    {
        if (type.Footprint is null) return;
        var footprint = type.WithRotation(e.QuarterTurns).Footprint!;
        var pad = Pad(footprint, e.Position, visual);
        int size = _grid.CellSize;
        int seed = unchecked((int)e.Tick * 397 ^ (int)e.Entity.Value);
        // Roll once per cell and share the result, including empty cells, with all observers.
        var patches = new List<(Vector2I Cell, Patch Patch)>();
        foreach (var stamp in footprint.Cells)
        {
            var box = footprint.Bounds(stamp, e.Position);
            for (int y = box.MinY / size; y < box.MaxY / size; y++)
            for (int x = box.MinX / size; x < box.MaxX / size; x++)
            {
                if ((uint)x >= _grid.Width || (uint)y >= _grid.Height) continue;
                var cell = new Vector2I(x, y);
                var piece = footprint.CellSize == size ? slab?.At(stamp.X, stamp.Y, e.QuarterTurns) : null;
                var debris = TerrainFoundationMesh.Scatter(cell, seed, stamp.Navigation);
                patches.Add((cell, new(e.Position, pad, debris, piece, e.QuarterTurns)));
            }
        }

        // Capture the audience at emission, even if the observer switches before the next frame.
        Remember(For(0), true);
        if (e.Visibility is { } visibility)
            foreach (uint player in visibility.Players)
                Remember(For(player), e.ForViewer(player) is { UnitType: >= 0 });

        void Remember(History history, bool known)
        {
            foreach (var (cell, patch) in patches)
            {
                if (known)
                {
                    history.Unseen.Remove(cell);
                    history.Known[cell] = patch;
                    history.Changed = true;
                }
                else history.Unseen[cell] = patch;
            }
        }
    }

    internal void Observe(FrameExchange.FrameLease frame)
    {
        var history = For(frame.Viewer);
        if (history.Tick != frame.Tick && history.Unseen.Count != 0)
        {
            foreach (var (cell, patch) in history.Unseen)
                if (FiringEffectsView.Visible(frame, patch.Center))
                {
                    history.Known[cell] = patch;
                    _changed.Add(cell);
                }
            foreach (var cell in _changed) history.Unseen.Remove(cell);
            history.Changed |= _changed.Count != 0;
            _changed.Clear();
        }
        history.Tick = frame.Tick;
        Dirty |= history != _current || history.Changed;
        history.Changed = false;
        _current = history;
    }

    internal void Occupy(Rect2 rect)
    {
        if (_current is not { Known.Count: > 0 }) return;
        var first = (Vector2I)(rect.Position / _size).Floor();
        var end = (Vector2I)(rect.End / _size).Ceil();
        for (int y = first.Y; y < end.Y; y++)
        for (int x = first.X; x < end.X; x++) _occupied.Add(new(x, y));
    }

    internal void Apply(Action<Rect2> clear)
    {
        if (_current is null) return;
        foreach (var (cell, patch) in _current.Known)
        {
            if (_pendingPads.Add(patch.Pad)) clear(patch.Pad);
            if (!_occupied.Contains(cell)) _next[cell] = patch;
        }
        foreach (var cell in _displayed.Keys)
            if (!_next.ContainsKey(cell)) _dirtyChunks.Add(cell / ChunkSize);
        foreach (var (cell, patch) in _next)
            if (!_displayed.TryGetValue(cell, out var old) || patch != old) _dirtyChunks.Add(cell / ChunkSize);
        (_displayed, _next) = (_next, _displayed);
        _next.Clear();
        _occupied.Clear();
        UpdatePads();
        foreach (var chunk in _dirtyChunks) Rebuild(chunk);
        _dirtyChunks.Clear();
        Dirty = false;
    }

    private void Rebuild(Vector2I chunk)
    {
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        var origin = chunk * ChunkSize;
        bool any = false;
        for (int y = origin.Y; y < origin.Y + ChunkSize; y++)
        for (int x = origin.X; x < origin.X + ChunkSize; x++)
        {
            var cell = new Vector2I(x, y);
            if (!_displayed.TryGetValue(cell, out var patch)) continue;
            if (patch.Slab is { Height: > 0 } slab)
            {
                slab.Add(tool, _grid, cell, patch.Turns);
                any = true;
            }
            if (patch.Debris is { } debris)
            {
                TerrainFoundationMesh.Add(tool, _grid, cell, debris, patch.Slab?.Height ?? 0);
                any = true;
            }
        }
        if (!any)
        {
            if (_meshes.Remove(chunk, out var empty)) empty.QueueFree();
            return;
        }
        if (!_meshes.TryGetValue(chunk, out var node))
        {
            node = new() { Name = $"Foundations_{chunk.X}_{chunk.Y}", MaterialOverride = _material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            _ground.AddChild(node);
            _meshes.Add(chunk, node);
        }
        node.Mesh = tool.Commit();
    }
}
