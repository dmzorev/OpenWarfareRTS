using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

/// <summary>Extract only the floor surfaces of the supply centre and barracks.
/// Split once in model space so rebuilding one cell removes just that part of the slab.</summary>
internal sealed class TerrainFoundationSlab(int width, int depth)
{
    internal sealed class Piece
    {
        private readonly List<(Vector3 A, Vector3 B, Vector3 C, Color Color, int Layer)> _faces = [];
        internal float Height { get; private set; }

        internal void Cut(Vector3 a, Vector3 b, Vector3 c, Color color, int layer, float half)
        {
            Span<Vector3> first = stackalloc Vector3[8], second = stackalloc Vector3[8];
            first[0] = a;
            first[1] = b;
            first[2] = c;
            int n = Clip(first[..3], second, Vector3.Right, half);
            n = Clip(second[..n], first, Vector3.Left, half);
            n = Clip(first[..n], second, Vector3.Back, half);
            n = Clip(second[..n], first, Vector3.Forward, half);
            for (int i = 1; i < n - 1; i++)
            {
                a = first[0]; b = first[i]; c = first[i + 1];
                var normal = (c - a).Cross(b - a);
                if (normal.LengthSquared() < 1e-16f || normal.Y < 0) continue;
                _faces.Add((a, b, c, color, layer));
                if (layer != 3) Height = Math.Max(Height, Math.Max(a.Y, Math.Max(b.Y, c.Y)));
            }
        }

        private static int Clip(ReadOnlySpan<Vector3> src, Span<Vector3> dest, Vector3 axis, float limit)
        {
            if (src.IsEmpty) return 0;
            int n = 0;
            var a = src[^1];
            float da = a.Dot(axis) - limit;
            foreach (var b in src)
            {
                float db = b.Dot(axis) - limit;
                if (da * db < 0) dest[n++] = a.Lerp(b, da / (da - db));
                if (db <= 0) dest[n++] = b;
                a = b;
                da = db;
            }
            return n;
        }

        internal void Add(SurfaceTool tool, NavigationGrid grid, Vector2I cell, int turns)
        {
            int index = cell.Y * grid.Width + cell.X;
            var center = ((Vector2)cell + Vector2.One * .5f) * grid.CellSize / WorldPosition.UnitsPerCell;
            Vector3 Point(Vector3 v)
            {
                var p = turns switch
                {
                    1 => new Vector2(-v.Z, v.X), 2 => new Vector2(-v.X, -v.Z),
                    3 => new Vector2(v.Z, -v.X), _ => new Vector2(v.X, v.Z)
                } + center;
                float elevation = grid.SurfaceElevationAt(index, Mathf.RoundToInt(p.X * WorldPosition.UnitsPerCell),
                    Mathf.RoundToInt(p.Y * WorldPosition.UnitsPerCell)) / (float)WorldPosition.UnitsPerCell;
                return new(p.X, elevation + v.Y, p.Y);
            }
            foreach (var face in _faces)
            {
                var a = Point(face.A);
                var b = Point(face.B);
                var c = Point(face.C);
                tool.SetUV(new(face.Layer, 0));
                tool.SetColor(face.Color);
                tool.SetNormal((c - a).Cross(b - a).Normalized());
                tool.AddVertex(a);
                tool.AddVertex(b);
                tool.AddVertex(c);
            }
        }
    }

    private readonly Piece[] _pieces = Enumerable.Range(0, width * depth).Select(_ => new Piece()).ToArray();

    internal Piece At(int x, int y, int turns) => turns switch
    {
        1 => _pieces[(depth - 1 - x) * width + y],
        2 => _pieces[(depth - 1 - y) * width + width - 1 - x],
        3 => _pieces[x * width + width - 1 - y],
        _ => _pieces[y * width + x]
    };

    internal static TerrainFoundationSlab Extract(Node3D sample, Vector3 scale, FootprintDefinition footprint)
    {
        var slab = new TerrainFoundationSlab(footprint.Width, footprint.Height);
        float size = footprint.CellSize / (float)WorldPosition.UnitsPerCell;
        foreach (var part in sample.FindChildren("*", "MeshInstance3D", owned: false).Cast<MeshInstance3D>())
        {
            var mesh = part.Mesh;
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                if (mesh.SurfaceGetMaterial(surface) is not StandardMaterial3D material) continue;
                int layer = material.ResourceName switch
                {
                    "Asphalt" => 1,
                    "Paving" or "Paving alternate" => 2,
                    "Road marking" or "Pale yard marking" => 3,
                    _ => 0
                };
                if (layer == 0) continue;
                using var arrays = mesh.SurfaceGetArrays(surface);
                var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                var color = material.AlbedoColor;
                for (int i = 0; i < points.Length; i++) points[i] = scale * (part.Transform * points[i]);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = points[indices[i]];
                    var b = points[indices[i + 1]];
                    var c = points[indices[i + 2]];
                    foreach (var stamp in footprint.Cells)
                    {
                        var center = new Vector3(stamp.X + .5f - footprint.Width * .5f, 0, stamp.Y + .5f - footprint.Height * .5f) * size;
                        slab.At(stamp.X, stamp.Y, 0).Cut(a - center, b - center, c - center, color, layer, .5f * size);
                    }
                }
            }
        }
        return slab;
    }
}
