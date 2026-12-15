using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

/// <summary>Local presentation only. Keep the original MultiMesh data so cancellation,
/// loss of contact and a change of observer can undo a clearing exactly.</summary>
internal sealed class TerrainClearings
{
    private sealed class Group(MultiMesh mesh, List<TerrainNature.Instance> items)
    {
        public readonly HashSet<int> Hidden = [];

        public void Refresh()
        {
            int visible = 0;
            bool tint = mesh.UseCustomData;
            for (int i = 0; i < items.Count; i++)
            {
                if (Hidden.Contains(i)) continue;
                mesh.SetInstanceTransform(visible, items[i].Transform);
                if (tint) mesh.SetInstanceCustomData(visible, items[i].Tint);
                visible++;
            }
            mesh.VisibleInstanceCount = visible;
        }
    }

    private readonly record struct Decoration(Group Group, int Index, Rect2 Bounds);
    private readonly record struct Site(FootprintDefinition? Footprint, WorldPosition Center, Rect2 Visual, bool Completed);
    private readonly Dictionary<Vector2I, List<Decoration>> _tiles = [];
    private readonly HashSet<Group> _dirty = [];
    private HashSet<Decoration> _hidden = [], _next = [];
    private HashSet<Site> _active = [], _observed = [];

    private static Vector2I Tile(Vector2 point) => (Vector2I)(point / 4).Floor();

    internal void Register(MultiMesh mesh, TerrainNature.Kind kind, List<TerrainNature.Instance> items)
    {
        var group = new Group(mesh, items);
        var local = mesh.Mesh.GetAabb();
        // Include the additional lean and crown spread from tuft.gdshader.
        if (TerrainNature.IsTree(kind)) local = local.Grow(.47f);
        for (int i = 0; i < items.Count; i++)
        {
            var box = items[i].Transform * local;
            var bounds = new Rect2(box.Position.X, box.Position.Z, box.Size.X, box.Size.Z).Grow(.05f);
            var first = Tile(bounds.Position);
            var last = Tile(bounds.End);
            for (int y = first.Y; y <= last.Y; y++)
            for (int x = first.X; x <= last.X; x++)
            {
                var key = new Vector2I(x, y);
                if (!_tiles.TryGetValue(key, out var tile)) _tiles.Add(key, tile = []);
                tile.Add(new(group, i, bounds));
            }
        }
    }

    internal void Include(UnitDefinition type, WorldPosition center, int turns, Rect2 visual = default, bool completed = true)
    {
        var footprint = type.Footprint == null ? null : type.WithRotation(turns).Footprint;
        if (footprint != null || visual.HasArea()) _observed.Add(new(footprint, center, visual, completed && visual.HasArea()));
    }

    internal void Apply(TerrainFoundations? foundations = null)
    {
        if (foundations?.Dirty != true && _active.SetEquals(_observed))
        {
            _observed.Clear();
            return;
        }
        (_active, _observed) = (_observed, _active);
        _observed.Clear();

        // Take the union before restoring anything. A second building can still
        // cover the same crown after its neighbour has been demolished.
        const float unit = 1f / WorldPosition.UnitsPerCell;
        foreach (var site in _active)
        {
            // Loading aprons and overhangs can exceed the simulated footprint.
            if (site.Visual.HasArea()) Occupied(site.Visual);
            if (site.Footprint == null) continue;
            if (site.Completed && foundations is not null)
                Cover(foundations.Pave(site.Footprint, site.Center, site.Visual));
            foreach (var cell in site.Footprint.Cells)
            {
                var box = site.Footprint.Bounds(cell, site.Center);
                Occupied(new(box.MinX * unit, box.MinY * unit, (box.MaxX - box.MinX) * unit, (box.MaxY - box.MinY) * unit));
            }
        }
        foundations?.Apply(Cover);

        foreach (var item in _hidden)
            if (!_next.Contains(item) && item.Group.Hidden.Remove(item.Index)) _dirty.Add(item.Group);
        foreach (var item in _next)
            if (item.Group.Hidden.Add(item.Index)) _dirty.Add(item.Group);
        foreach (var group in _dirty) group.Refresh();
        _dirty.Clear();
        (_hidden, _next) = (_next, _hidden);
        _next.Clear();

        void Occupied(Rect2 rect)
        {
            Cover(rect);
            foundations?.Occupy(rect);
        }
    }

    private void Cover(Rect2 rect)
    {
        var first = Tile(rect.Position);
        var last = Tile(rect.End);
        for (int y = first.Y; y <= last.Y; y++)
        for (int x = first.X; x <= last.X; x++)
            if (_tiles.TryGetValue(new(x, y), out var tile))
                foreach (var item in tile)
                    if (rect.Intersects(item.Bounds)) _next.Add(item);
    }
}
