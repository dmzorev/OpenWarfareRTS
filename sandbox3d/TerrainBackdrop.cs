using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using Kind = TerrainNature.Kind;
using Variation = TerrainRocks.Variation;

/// <summary>A visual apron around the compiled terrain. Never added to TerrainSurface or the pick index.</summary>
internal sealed class TerrainBackdrop(NavigationGrid grid, TerrainRocks rocks, int seed, int width, int waterTerrain = -1)
{
    private readonly Vector2 _size = new(grid.Width, grid.Height);
    private readonly float _cell = grid.CellSize / (float)WorldPosition.UnitsPerCell;
    private readonly int _width = Math.Clamp(width, 1, 24);

    internal MeshInstance3D Surface { get; } = new() { Name = "TerrainBackdrop" };
    internal Dictionary<TerrainNature.Batch, List<TerrainNature.Instance>> Decorations { get; } = [];

    // Keep the same half-cell samples as the mesh, but a straight stretch of
    // meadow only needs its two endpoints for the cursor projection.
    internal Vector3[] Perimeter()
    {
        var points = new List<Vector3>();
        Edge(Vector2.Zero, Vector2.Right, grid.Width);
        Edge(new(grid.Width, 0), Vector2.Down, grid.Height);
        Edge(_size, Vector2.Left, grid.Width);
        Edge(new(0, grid.Height), Vector2.Up, grid.Height);
        return points.ToArray();

        void Edge(Vector2 start, Vector2 direction, int length)
        {
            for (int i = 0; i < 2 * length; i++)
            {
                var p = start + direction * (i * .5f);
                float height = rocks.BoundaryHeight(p);
                if (i >= 2 && points[^2].Y == height && points[^1].Y == height)
                    points.RemoveAt(points.Count - 1);
                points.Add(new(p.X * _cell, height, p.Y * _cell));
            }
        }
    }

    internal void Build(Node parent, ShaderMaterial terrain, TerrainNature? nature, TerrainMoisture? regions)
    {
        parent.AddChild(Surface);
        terrain.SetShaderParameter("backdrop_width", _cell * _width);
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var colors = new List<Color>();
        var indices = new List<int>();
        var xs = Axis(grid.Width);
        var zs = Axis(grid.Height);
        // Only two rows of indices are needed. Skip the entire playable interior.
        var previous = new int[xs.Count];
        var row = new int[xs.Count];
        int left = xs.IndexOf(0), right = xs.IndexOf(grid.Width);
        for (int j = 0; j < zs.Count; j++)
        {
            float z = zs[j];
            for (int i = 0; i < xs.Count; i++)
            {
                if (i == left + 1 && z > 0 && z < grid.Height) i = right;
                var point = new Vector2(xs[i], z);
                row[i] = vertices.Count;
                vertices.Add(Vertex(point, out float rock));
                normals.Add(Vector3.Zero);
                colors.Add(new(rock, 1, 1, 1));
                if (i == 0 || j == 0 || z > 0 && z <= grid.Height && i > left && i <= right) continue;
                int a = previous[i - 1], b = previous[i], c = row[i - 1], d = row[i];
                Face(a, b, c);
                Face(b, d, c);
                if (nature is null || Outside(point) > _width + 1) continue;
                Scatter(nature, vertices[a], vertices[b], vertices[c], vertices[d], rock, regions);
            }
            (previous, row) = (row, previous);
        }
        for (int i = 0; i < normals.Count; i++) normals[i] = normals[i].Normalized();
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        if (nature != null) arrays[(int)Mesh.ArrayType.TexUV] = ForestFloor(vertices, colors, nature.LitterDensity);
        arrays[(int)Mesh.ArrayType.Color] = colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(0, terrain);
        Surface.Mesh = mesh;

        void Face(int a, int b, int c)
        {
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
            var n = (vertices[c] - vertices[a]).Cross(vertices[b] - vertices[a]).Normalized();
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
        }
    }

