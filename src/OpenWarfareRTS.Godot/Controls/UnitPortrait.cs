using Godot;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Renders the selected model once into a reusable desktop unit card.</summary>
internal sealed class UnitPortrait
{
    private readonly SubViewport _viewport = new()
    {
        OwnWorld3D = true, TransparentBg = true, GuiDisableInput = true, Size = new(192, 152),
        RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
    };
    private readonly Camera3D _camera = new() { Projection = Camera3D.ProjectionType.Orthogonal, Current = true };
    private PackedScene? _scene;
    private Node3D? _model;
    internal TextureRect View { get; } = new()
    {
        CustomMinimumSize = new(96, 76), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore
    };

    private readonly Action<Node3D, Color> _paint;
    private Color _color;

    internal UnitPortrait(Action<Node3D, Color> paint)
    {
        _paint = paint;
        View.AddChild(_viewport);
        _viewport.AddChild(_camera);
        _viewport.AddChild(new DirectionalLight3D { RotationDegrees = new(-40, -30, 0), LightEnergy = 1.1f });
        _camera.Environment = new global::Godot.Environment
        {
            AmbientLightSource = global::Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new(0.82f, 0.9f, 1f), AmbientLightEnergy = 0.65f
        };
        View.Texture = _viewport.GetTexture();
    }

    internal void Show(PackedScene? scene, Color color = default)
    {
        View.Visible = scene is not null;
        if (_scene == scene && _color == color) return;
        _color = color;
        if (_scene == scene && _model is not null)
        {
            _paint(_model, color);
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            return;
        }
        _scene = scene;
        if (_model is not null)
        {
            _viewport.RemoveChild(_model);
            _model.QueueFree();
            _model = null;
        }
        if (scene is null) return;
        _model = scene.Instantiate<Node3D>();
        _paint(_model, color);
        _model.ProcessMode = Node.ProcessModeEnum.Disabled;
        _viewport.AddChild(_model);

        Aabb? bounds = null;
        if (_model is MeshInstance3D root) Include(root);
        foreach (var node in _model.FindChildren("*", "MeshInstance3D", recursive: true, owned: false))
            if (node is MeshInstance3D mesh && mesh.IsVisibleInTree()) Include(mesh);
        var box = bounds ?? new Aabb(-Vector3.One * 0.5f, Vector3.One);
        float size = Math.Max(0.5f, box.Size.Length());
        var center = box.GetCenter();
        _camera.Size = size * 1.14f;
        _camera.LookAtFromPosition(center + new Vector3(1, 0.7f, 1.4f).Normalized() * (size * 2 + 1), center);
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;

        void Include(MeshInstance3D mesh)
        {
            if (mesh.Mesh is null) return;
            var world = mesh.GlobalTransform * mesh.GetAabb();
            bounds = bounds?.Merge(world) ?? world;
        }
    }
}
