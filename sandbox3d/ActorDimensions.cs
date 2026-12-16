using System.Runtime.InteropServices;
using Godot;

/// <summary>One authored dimension in map cells. Preserve the proportions of the imported model.</summary>
internal readonly record struct ActorDimensions(Vector3.Axis Axis, float Cells)
{
    internal static ActorDimensions For(string id) => id switch
    {
        "scout" or "rifleman" or "sniper" => Height(.70f),
        "rocketeer" => Height(.73f),
        "uav-operator" => Height(.68f),
        "power-armor" or "heavy-gunner" or "flamethrower" or "turret-operator" => Height(.77f),
        "rigger" => Height(.87f),

        // Size shared chassis by width so different equipment doesn't change the wheelbase.
        "tank" or "tank-mixed" or "ridge-cannon" => Width(.85f),
        "apc" => Width(.82f),
        "radar-buggy" => Width(.88f),
        "ridge-howitzer" => Width(.96f),
        "supply-truck" or "stealth-truck" or "engineer" or "mlrs" or "tomahawk" or "scud" => Width(.777f),

        "tiltrotor" or "missile-tiltrotor" => Width(2.31f),
        "fighter" => Width(.86f),
        "bomber" => Width(1.86f),
        "quad-drone-grenade" => Width(1.01f),
        "interceptor" => Width(1.43f),
        "attack-aircraft" => Width(1.25f),
        "escort-corvette" => Length(1.12f),
        "faceted-destroyer" => Length(1.71f),
        _ => throw new InvalidOperationException($"Missing display dimensions for {id}.")
    };

    private static ActorDimensions Height(float cells) => new(Vector3.Axis.Y, cells);
    private static ActorDimensions Width(float cells) => new(Vector3.Axis.X, cells);
    private static ActorDimensions Length(float cells) => new(Vector3.Axis.Z, cells);

    internal static Aabb Measure(Node3D root)
    {
        Aabb? bounds = null;
        foreach (var part in root.FindChildren("*", "MeshInstance3D", owned: false).Cast<MeshInstance3D>())
        {
            var local = part.Transform;
            for (var parent = part.GetParentNode3D(); parent != null && parent != root; parent = parent.GetParentNode3D())
                local = parent.Transform * local;
            var box = local * part.GetAabb();
            bounds = bounds?.Merge(box) ?? box;
        }
        return bounds ?? throw new InvalidOperationException($"Empty actor model {root.Name}.");
    }
}

/// <summary>Convert imported distances once per scene at catalog load. Instances share the
/// prepared resources and keep unit transforms. Never edit the original import or its clips.</summary>
internal sealed class ActorScenes
{
    private readonly Dictionary<(string Path, float Units), PackedScene> _prepared = [];
    private readonly Dictionary<string, Vector3> _sizes = [];

    internal PackedScene Load(string path, ActorDimensions target, out float units)
    {
        if (_sizes.TryGetValue(path, out var size))
        {
            units = Scale(size);
            return Load(path, units);
        }

        using var source = OpenSource(path);
        var root = source.Instantiate<Node3D>();
        try
        {
            _sizes[path] = size = ActorDimensions.Measure(root).Size;
            units = Scale(size);
            return Prepare(path, root, units);
        }
        finally { root.Free(); }

        float Scale(Vector3 bounds)
        {
            float extent = bounds[(int)target.Axis];
            if (extent <= 0) throw new InvalidOperationException($"Missing {target.Axis} extent in {path}.");
            return target.Cells / extent;
        }
    }

    internal PackedScene Load(string path, float units)
    {
        if (_prepared.TryGetValue((path, units), out var scene)) return scene;
        using var source = OpenSource(path);
        var root = source.Instantiate<Node3D>();
        try { return Prepare(path, root, units); }
        finally { root.Free(); }
    }