    // The apron has no contact textures. Paint overlapping oak and pine crowns
    // on its half-cell lattice, then sample only the vertices the mesh retained.
    private Vector2[] ForestFloor(List<Vector3> vertices, List<Color> colors, float density)
    {
        var cover = new Dictionary<Vector2I, Vector2>();
        foreach (var (batch, trees) in Decorations)
        {
            if (!TerrainNature.IsTree(batch.Kind)) continue;
            bool pine = batch.Kind == Kind.Pine;
            foreach (var tree in trees)
            {
                var origin = tree.Transform.Origin;
                var center = new Vector2(origin.X, origin.Z) * (2 / _cell);
                float radius = (pine ? 3.6f : 4.7f) * tree.Transform.Basis.X.Length() / _cell;
                for (int y = Mathf.CeilToInt(center.Y - radius); y <= center.Y + radius; y++)
                for (int x = Mathf.CeilToInt(center.X - radius); x <= center.X + radius; x++)
                {
                    var point = new Vector2I(x, y);
                    float distance = center.DistanceSquaredTo(point) / (radius * radius);
                    if (distance >= 1) continue;
                    float weight = 1 - Mathf.SmoothStep(0, 1, distance);
                    var layer = pine ? new Vector2(0, weight) : new Vector2(weight, 0);
                    cover[point] = cover.GetValueOrDefault(point).Max(layer);
                }
            }
        }
        var floor = new Vector2[vertices.Count];
        for (int i = 0; i < vertices.Count; i++)
        {
            var p = new Vector2(vertices[i].X, vertices[i].Z) * (2 / _cell);
            if (!cover.TryGetValue((Vector2I)p.Round(), out var layer)) continue;
            float shade = Mathf.SmoothStep(.47f, 1, Math.Max(layer.X, layer.Y));
            colors[i] = colors[i] with { G = 1 - .6f * shade };
            floor[i] = layer * Math.Clamp(density, 0, 1);
        }
        return floor;
    }

    private List<float> Axis(int length)
    {
        // Match every half-cell cliff vertex. Beyond the trees, widen the bands
        // geometrically to cover shallow camera angles without a second full map.
        var offsets = new List<float>();
        for (float d = .5f; d <= _width; d += d < 6 ? .5f : 1) offsets.Add(d);
        for (int step = 2; step <= 512; step *= 2) offsets.Add(_width + step);
        var axis = new List<float>();
        for (int i = offsets.Count - 1; i >= 0; i--) axis.Add(-offsets[i]);
        for (int i = 0; i <= 2 * length; i++) axis.Add(i * .5f);
        foreach (float d in offsets) axis.Add(length + d);
        return axis;
    }

    private float Outside(Vector2 p) => p.DistanceTo(p.Clamp(Vector2.Zero, _size));

    private bool WaterEdge(Vector2 edge)
    {
        int x = Math.Min((int)edge.X, grid.Width - 1), y = Math.Min((int)edge.Y, grid.Height - 1);
        return grid.TerrainAt(y * grid.Width + x) == waterTerrain;
    }

    private Vector3 Vertex(Vector2 p, out float rock)
    {
        Vector2 edge = p.Clamp(Vector2.Zero, _size);
        float d = p.DistanceTo(edge);
        rock = 0;
        if (d == 0) return new(p.X * _cell, rocks.BoundaryHeight(edge), p.Y * _cell);

        if (WaterEdge(edge)) return new(p.X * _cell, 0, p.Y * _cell);

        // Bend the continuation of the actual escarpments, then dissolve them
        // into broken ridges. The twist vanishes at the four corner seams.
        float bend = (TerrainNature.Field(p * .127f, seed + 5) - .5f) * Math.Min(d, 9);
        if (edge.X > 0 && edge.X < _size.X)
            edge.X += bend * Mathf.SmoothStep(0, 5, Math.Min(edge.X, _size.X - edge.X));
        if (edge.Y > 0 && edge.Y < _size.Y)
            edge.Y += bend * Mathf.SmoothStep(0, 5, Math.Min(edge.Y, _size.Y - edge.Y));
        float h = rocks.BoundaryHeight(edge.Clamp(Vector2.Zero, _size));
        var q = p.Rotated(.41f) + new Vector2(bend, -.55f * bend);
        float hills = TerrainNature.Field(q * .083f, seed + 11);
        float seam = TerrainNature.Field(q * new Vector2(.093f, .22f), seed + 17);
        float grain = TerrainNature.Field(p * .53f, seed + 23);
        float ridge = Mathf.SmoothStep(.46f, .75f, seam + .25f * (hills - .5f) + .13f * (grain - .5f));
        float distance = Mathf.SmoothStep(0, 5 + 6 * hills, d);
        float far = Mathf.SmoothStep(4, 17, d);
        h = Mathf.Lerp(h, _cell * (hills * 4 - .5f), far);
        h += _cell * (distance * ((hills - .3f) * 1.65f + ridge * (1.35f + 2 * far))
            + Mathf.SmoothStep(0, 2, d) * (grain - .5f) * (.36f + ridge * .6f));
        rock = Mathf.SmoothStep(.32f, 1, ridge + .38f * (grain - .6f)) * distance;
        return new(p.X * _cell, h, p.Y * _cell);
    }

