using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class TerrainDecorationView
{
    private const string TreePath = "res://assets/terrain/trees/";
    private const string MountainPath = "res://assets/terrain/mountains/";
    internal static float Angle(int direction) => direction * (Mathf.Tau / TerrainDecoration.DirectionCount);
    internal Node3D Node { get; } = new() { Name = "TerrainDecorations" };
    private readonly Dictionary<string, (SpriteBatch Batch, float Width)> _batches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (MultiMesh Mesh, float[] Buffer)> _meshBatches = new(StringComparer.Ordinal);
    internal List<ShaderMaterial> Materials { get; } = [];
    internal int MountainVariantCount => _meshBatches.Keys.Count(TerrainDecoration.IsMountainPiece);
    internal int TreeVariantCount => _meshBatches.Count - MountainVariantCount;
    private ShaderMaterial? _treeMaterial, _mountainMaterial;
    private readonly NavigationGrid _grid;

    private float Elevation(GridCell cell) =>
        _grid.SurfaceAt(_grid.Index(cell)).Elevation / (float)WorldPosition.UnitsPerCell;

    internal TerrainDecorationView(IReadOnlyList<MapDecoration> layout, GameCamera camera, bool fog, NavigationGrid grid)
    {
        _grid = grid;
        foreach (var group in layout.GroupBy(item => item.Variant, StringComparer.Ordinal))
        {
            bool mountain = TerrainDecoration.IsMountainPiece(group.Key);
            if (MeshPath(group.Key, camera) is { } mesh)
            {
                var material = mountain ? _mountainMaterial ??= Material(fog, byCell: true) :
                    _treeMaterial ??= Material(fog, byCell: false);
                AddMeshes(group.Key, mesh, group, material);
                continue;
            }
            var (texture, size) = Artwork(group.Key);
            var resolved = SpriteBatch.Resolve(texture);
            var batch = new SpriteBatch(resolved.Texture, resolved.Region, false);
            batch.Node.Name = group.Key;
            foreach (var item in group)
                batch.Add(new(item.Cell.X + 0.5f, Elevation(item.Cell) + 0.01f, item.Cell.Y + 0.5f), Angle(item.Direction), size * (float)item.Scale, Colors.White, Colors.Transparent);
            batch.Publish();
            Node.AddChild(batch.Node);
            _batches.Add(group.Key, (batch, size.X));
        }
    }

    private ShaderMaterial Material(bool fog, bool byCell)
    {
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/terrain_tree.gdshader") };
        material.SetShaderParameter("fog_grid", new Vector3(fog ? -1 : 0, 0, 0));
        material.SetShaderParameter("fog_per_cell", byCell);
        Materials.Add(material);
        return material;
    }

    private void AddMeshes(string variant, string mesh, IEnumerable<MapDecoration> instances, ShaderMaterial material)
    {
        var buffer = new float[instances.Count() * 12];
        int offset = 0;
        foreach (var item in instances)
        {
            float scale = (float)item.Scale;
            // Quarter turns land exactly on grid edges, including at the far end of large maps.
            var (cos, sin) = item.Direction switch
            {
                0 => (1f, 0f),
                2 => (0f, 1f),
                4 => (-1f, 0f),
                6 => (0f, -1f),
                _ => (Mathf.Cos(Angle(item.Direction)), Mathf.Sin(Angle(item.Direction)))
            };
            float x = cos * scale, z = sin * scale;
            buffer[offset] = buffer[offset + 10] = x;
            buffer[offset + 2] = -z;
            buffer[offset + 8] = z;
            buffer[offset + 5] = scale;
            buffer[offset + 3] = item.Cell.X + 0.5f;
            buffer[offset + 7] = Elevation(item.Cell);
            buffer[offset + 11] = item.Cell.Y + 0.5f;
            offset += 12;
        }
        var batch = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = LoadMesh(mesh),
            InstanceCount = buffer.Length / 12,
            Buffer = buffer
        };
        Node.AddChild(new MultiMeshInstance3D { Name = variant, Multimesh = batch, MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        _meshBatches.Add(variant, (batch, buffer));
    }

    internal void VerifyLayout(IReadOnlyList<MapDecoration> layout)
    {
        var rendered = new List<MapDecoration>(layout.Count);
        foreach (var (variant, (batch, width)) in _batches)
        {
            if (batch.Node.Multimesh.VisibleInstanceCount != batch.Count)
                throw new InvalidOperationException("The decoration batch did not publish every placement.");
            for (int i = 0; i < batch.Count; i++)
            {
                var position = batch.PositionAt(i);
                Add(variant, position.X, position.Y - 0.01f, position.Z, batch.RightAt(i) / width);
            }
        }
        foreach (var (variant, (mesh, buffer)) in _meshBatches)
        {
            if (mesh.InstanceCount * 12 != buffer.Length || mesh.Mesh.GetAabb().Size.Y < 1)
                throw new InvalidOperationException("The scenery batch did not publish its 3D instances.");
            for (int i = 0; i < buffer.Length; i += 12)
                Add(variant, buffer[i + 3], buffer[i + 7], buffer[i + 11], new(buffer[i], buffer[i + 8]));
        }
        var ordered = rendered.OrderBy(item => item.Cell.Y).ThenBy(item => item.Cell.X).ToArray();
        if (ordered.Length != layout.Count || ordered.Where((item, index) => item.Cell != layout[index].Cell ||
            item.Variant != layout[index].Variant || item.Direction != layout[index].Direction ||
            Math.Abs(item.Scale - layout[index].Scale) > 0.00001).Any())
            throw new InvalidOperationException("The rendered decoration layout differs from the compiled map.");

        void Add(string variant, float px, float height, float py, Vector2 right)
        {
            int x = Mathf.FloorToInt(px), y = Mathf.FloorToInt(py);
            if (px != x + 0.5f || py != y + 0.5f || Math.Abs(height - Elevation(new(x, y))) > 0.00001f)
                throw new InvalidOperationException("The decoration batch shifted a cell anchor.");
            int direction = Mathf.PosMod(Mathf.RoundToInt(right.Angle() / Angle(1)), TerrainDecoration.DirectionCount);
            rendered.Add(new(new(x, y), variant, right.Length(), direction));
        }
    }

    internal static void CheckArtwork(string variant, GameCamera camera)
    {
        if (MeshPath(variant, camera) is { } path) LoadMesh(path);
        else Artwork(variant);
    }

    internal static float MountainMeshHeight(string variant) =>
        LoadMesh(MountainPath + variant + ".glb").GetAabb().End.Y;

    internal static (Texture2D Texture, float WorldSize, float PivotY)? Portrait(string variant, int direction, GameCamera camera)
    {
        if (MeshPath(variant, camera) is not { } model) return null;
        bool mountain = TerrainDecoration.IsMountainPiece(variant), isometric = camera == GameCamera.Isometric;
        string projection = isometric ? "isometric" : "topdown";
        var atlas = LoadTexture(model[..^4] + "-" + projection + ".png");
        int side = atlas.GetHeight();
        int frames = mountain ? 4 : TerrainDecoration.DirectionCount, frame = mountain ? direction / 2 : direction;
        if (atlas.GetWidth() != frames * side || (uint)frame >= frames)
            throw new IOException($"Expected {frames} equally sized portraits for {variant}");
        var image = new AtlasTexture { Atlas = atlas, Region = new(frame * side, 0, side, side), FilterClip = true };
        float frameSize = !mountain ? 2.25f : TerrainDecoration.Footprint(variant, 0).Length >= 8
            ? (isometric ? 16.5f : 12f)
            : (isometric ? 6.25f : 5.25f);
        return (image, frameSize, isometric ? 0.75f : 0.5f);
    }

    private static string? MeshPath(string variant, GameCamera camera)
    {
        if (TerrainDecoration.IsMountainPiece(variant)) return MountainPath + variant + ".glb";
        return camera == GameCamera.Isometric && TreeName(variant) is { } tree ? TreePath + tree + ".glb" : null;
    }

    private static string? TreeName(string variant) => variant switch
    {
        "trees" => "oak",
        "trees-small" => "birch",
        "tree-pine" => "pine",
        _ => null
    };

    private static Mesh LoadMesh(string path)
    {
        var packed = GD.Load<PackedScene>(path) ?? throw new IOException("Missing decoration model: " + path);
        var root = packed.Instantiate<Node3D>();
        try
        {
            var instance = root as MeshInstance3D ?? root.GetChildren().OfType<MeshInstance3D>().Single();
            if (!instance.Transform.IsEqualApprox(Transform3D.Identity) || instance.Mesh is not { } mesh)
                throw new IOException("Expected a single origin-aligned decoration mesh: " + path);
            return mesh;
        }
        finally { root.Free(); }
    }

    internal static (Texture2D Texture, Vector2 Size) Artwork(string variant)
    {
        if (variant == "tree-pine") return (LoadTexture(TreePath + "pine-topdown.png"), Vector2.One);
        var (art, size) = variant switch
        {
            "trees" => ("trees", new Vector2(0.98f, 0.92f)),
            "trees-small" => ("trees", new Vector2(0.68f, 0.64f)),
            "rocks" => ("rocks", new Vector2(0.8f, 0.8f)),
            "cliff" => ("cliff", new Vector2(0.96f, 0.96f)),
            _ => throw new ArgumentException("Unknown terrain decoration: " + variant)
        };
        return (LoadTexture("res://assets/buildings/" + art + ".png"), size);
    }

    private static Texture2D LoadTexture(string path) =>
        GD.Load<Texture2D>(path) ?? throw new IOException("Missing terrain decoration: " + path);
}
