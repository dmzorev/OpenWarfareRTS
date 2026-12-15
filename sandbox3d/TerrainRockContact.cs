using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

/// <summary>Static contact shade under rocks and trees, in map XZ.</summary>
internal sealed class TerrainRockContact
{
    private readonly int _width, _height;
    private readonly Vector2 _scale;
    private readonly float _resolution;
    private byte[]? _pixels;
    private byte[]? _floor;

    private readonly float _occlusion;

    public TerrainRockContact(NavigationGrid grid, float occlusion = 0)
    {
        _occlusion = occlusion;
        // Allocate on the first footprint. Bound the mask to 4 MiB on large maps.
        _resolution = Math.Min(16f, 2048f / Math.Max(grid.Width, grid.Height));
        _width = Math.Clamp(Mathf.CeilToInt(grid.Width * _resolution), 1, 2048);
        _height = Math.Clamp(Mathf.CeilToInt(grid.Height * _resolution), 1, 2048);
        float size = grid.CellSize / (float)WorldPosition.UnitsPerCell;
        _scale = new(_width / (grid.Width * size), _height / (grid.Height * size));
    }

    private Vector2 Pixel(Vector3 point) => new Vector2(point.X, point.Z) * _scale - Vector2.One * .5f;

    public void Edge(Vector3 a, Vector3 b)
    {
        var start = Pixel(a);
        var end = Pixel(b);
        float radius = Math.Max(.8f, .165f * _resolution);
        var delta = end - start;
        Stamp((start + end) * .5f, delta.IsZeroApprox() ? Vector2.Right : delta.Normalized(),
            radius, radius, delta.Length() * .5f, .82f);
    }

    public void Stone(Transform3D instance)
    {
        var x = new Vector2(instance.Basis.X.X, instance.Basis.X.Z) * _scale;
        var z = new Vector2(instance.Basis.Z.X, instance.Basis.Z.Z) * _scale;
        float radius = x.Length();
        float opacity = Mathf.SmoothStep(.25f, 1.5f, radius);
        if (opacity > 0)
            Stamp(Pixel(instance.Origin), x.Normalized(), radius * 1.45f + .65f,
                z.Length() * 1.45f + .65f, 0, opacity);
    }

    public void Shrub(Transform3D instance)
    {
        if (_occlusion <= 0) return;
        var axis = new Vector2(instance.Basis.X.X, instance.Basis.X.Z);
        float width = .55f * axis.Length() * _scale.X;
        float depth = .51f * instance.Basis.Z.Length() * _scale.Y;
        Stamp(Pixel(instance.Origin), axis.Normalized(), width, depth, 0, .68f * _occlusion);
    }

    public void Tree(Transform3D instance, bool pine, float litter)
    {
        var center = Pixel(instance.Origin);
        float extent = (pine ? .68f : .89f) * instance.Basis.X.Length() * _scale.X;
        Stamp(center, Vector2.Right, extent, extent, 0, .52f);
        Stamp(center, Vector2.Right, extent * .32f, extent * .32f, 0, .92f);
        if (litter <= 0) return;
        _floor ??= new byte[_width * _height * 2];
        Stamp(center, Vector2.Right, extent * 2.64f, extent * 2.35f, 0, Math.Min(litter, 1), pine ? 1 : 0);
    }

    public void Wood(Transform3D instance, bool log)
    {
        var axis = new Vector2(instance.Basis.X.X, instance.Basis.X.Z) * _scale;
        float radius = (log ? .19f : .32f) * instance.Basis.Z.Length() * _scale.Y;
        Stamp(Pixel(instance.Origin), axis.Normalized(), radius, radius, log ? axis.Length() * .68f : 0, .85f);
    }

    // A round brush swept along an edge, or a single ellipse for a loose stone.
    // Take the maximum to avoid dark knots at overlapping ends and fractures.
    private void Stamp(Vector2 center, Vector2 axis, float along, float across, float halfLength, float opacity, int floor = -1)
    {
        _pixels ??= new byte[_width * _height];
        var extent = axis.Abs() * halfLength + Vector2.One * Math.Max(along, across);
        var min = (center - extent).Ceil().Max(Vector2.Zero);
        var max = (center + extent).Floor().Min(new Vector2(_width - 1, _height - 1));
        for (int y = (int)min.Y; y <= max.Y; y++)
            for (int x = (int)min.X; x <= max.X; x++)
            {
                var d = new Vector2(x, y) - center;
                float u = Math.Max(0, Math.Abs(d.Dot(axis)) - halfLength) / along;
                float v = d.Cross(axis) / across;
                float shade = opacity * (1 - Mathf.SmoothStep(.08f, 1, u * u + v * v));
                int index = y * _width + x;
                if (floor < 0) _pixels[index] = Math.Max(_pixels[index], (byte)(255 * shade));
                else
                {
                    int channel = index * 2 + floor;
                    _floor![channel] = Math.Max(_floor[channel], (byte)(255 * shade));
                }
            }
    }

    public void Bind(ShaderMaterial material)
    {
        if (_pixels == null) return;
        using var image = Image.CreateFromData(_width, _height, false, Image.Format.R8, _pixels);
        material.SetShaderParameter("rock_contact", ImageTexture.CreateFromImage(image));
        if (_floor == null) return;
        using var floor = Image.CreateFromData(_width, _height, false, Image.Format.Rg8, _floor);
        material.SetShaderParameter("forest_floor", ImageTexture.CreateFromImage(floor));
    }
}