    // Sample the rendered triangles, including their diagonal, so roots and rocks
    // sit on the mesh even where its resolution changes.
    private void Scatter(TerrainNature nature, Vector3 a, Vector3 b, Vector3 c, Vector3 d, float rock, TerrainMoisture? regions)
    {
        var random = new Variation(Mathf.RoundToInt(a.X * 2 / _cell), Mathf.RoundToInt(a.Z * 2 / _cell), nature.Seed + 537);
        float u = random.Range(.09f, .91f), v = random.Range(.09f, .91f);
        var pos = u + v < 1 ? a + u * (b - a) + v * (c - a) : d + (1 - u) * (c - d) + (1 - v) * (b - d);
        var point = new Vector2(pos.X, pos.Z) / _cell;
        float dist = Outside(point);
        if (dist > _width || dist < .35f || WaterEdge(point.Clamp(Vector2.Zero, _size))) return;
        float area = (b.X - a.X) * (c.Z - a.Z) / (_cell * _cell);
        float weight = area * (1 - Mathf.SmoothStep(.68f * _width, _width, dist));
        float slope = Math.Max(Math.Max(Math.Abs(a.Y - b.Y), Math.Abs(c.Y - d.Y)) / (b.X - a.X),
            Math.Max(Math.Abs(a.Y - c.Y), Math.Abs(b.Y - d.Y)) / (c.Z - a.Z));
        if (slope > .78f) return;
        float grove = Mathf.SmoothStep(.36f, .74f, TerrainNature.Field(point * .19f, nature.Seed + 89));
        if (dist > 1.45f && (rock > .38f || slope > .51f) && random.Range(0, 1) < weight * nature.OutcropDensity * .27f)
        {
            float r = random.Range(.34f, 1.05f);
            Add(Kind.Outcrop, new(r, r * random.Range(.62f, 1.04f), r * .6f), r * (.24f + .46f * slope));
            return;
        }
        if (slope > .46f) return;
        if (dist > 1.5f && rock < .42f && random.Range(0, 1) < weight * grove * nature.TreeDensity * .36f)
        {
            float r = random.Range(.62f, 1.08f);
            bool pine = random.Range(0, 1) < .35f + .21f * pos.Y / _cell;
            Add(pine ? Kind.Pine : Kind.Oak, new(r, r * random.Range(.89f, 1.18f), r), .07f);
            return;
        }
        if (dist > .65f && random.Range(0, 1) < weight * nature.ShrubDensity * .1f * (1 + grove))
            Add(Kind.Shrub, Vector3.One * random.Range(.64f, 1.13f), .04f);
        else if (random.Range(0, 1) < weight * nature.StoneDensity * .12f)
            Add(Kind.Stone, new(.24f, .2f, .19f), .065f);
        else if (dist < 7 && rock < .6f)
        {
            // Continue the same pasture fields across the seam, thinning toward the mist.
            float dry = TerrainNature.Field(point * .27f, nature.Seed + 17);
            float influence = 1 - Mathf.SmoothStep(0, 4, dist);
            float damp = regions == null ? 0 : (regions.Sample(point).R - .5f) * influence;
            if (regions != null) dry = Mathf.Lerp(dry, .5f, .78f * influence) - .78f * damp;
            float patch = TerrainNature.Field(point * .32f, nature.Seed + 31);
            float straw = Mathf.SmoothStep(.47f, .86f, dry);
            float flowers = Mathf.SmoothStep(.49f, .8f, TerrainNature.Field(point * .48f, nature.Seed + 43)) * (1 - straw);
            float lush = Math.Clamp(nature.GrassCover(point) + .68f * damp, 0, 1);
            float roll = random.Range(0, 1);
            float chance = weight * (1 - Mathf.SmoothStep(2, 7, dist));
            var size = Vector3.One * random.Range(.62f, 1.11f);
            var tint = new Color(dry, random.Range(.77f, 1), patch);
            if (roll < chance * nature.DryStemDensity * straw * 1.35f)
                Add(Kind.DryStems, size, .015f, tint);
            else if (1 - roll < chance * nature.HerbDensity * flowers * 1.2f)
                Add(Kind.Herbs, size, .015f, tint);
            else if (random.Range(0, 1) < chance * nature.GrassDensity * (.25f + 3.5f * lush))
                Add(patch > .55f ? Kind.FineGrass : Kind.Grass, size * (.72f + .46f * lush), .015f, tint);
        }

        void Add(Kind kind, Vector3 size, float sink, Color? tint = null)
        {
            var key = new TerrainNature.Batch(kind, (Vector2I)(point / TerrainNature.ChunkSize).Floor());
            if (!Decorations.TryGetValue(key, out var items)) Decorations.Add(key, items = []);
            var basis = new Basis(Vector3.Up, random.Range(0, Mathf.Tau)).ScaledLocal(size * _cell);
            items.Add(new(new(basis, pos - Vector3.Up * sink * _cell),
                tint ?? new Color(random.Range(.14f, .91f), random.Range(.79f, 1), random.Range(0, 1))));
        }
    }
}
