using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class TerrainSurface
{
    internal delegate void CliffBuilder(int x, int y, Action<Vector3, Vector3, Vector3, Color> triangle);
    private readonly record struct Face(Vector3 A, Vector3 B, Vector3 C, int Cell);
    private sealed record FaceGroup(Aabb Bounds, int Start, int End, FaceGroup? Left = null, FaceGroup? Right = null);
    private readonly NavigationGrid _grid;
    private readonly Face[] _faces;
    private readonly FaceGroup _faceIndex;
    public ArrayMesh Mesh { get; }

    public TerrainSurface(NavigationGrid grid, Func<int, int, Texture2D?>? textureAt = null, Texture2D? cliff = null,
        Func<int, int, Texture2D?>? upperTextureAt = null, Func<int, int, int?>? visualElevationAt = null,
        CliffBuilder? buildCliff = null, bool closeHeightGaps = false)
    {
        _grid = grid;
        int size = grid.CellSize;
        var visualElevations = visualElevationAt is null ? null : new int?[grid.CellCount];
        if (visualElevations is not null)
            for (int i = 0; i < visualElevations.Length; i++)
                visualElevations[i] = visualElevationAt!(i % grid.Width, i / grid.Width);
        var faces = new List<Face>(2 * grid.CellCount);
        using var untextured = Builder(null);
        using var untexturedCliffs = cliff is null ? Builder(null, doubleSided: true) : null;
        var builders = new Dictionary<Texture2D, SurfaceTool>();
        bool hasUntextured = false, hasCliffs = false;
        Mesh = new ArrayMesh();
        try
        {
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    int cell = grid.Index(new(x, y)), left = x * size, top = y * size, right = left + size, bottom = top + size;
                    var cut = grid.SurfaceCutAt(cell);
                    bool rising = grid.SurfaceRiseAt(cell) != default;
                    bool raised = (visualElevations?[cell] ?? grid.SurfaceAt(cell).Elevation) > 0;
                    var texture = textureAt?.Invoke(x, y);
                    var color = texture is null ? rising ? new Color("#64854c") : raised ? new Color("#527256") : new Color("#394950") :
                        raised && !rising ? new Color("#c3cdaf") : Colors.White;
                    var surface = Surface(texture);
                    if (grid.IsCliff(cell))
                    {
                        if (buildCliff is null) CliffCell(x, y, left, top, grid.SurfaceAt(cell).Elevation, surface, color);
                        else buildCliff(x, y, RockFace);
                    }
                    else if (cut == default)
                    {
                        var a = Vertex(cell, left, top);
                        var b = Vertex(cell, right, top);
                        var c = Vertex(cell, left, bottom);
                        var d = Vertex(cell, right, bottom);
                        // Blend lighting across adjoining ramp planes only. Rocks keep their fractured edges.
                        if (buildCliff is not null) surface.SetSmoothGroup(0);
                        Add(surface, a, b, c, cell, color);
                        Add(surface, b, d, c, cell, color);
                        if (buildCliff is not null) surface.SetSmoothGroup(uint.MaxValue);
                    }
                    else
                    {
                        int lower = grid.SurfaceAt(cell).Elevation;
                        var a = VertexAt(left, top, lower);
                        var b = VertexAt(right, top, lower);
                        var c = VertexAt(left, bottom, lower);
                        var d = VertexAt(right, bottom, lower);
                        var upperTexture = upperTextureAt?.Invoke(x, y);
                        var upperSurface = upperTexture is null ? surface : Surface(upperTexture);
                        if (cut.DescendingDiagonal)
                        {
                            Top(a, b, d, cut.UpperCorner == SurfaceCorner.NorthEast);
                            Top(a, d, c, cut.UpperCorner == SurfaceCorner.SouthWest);
                        }
                        else
                        {
                            Top(a, b, c, cut.UpperCorner == SurfaceCorner.NorthWest);
                            Top(b, d, c, cut.UpperCorner == SurfaceCorner.SouthEast);
                        }

                        void Top(Vector3 p, Vector3 q, Vector3 r, bool upper)
                        {
                            Add(upper ? upperSurface : surface, p, q, r, cell,
                                upper && upperTexture is not null ? Colors.White : color);
                        }
                    }
                    if (x + 1 < grid.Width) JoinEdges(cell, cell + 1, right, top, right, bottom);
                    if (y + 1 < grid.Height) JoinEdges(cell, cell + grid.Width, left, bottom, right, bottom);
                }
            if (hasUntextured) Finish(untextured);
            if (hasCliffs && untexturedCliffs is not null) Finish(untexturedCliffs);
            foreach (var builder in builders.Values) Finish(builder);
        }
        finally
        {
            foreach (var builder in builders.Values) builder.Dispose();
        }
        _faces = faces.ToArray();
        _faceIndex = IndexFaces(0, _faces.Length);

        Vector3 Vertex(int cell, int x, int y) => VertexAt(x, y, visualElevations?[cell] ?? grid.SurfaceElevationAt(cell, x, y));
        static Vector3 VertexAt(int x, int y, int elevation) => new Vector3(x, elevation, y) / WorldPosition.UnitsPerCell;
        // Detailed cliffs and the picking index consume exactly the same triangles.
        void RockFace(Vector3 a, Vector3 b, Vector3 c, Color tint)
        {
            hasUntextured = true;
            Add(untextured, a, b, c, -1, tint);
        }

        void JoinEdges(int cell, int neighbor, int x0, int y0, int x1, int y1)
        {
            // Authored plateaus can also end directly at lower ground between two cliff cells.
            if (visualElevations?[cell] is null && visualElevations?[neighbor] is null)
            {
                if (!closeHeightGaps) return;
                if (grid.SurfaceAt(cell).Elevation == grid.SurfaceAt(neighbor).Elevation &&
                    grid.SurfaceRiseAt(cell) == default && grid.SurfaceRiseAt(neighbor) == default) return;
            }
            if (grid.IsCliff(cell) || grid.IsCliff(neighbor)) return;
            AddCliff(Vertex(cell, x0, y0), Vertex(cell, x1, y1), Vertex(neighbor, x0, y0), Vertex(neighbor, x1, y1));
        }

        void CliffCell(int x, int y, int left, int top, int crest, SurfaceTool surface, Color color)
        {
            Span<Vector3> corners = stackalloc Vector3[4]
            {
                VertexAt(left, top, crest), VertexAt(left + size, top, crest),
                VertexAt(left + size, top + size, crest), VertexAt(left, top + size, crest)
            };
            Span<(int X, int Y)> neighbors = [(x, y - 1), (x + 1, y), (x, y + 1), (x - 1, y)];
            Span<Vector3> edgeStart = stackalloc Vector3[4];
            Span<Vector3> edgeEnd = stackalloc Vector3[4];
            for (int side = 0; side < 4; side++)
            {
                var (nx, ny) = neighbors[side];
                int x0 = left + (side is 1 or 2 ? size : 0), y0 = top + (side >= 2 ? size : 0);
                int next = (side + 1) % 4;
                int x1 = left + (next is 1 or 2 ? size : 0), y1 = top + (next >= 2 ? size : 0);
                if ((uint)nx < grid.Width && (uint)ny < grid.Height)
                {
                    int neighbor = ny * grid.Width + nx;
                    edgeStart[side] = Vertex(neighbor, x0, y0);
                    edgeEnd[side] = Vertex(neighbor, x1, y1);
                    edgeStart[side].Y = Math.Min(edgeStart[side].Y, corners[side].Y);
                    edgeEnd[side].Y = Math.Min(edgeEnd[side].Y, corners[side].Y);
                }
                else
                {
                    edgeStart[side] = corners[side];
                    edgeEnd[side] = corners[next];
                }
            }

            // Two adjacent low edges can share one face along the diagonal through the center.
            for (int side = 0; side < 4; side++)
            {
                int next = (side + 1) % 4, opposite = (side + 2) % 4, previous = (side + 3) % 4;
                float low = edgeStart[side].Y, high = corners[side].Y;
                if (low >= high || edgeEnd[side].Y != low || edgeStart[next].Y != low || edgeEnd[next].Y != low ||
                    edgeStart[opposite].Y != high || edgeEnd[opposite].Y != high ||
                    edgeStart[previous].Y != high || edgeEnd[previous].Y != high) continue;
                Add(surface, edgeStart[side], edgeEnd[side], edgeEnd[next], -1, color);
                Add(surface, corners[side], corners[opposite], corners[previous], -1, color);
                AddCliff(edgeStart[side], edgeEnd[next], corners[side], corners[opposite]);
                return;
            }

            var center = (corners[0] + corners[2]) * 0.5f;
            Span<Vector3> inner = stackalloc Vector3[4];
            Span<Vector3> shoulderStart = stackalloc Vector3[4];
            Span<Vector3> shoulderEnd = stackalloc Vector3[4];
            for (int side = 0; side < 4; side++) inner[side] = corners[side].Lerp(center, 0.5f);
            for (int side = 0; side < 4; side++)
            {
                int next = (side + 1) % 4;
                shoulderStart[side] = inner[side] with { Y = edgeStart[side].Y };
                shoulderEnd[side] = inner[next] with { Y = edgeEnd[side].Y };
                Add(surface, edgeStart[side], edgeEnd[side], shoulderStart[side], -1, color);
                Add(surface, edgeEnd[side], shoulderEnd[side], shoulderStart[side], -1, color);
                AddCliff(shoulderStart[side], shoulderEnd[side], inner[side], inner[next]);
            }
            for (int side = 0; side < 4; side++)
            {
                int previous = (side + 3) % 4;
                AddCliff(edgeStart[side], shoulderStart[side], edgeEnd[previous], shoulderEnd[previous]);
            }
            Add(surface, inner[0], inner[1], inner[3], -1, color);
            Add(surface, inner[1], inner[2], inner[3], -1, color);
        }

        SurfaceTool Surface(Texture2D? texture)
        {
            if (texture is null)
            {
                hasUntextured = true;
                return untextured;
            }
            if (!builders.TryGetValue(texture, out var builder))
            {
                builder = Builder(texture);
                builders.Add(texture, builder);
            }
            return builder;
        }

        void Finish(SurfaceTool builder)
        {
            builder.GenerateNormals();
            builder.Commit(Mesh);
        }

        void Add(SurfaceTool builder, Vector3 a, Vector3 b, Vector3 c, int cell, Color color, bool wallAlongX = false, bool wall = false)
        {
            if (a == b || b == c || a == c) return;
            faces.Add(new(a, b, c, cell));
            builder.SetColor(color);
            Vertex(a); Vertex(b); Vertex(c);

            void Vertex(Vector3 point)
            {
                var uv = !wall ? new Vector2(point.X, point.Z)
                    : new Vector2((wallAlongX ? point.X : point.Z) * 0.5f, -point.Y * 0.5f);
                builder.SetUV(uv);
                builder.AddVertex(point);
            }
        }

        void AddCliff(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            float start = a.Y - c.Y, end = b.Y - d.Y;
            if (start == 0 && end == 0) return;
            hasCliffs = true;
            var surface = untexturedCliffs ?? Surface(cliff);
            bool alongX = a.X != b.X;
            var rock = cliff is null ? new Color("#a47351") : alongX ? new Color("#e3d6c3") : new Color("#b9b6ac");
            if (start * end < 0)
            {
                var crossing = a.Lerp(b, start / (start - end));
                Add(surface, a, c, crossing, -1, rock, alongX, wall: true);
                Add(surface, crossing, d, b, -1, rock, alongX, wall: true);
            }
            else
            {
                Add(surface, a, c, b, -1, rock, alongX, wall: true);
                Add(surface, b, c, d, -1, rock, alongX, wall: true);
            }
        }
    }

    private static SurfaceTool Builder(Texture2D? texture, bool doubleSided = false)
    {
        if (texture is AtlasTexture atlas)
        {
            if (atlas.Region.Size == Vector2.Zero && atlas.Margin == default) texture = atlas.Atlas;
            else
            {
                using var image = atlas.GetImage();
                texture = ImageTexture.CreateFromImage(image);
            }
        }
        var builder = new SurfaceTool();
        builder.Begin(global::Godot.Mesh.PrimitiveType.Triangles);
        builder.SetSmoothGroup(uint.MaxValue);
        if (texture is not null || doubleSided)
            builder.SetMaterial(new StandardMaterial3D
            {
                AlbedoTexture = texture,
                VertexColorUseAsAlbedo = true,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled
            });
        return builder;
    }

    internal ShaderMaterial[] ApplyFogMask(Texture2D mask)
    {
        var shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled;
            uniform sampler2D surface_texture : source_color, hint_default_white, filter_linear_mipmap;
            uniform sampler2D fog_mask : filter_nearest, repeat_disable;
            uniform vec2 map_size;
            uniform bool fog_enabled = false;
            varying vec2 ground_position;
            void vertex() {
                ground_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
            }
            void fragment() {
                vec3 surface_color = texture(surface_texture, UV).rgb * COLOR.rgb;
                float shadow = fog_enabled ? texture(fog_mask, ground_position / map_size).a : 0.0;
                ALBEDO = surface_color * (1.0 - shadow);
            }
            """ };
        var mapSize = new Vector2(_grid.Width, _grid.Height) * (_grid.CellSize / 1024f);
        var materials = new ShaderMaterial[Mesh.GetSurfaceCount()];
        for (int i = 0; i < materials.Length; i++)
        {
            var material = new ShaderMaterial { Shader = shader };
            if (Mesh.SurfaceGetMaterial(i) is StandardMaterial3D { AlbedoTexture: { } texture })
                material.SetShaderParameter("surface_texture", texture);
            material.SetShaderParameter("fog_mask", mask);
            material.SetShaderParameter("map_size", mapSize);
            Mesh.SurfaceSetMaterial(i, material);
            materials[i] = material;
        }
        return materials;
    }

    public Vector3 NormalAt(WorldPosition point)
    {
        var rise = _grid.SurfaceRiseAt(_grid.CellAt(point));
        return new Vector3(-rise.X, _grid.CellSize, -rise.Y).Normalized();
    }

    private FaceGroup IndexFaces(int start, int end)
    {
        // Keep mesh order so coincident ground and cliff hits resolve as before.
        if (end - start > 16)
        {
            int middle = start + (end - start) / 2;
            var left = IndexFaces(start, middle);
            var right = IndexFaces(middle, end);
            return new(left.Bounds.Merge(right.Bounds), start, end, left, right);
        }

        var bounds = new Aabb(_faces[start].A, Vector3.Zero);
        for (int i = start; i < end; i++)
        {
            var face = _faces[i];
            bounds = bounds.Expand(face.A).Expand(face.B).Expand(face.C);
        }
        // Include shared edges despite float rounding in the triangle intersection.
        return new(bounds.Grow(1f / WorldPosition.UnitsPerCell), start, end);
    }

    internal static bool IntersectsRay(Aabb bounds, Vector3 origin, Vector3 direction)
    {
        double enter = 0, exit = double.PositiveInfinity;
        var min = bounds.Position;
        var max = bounds.End;
        return Clip(origin.X, direction.X, min.X, max.X, ref enter, ref exit) &&
            Clip(origin.Y, direction.Y, min.Y, max.Y, ref enter, ref exit) &&
            Clip(origin.Z, direction.Z, min.Z, max.Z, ref enter, ref exit);

        static bool Clip(double origin, double direction, double min, double max, ref double enter, ref double exit)
        {
            if (direction == 0) return origin >= min && origin <= max;
            double a = (min - origin) / direction, b = (max - origin) / direction;
            enter = Math.Max(enter, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            return enter <= exit;
        }
    }

    public WorldPosition? Pick(Camera3D camera, Vector2 pixel) => Pick(camera, pixel, out _);

    internal WorldPosition? Pick(Camera3D camera, Vector2 pixel, out float depthSquared) =>
        Pick(camera, pixel, out depthSquared, out _);

    internal WorldPosition? Pick(Camera3D camera, Vector2 pixel, out float depthSquared, out Vector3 hit) =>
        PickRay(camera.ProjectRayOrigin(pixel), camera.ProjectRayNormal(pixel), out depthSquared, out hit);

    internal WorldPosition? PickRay(Vector3 origin, Vector3 direction, out float depthSquared, out Vector3 hit)
    {
        float nearest = float.PositiveInfinity;
        Vector3 nearestPoint = default;
        int cell = -1;
        TestFaces(_faceIndex);
        depthSquared = nearest;
        hit = nearestPoint;
        if (cell < 0) return null;

        int size = _grid.CellSize, left = cell % _grid.Width * size, top = cell / _grid.Width * size;
        // Keep rounding on the surface we hit even when the next cell starts at a cliff.
        int x = Math.Clamp((int)MathF.Round(hit.X * WorldPosition.UnitsPerCell), left, left + size - 1);
        int y = Math.Clamp((int)MathF.Round(hit.Z * WorldPosition.UnitsPerCell), top, top + size - 1);
        return new WorldPosition(x, y, _grid.SurfaceElevationAt(cell, x, y));

        void TestFaces(FaceGroup group)
        {
            if (!IntersectsRay(group.Bounds, origin, direction)) return;
            if (group.Left is { } left && group.Right is { } right)
            {
                TestFaces(left);
                TestFaces(right);
                return;
            }
            for (int i = group.Start; i < group.End; i++)
            {
                var face = _faces[i];
                var intersection = Geometry3D.RayIntersectsTriangle(origin, direction, face.A, face.B, face.C);
                if (intersection.VariantType != Variant.Type.Vector3) continue;
                var point = intersection.AsVector3();
                float distance = origin.DistanceSquaredTo(point);
                if (distance > nearest || distance == nearest && cell >= 0) continue;
                nearest = distance;
                nearestPoint = point;
                cell = face.Cell;
            }
        }
    }
}
