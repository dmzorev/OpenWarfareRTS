using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

internal static class ProjectileMesh
{
    internal static (ColoredMeshBatch Batch, float HalfLength) Load(string path)
    {
        var asset = GD.Load<PackedScene>(path) ?? throw new ArgumentException("Missing projectile model: " + path);
        var root = asset.Instantiate<Node3D>();
        try
        {
            var instances = root.FindChildren("*", "MeshInstance3D", recursive: true, owned: false);
            var instance = root as MeshInstance3D ?? (instances.Count == 1 ? (MeshInstance3D)instances[0] : null);
            if (instance?.Mesh is not { } mesh || instances.Count > 1 ||
                !instance.Transform.IsEqualApprox(Transform3D.Identity) || !root.Transform.IsEqualApprox(Transform3D.Identity))
                throw new ArgumentException("Projectile model requires one identity-transformed mesh: " + path);
            var bounds = mesh.GetAabb();
            float halfLength = -bounds.Position.Z;
            if (halfLength <= 0 || MathF.Abs(bounds.End.Z - halfLength) > 0.025f)
                throw new ArgumentException("Projectile model must be centered along its length: " + path);
            return (new ColoredMeshBatch(mesh, path.GetFile().GetBaseName(), preserveMaterials: true), halfLength);
        }
        finally { root.Free(); }
    }
}
