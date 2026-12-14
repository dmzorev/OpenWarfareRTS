using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Share painted surfaces across instances without changing imported meshes or materials.</summary>
internal sealed class TeamPaint
{
    private readonly Dictionary<(BaseMaterial3D Source, Color Tint), BaseMaterial3D> _materials = [];

    internal void Apply(Node3D model, Color tint, string? extraSurface = null)
    {
        if (model is MeshInstance3D root) Paint(root, tint, extraSurface);
        foreach (var child in model.FindChildren("*", "MeshInstance3D", recursive: true, owned: false))
            Paint((MeshInstance3D)child, tint, extraSurface);
    }

    private void Paint(MeshInstance3D instance, Color tint, string? extraSurface)
    {
        if (instance.Mesh is not { } mesh) return;
        for (int i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            if (mesh.SurfaceGetMaterial(i) is not BaseMaterial3D source) continue;
            if (source.ResourceName is not ("Team paint" or "Team paint seams" or "TEAM_PRIMARY" or
                "Team magenta") && source.ResourceName != extraSurface) continue;
            if (!_materials.TryGetValue((source, tint), out var painted))
            {
                painted = (BaseMaterial3D)source.Duplicate();
                var color = source.ResourceName == "Team paint seams" ? tint.Darkened(0.25f) : tint;
                painted.AlbedoColor = new Color(color, source.AlbedoColor.A);
                _materials.Add((source, tint), painted);
            }
            instance.SetSurfaceOverrideMaterial(i, painted);
        }
    }
}
