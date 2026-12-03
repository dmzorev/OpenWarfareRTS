using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class TerrainDecorationView
{
    private const string TreePath = "res://assets/terrain/trees/";
    internal const float PortraitWorldSize = 2.25f;
    internal Node3D Node { get; } = new() { Name = "TerrainDecorations" };
    private readonly Dictionary<string, SpriteBatch> _batches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (MultiMesh Mesh, float[] Buffer)> _treeBatches = new(StringComparer.Ordinal);
    internal ShaderMaterial? TreeMaterial { get; private set; }
    internal int MeshVariantCount => _treeBatches.Count;

    internal TerrainDecorationView(IReadOnlyList<MapDecoration> layout, GameCamera camera, bool fog)
    {
        foreach (var group in layout.GroupBy(item => item.Variant, StringComparer.Ordinal))
        {
            if (camera == GameCamera.Isometric && TreeName(group.Key) is { } tree)
            {
                AddTrees(group.Key, tree, group, fog);
                continue;
            }
            var (texture, size) = Artwork(group.Key);
            var resolved = SpriteBatch.Resolve(texture);
            var batch = new SpriteBatch(resolved.Texture, resolved.Region, false);
            batch.Node.Name = group.Key;
            foreach (var item in group)
                batch.Add(new(item.Cell.X + 0.5f, 0.01f, item.Cell.Y + 0.5f), 0, size, Colors.White, Colors.Transparent);
            batch.Publish();
            Node.AddChild(batch.Node);
            _batches.Add(group.Key, batch);
        }
    }

    private void AddTrees(string variant, string tree, IEnumerable<MapDecoration> instances, bool fog)
    {
        if (TreeMaterial is null)
        {
            TreeMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/terrain_tree.gdshader") };
            TreeMaterial.SetShaderParameter("fog_grid", new Vector3(fog ? -1 : 0, 0, 0));
        }
        var buffer = new float[instances.Count() * 12];
        int offset = 0;
        foreach (var item in instances)
        {
            buffer[offset] = buffer[offset + 5] = buffer[offset + 10] = 1;
            buffer[offset + 3] = item.Cell.X + 0.5f;
            buffer[offset + 11] = item.Cell.Y + 0.5f;
            offset += 12;
        }
        var batch = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = LoadTree(tree),
            InstanceCount = buffer.Length / 12,
            Buffer = buffer
        };
        Node.AddChild(new MultiMeshInstance3D { Name = variant, Multimesh = batch, MaterialOverride = TreeMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        _treeBatches.Add(variant, (batch, buffer));
    }

    internal void VerifyLayout(IReadOnlyList<MapDecoration> layout)
    {
        var rendered = new List<MapDecoration>(layout.Count);
        foreach (var (variant, batch) in _batches)
        {
            if (batch.Node.Multimesh.VisibleInstanceCount != batch.Count)
                throw new InvalidOperationException("The decoration batch did not publish every placement.");
            for (int i = 0; i < batch.Count; i++)
            {
                var position = batch.PositionAt(i);
                Add(variant, position.X, position.Z);
            }
        }
        foreach (var (variant, (mesh, buffer)) in _treeBatches)
        {
            if (mesh.InstanceCount * 12 != buffer.Length || mesh.Mesh.GetAabb().Size.Y < 1)
                throw new InvalidOperationException("The tree batch did not publish its 3D instances.");
            for (int i = 0; i < buffer.Length; i += 12)
                Add(variant, buffer[i + 3], buffer[i + 11]);
        }
        if (!rendered.OrderBy(item => item.Cell.Y).ThenBy(item => item.Cell.X).SequenceEqual(layout))
            throw new InvalidOperationException("The rendered decoration layout differs from the compiled map.");

        void Add(string variant, float px, float py)
        {
            int x = Mathf.FloorToInt(px), y = Mathf.FloorToInt(py);
            if (px != x + 0.5f || py != y + 0.5f)
                throw new InvalidOperationException("The decoration batch shifted a cell anchor.");
            rendered.Add(new(new(x, y), variant));
        }
    }

    internal static void CheckArtwork(string variant, GameCamera camera)
    {
        if (camera == GameCamera.Isometric && TreeName(variant) is { } tree) LoadTree(tree);
        else Artwork(variant);
    }

    internal static Texture2D? TreePortrait(string variant, GameCamera camera) =>
        camera == GameCamera.Isometric && TreeName(variant) is { } tree ? LoadTexture(TreePath + tree + "-isometric.png") : null;

    private static string? TreeName(string variant) => variant switch
    {
        "trees" => "oak",
        "trees-small" => "birch",
        "tree-pine" => "pine",
        _ => null
    };

    private static Mesh LoadTree(string tree)
    {
        string path = TreePath + tree + ".glb";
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