    // The global cache can re-reference an imported subresource while its C# wrapper is
    // being finalized (godotengine/godot#126551). Own the entire temporary import, including
    // nested GLBs, and release the source scene on the scene thread. Only share prepared scenes.
    private static PackedScene OpenSource(string path) =>
        ResourceLoader.Load<PackedScene>(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
        ?? throw new InvalidOperationException(path);

    private PackedScene Prepare(string path, Node3D root, float units)
    {
        if (_prepared.TryGetValue((path, units), out var scene)) return scene;
        var meshes = new Dictionary<ArrayMesh, ArrayMesh>();
        // Flatten nested instances before packing so they cannot reload their original dimensions.
        root.SceneFilePath = "";
        foreach (var child in root.FindChildren("*", owned: false))
        {
            child.SceneFilePath = "";
            child.Owner = root;
            if (child is Node3D part) part.Position *= units;
            if (child is MeshInstance3D { Mesh: ArrayMesh mesh } instance)
            {
                if (!meshes.TryGetValue(mesh, out var result))
                    meshes[mesh] = result = Resize(mesh, units);
                instance.Mesh = result;
                if (instance.Skin is { } skin)
                {
                    var copy = (Skin)skin.Duplicate();
                    for (int i = 0; i < copy.GetBindCount(); i++)
                    {
                        var bind = copy.GetBindPose(i);
                        bind.Origin *= units;
                        copy.SetBindPose(i, bind);
                    }
                    instance.Skin = copy;
                }
            }
            if (child is Skeleton3D skeleton)
            {
                for (int i = 0; i < skeleton.GetBoneCount(); i++)
                {
                    var rest = skeleton.GetBoneRest(i);
                    rest.Origin *= units;
                    skeleton.SetBoneRest(i, rest);
                    skeleton.SetBonePosePosition(i, skeleton.GetBonePosePosition(i) * units);
                }
            }
            if (child is AnimationPlayer player) Resize(player, units);
        }
        scene = new PackedScene();
        if (scene.Pack(root) != Error.Ok) throw new InvalidOperationException($"Cannot prepare {path}.");
        return _prepared[(path, units)] = scene;
    }

    private static ArrayMesh Resize(ArrayMesh source, float units)
    {
        var result = new ArrayMesh { ResourceName = source.ResourceName };
        for (int i = 0; i < source.GetSurfaceCount(); i++)
        {
            using var arrays = source.SurfaceGetArrays(i);
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            for (int v = 0; v < vertices.Length; v++) vertices[v] *= units;
            arrays[(int)Mesh.ArrayType.Vertex] = vertices;
            using var lods = ReadLods(source, i, vertices.Length, units);
            result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(i), arrays, lods: lods,
                flags: source.SurfaceGetFormat(i) & (Mesh.ArrayFormat.FlagUse8BoneWeights | Mesh.ArrayFormat.FlagCompressAttributes));
            result.SurfaceSetMaterial(i, source.SurfaceGetMaterial(i));
        }
        // Compressed position-only shadow surfaces may have no readable vertex array.
        // Godot uses the regular geometry for shadows in that case.
        if (source.ShadowMesh is { } shadow && HasVertices(shadow)) result.ShadowMesh = Resize(shadow, units);
        return result;
    }

    private static bool HasVertices(ArrayMesh mesh)
    {
        for (int i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            using var arrays = mesh.SurfaceGetArrays(i);
            if (arrays[(int)Mesh.ArrayType.Vertex].VariantType == Variant.Type.Nil) return false;
        }
        return true;
    }

    // SurfaceGetArrays omits Godot's imported LOD index buffers. Reuse the same reductions,
    // converting their edge lengths to cells alongside the vertices.
    private static Godot.Collections.Dictionary ReadLods(ArrayMesh source, int surface, int count, float units)
    {
        var result = new Godot.Collections.Dictionary();
        using var data = RenderingServer.MeshGetSurface(source.GetRid(), surface);
        if (!data.TryGetValue("lods", out var lods)) return result;
        var stride = RenderingServer.MeshSurfaceGetFormatIndexStride((RenderingServer.ArrayFormat)source.SurfaceGetFormat(surface), count);
        foreach (var item in lods.AsGodotArray())
        {
            var lod = item.AsGodotDictionary();
            var bytes = lod["index_data"].AsByteArray();
            int[] indices = stride == 2
                ? Array.ConvertAll(MemoryMarshal.Cast<byte, ushort>(bytes).ToArray(), index => (int)index)
                : MemoryMarshal.Cast<byte, int>(bytes).ToArray();
            result[lod["edge_length"].AsSingle() * units] = indices;
        }
        return result;
    }

    private static void Resize(AnimationPlayer player, float units)
    {
        foreach (var key in player.GetAnimationLibraryList())
        {
            var source = player.GetAnimationLibrary(key);
            var library = new AnimationLibrary();
            foreach (var name in source.GetAnimationList())
            {
                var clip = (Animation)source.GetAnimation(name).Duplicate();
                for (int t = 0; t < clip.GetTrackCount(); t++)
                {
                    if (clip.TrackGetType(t) != Animation.TrackType.Position3D) continue;
                    for (int k = 0; k < clip.TrackGetKeyCount(t); k++)
                        clip.TrackSetKeyValue(t, k, clip.TrackGetKeyValue(t, k).AsVector3() * units);
                }
                library.AddAnimation(name, clip);
            }
            player.RemoveAnimationLibrary(key);
            player.AddAnimationLibrary(key, library);
        }
    }
}
