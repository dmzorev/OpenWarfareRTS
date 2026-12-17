using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>A small isolated planar pass. Only the riverbank, surviving spans and
/// observed hulls enter this world. No scene duplication or screen/depth reads.</summary>
internal sealed class WaterReflections
{
    private readonly SubViewport _view = new()
    {
        Name = "WaterMirror", World3D = new World3D(), TransparentBg = true, GuiDisableInput = true,
        RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled
    };
    private readonly Camera3D _eye = new();
    private readonly List<(Node3D Source, Node3D Mirror)> _spans = [];
    private readonly Dictionary<PackedScene, ColoredMeshBatch> _hulls = [];
    private readonly Dictionary<Vector3, ShaderMaterial> _scenery = [];
    private readonly List<Vector3> _bank = [];
    private readonly float _level;
    private readonly ShaderMaterial _rock, _steel, _hull;
    private bool _dirty = true, _hadHulls;
    internal ShaderMaterial Surface { get; }

    internal WaterReflections(Node parent, ShaderMaterial terrain, float strength, float distortion)
    {
        _level = terrain.GetShaderParameter("water_level").AsSingle();
        float cell = terrain.GetShaderParameter("water_cell").AsSingle();
        var size = terrain.GetShaderParameter("map_size").AsVector2();
        var shader = new Shader { Code = ObjectShader };
        _rock = Paint(new(.24f, .27f, .32f));
        _rock.SetShaderParameter("strata", true);
        _steel = Paint(new(.34f, .43f, .45f));
        _hull = Paint(new(.24f, .33f, .45f));
        parent.AddChild(_view);
        _view.AddChild(_eye);
        Surface = new ShaderMaterial { Shader = new Shader { Code = SurfaceShader }, RenderPriority = -5 };
        foreach (string key in new[] { "shore_field", "map_size", "water_motion", "cover_pattern", "water_cell" })
            Surface.SetShaderParameter(key, terrain.GetShaderParameter(key));
        Surface.SetShaderParameter("mirror", _view.GetTexture());
        Surface.SetShaderParameter("strength", strength);
        Surface.SetShaderParameter("distortion", distortion);
        parent.AddChild(new MeshInstance3D
        {
            Name = "ReflectedWater", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new(size.X / 2, _level + .006f * cell, size.Y / 2),
            Mesh = new PlaneMesh { Size = size, Material = Surface }
        });
        _view.TreeEntered += Subscribe;
        _view.TreeExiting += Unsubscribe;
        if (_view.IsInsideTree()) Subscribe();

        ShaderMaterial Paint(Vector3 tint)
        {
            var mat = new ShaderMaterial { Shader = shader };
            mat.SetShaderParameter("tint", tint);
            mat.SetShaderParameter("level", _level);
            return mat;
        }
    }

    private void Subscribe() => RenderingServer.FramePreDraw += Sync;
    private void Unsubscribe() => RenderingServer.FramePreDraw -= Sync;

    private void Sync()
    {
        var viewport = _view.GetParent().GetViewport();
#if TOOLS
        if (Engine.IsEditorHint()) viewport = EditorInterface.Singleton.GetEditorViewport3D(0);
#endif
        if (viewport?.GetCamera3D() is not { } camera) return;
        var pixels = viewport.GetVisibleRect().Size;
        if (pixels.X < 2 || pixels.Y < 2) return;
        var size = (Vector2I)(pixels * Math.Min(.5f, 960 / pixels.X)).Round();
        var original = camera.GetCameraTransform();
        // Keep a right-handed camera by reversing its up axis and sampling upside down.
        var flip = Basis.FromScale(new Vector3(1, -1, 1));
        var pose = new Transform3D(flip * original.Basis * flip, flip * original.Origin + Vector3.Up * (2 * _level));
        if (_view.Size != size || _eye.Transform != pose || _eye.Projection != camera.Projection ||
            _eye.Size != camera.Size || _eye.Fov != camera.Fov || _eye.KeepAspect != camera.KeepAspect ||
            _eye.Near != camera.Near || _eye.Far != camera.Far || _eye.FrustumOffset != camera.FrustumOffset)
        {
            _view.Size = size;
            _eye.KeepAspect = camera.KeepAspect;
            _eye.Projection = camera.Projection;
            _eye.Size = camera.Size;
            _eye.Fov = camera.Fov;
            _eye.FrustumOffset = camera.FrustumOffset;
            _eye.Near = camera.Near;
            _eye.Far = camera.Far;
            _eye.Transform = pose;
            _eye.ForceUpdateTransform();
            _dirty = true;
        }
        foreach (var (source, mirror) in _spans)
        {
            bool visible = GodotObject.IsInstanceValid(source) && source.IsVisibleInTree();
            if (visible == mirror.Visible) continue;
            mirror.Visible = visible;
            _dirty = true;
        }
        if (_dirty) _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        _dirty = false;
    }

    internal void Face(Vector3 a, Vector3 b, Vector3 c, Color color)
    {
        if (a.Y <= _level && b.Y <= _level && c.Y <= _level) return;
        _bank.Add(a);
        _bank.Add(b);
        _bank.Add(c);
    }

    internal void FinishBank()
    {
        if (_bank.Count == 0) return;
        _view.AddChild(new MeshInstance3D { Mesh = Triangles(_bank), MaterialOverride = _rock });
        _bank.Clear();
        _bank.TrimExcess();
    }

    internal void Stones(MultiMesh stones) =>
        _view.AddChild(new MultiMeshInstance3D { Multimesh = stones, MaterialOverride = _rock });

    internal void Scenery(MultiMesh instances, Vector3 tint)
    {
        if (!_scenery.TryGetValue(tint, out var paint))
        {
            paint = new ShaderMaterial { Shader = _rock.Shader };
            paint.SetShaderParameter("level", _level);
            paint.SetShaderParameter("tint", tint);
            _scenery.Add(tint, paint);
        }
        _view.AddChild(new MultiMeshInstance3D { Multimesh = instances, MaterialOverride = paint });
    }

    internal void Span(Node3D source)
    {
        var copy = new MeshInstance3D { Mesh = Geometry(source), MaterialOverride = _steel };
        _view.AddChild(copy);
        _spans.Add((source, copy));
    }

    internal void Begin()
    {
        _dirty |= _hadHulls;
        _hadHulls = false;
        foreach (var batch in _hulls.Values) batch.Clear();
    }

    internal void Hull(PackedScene model, Node3D visual)
    {
        if (!_hulls.TryGetValue(model, out var batch))
        {
            batch = new(Geometry(visual), "HullMirrors", preserveMaterials: true);
            batch.Node.MaterialOverride = _hull;
            _view.AddChild(batch.Node);
            _hulls.Add(model, batch);
        }
        var pose = visual.GlobalTransform;
        batch.Add(pose.Origin, Vector3.One, pose.Basis, Colors.White);
        _dirty = _hadHulls = true;
    }

    internal void End()
    {
        foreach (var batch in _hulls.Values) batch.Publish();
    }

    // Bake rigid detail only once per hull type or bridge state.
    private static ArrayMesh Geometry(Node3D root)
    {
        var vertices = new List<Vector3>();
        Gather(root, Transform3D.Identity);
        return Triangles(vertices);

        void Gather(Node3D node, Transform3D local)
        {
            if (node is MeshInstance3D { Mesh: { } mesh })
                foreach (var vertex in mesh.GetFaces()) vertices.Add(local * vertex);
            foreach (var child in node.GetChildren())
                if (child is Node3D { Visible: true } part) Gather(part, local * part.Transform);
        }
    }

    private static ArrayMesh Triangles(List<Vector3> vertices)
    {
        using var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        var mesh = new ArrayMesh();
        if (vertices.Count > 0) mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private const string ObjectShader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled;
        uniform vec3 tint;
        uniform float level;
        uniform bool strata = false;
        varying vec3 point;
        void vertex() {
            point = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        }
        void fragment() {
            if (point.y < level) discard;
            vec3 normal = normalize(cross(dFdx(point), dFdy(point)));
            float facet = abs(dot(normal, vec3(0.79, 0.19, 0.56)));
            float light = 0.22 + 1.06 * facet;
            if (strata) {
                float band = dot(point, vec3(1.7, 12.0, -0.8)) + sin(point.z * 3.7);
                light *= 0.96 + 0.17 * sin(band) + 0.09 * cos(2.6 * band);
            }
            vec3 color = tint * light;
            ALBEDO = OUTPUT_IS_SRGB ? color : color * color;
        }
        """;

    private const string SurfaceShader = """
        shader_type spatial;
        render_mode unshaded, depth_draw_never, cull_disabled;
        uniform sampler2D mirror : filter_linear, repeat_disable;
        uniform sampler2D shore_field : filter_linear, repeat_disable;
        uniform sampler2D cover_pattern : filter_linear_mipmap, repeat_enable;
        uniform sampler2D fog_mask : filter_linear, repeat_disable;
        uniform bool fog_enabled = false;
        uniform vec2 map_size;
        uniform float water_cell;
        uniform vec3 water_motion;
        uniform float strength;
        uniform float distortion;
        varying vec2 world;
        void vertex() {
            world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
        }
        vec2 slope(vec2 p, vec2 flow, float phase) {
            vec2 q = p - flow * (phase - 0.5) * 3.6;
            vec2 a = texture(cover_pattern, mat2(vec2(0.126, 0.067), vec2(-0.035, 0.49)) * q).rg;
            vec2 b = texture(cover_pattern, mat2(vec2(0.39, 0.42), vec2(-0.2, 1.94)) * q + a * 0.14).gb;
            return (a - 0.5) + (b - 0.5) * 0.71;
        }
        void fragment() {
            vec2 uv = world / map_size;
            vec4 field = texture(shore_field, uv);
            float wet = smoothstep(-0.02, 0.38, field.r * 16.0 - 4.0);
            float fog = fog_enabled ? texture(fog_mask, uv).a : 0.0;
            if (wet <= 0.0 || fog >= 0.59) discard;
            vec2 p = world / water_cell;
            vec2 flow = (field.ba * 2.0 - 1.0) * water_motion.x;
            float phase = fract(TIME / 3.6);
            vec2 ripple = mix(slope(p, flow, phase), slope(p, flow, fract(phase + 0.5)), abs(phase * 2.0 - 1.0));
            vec2 bend = (ripple + flow * ripple.x) * water_cell * water_motion.y * distortion;
            vec4 clip = PROJECTION_MATRIX * vec4(VERTEX, 1.0);
            vec2 offset = (PROJECTION_MATRIX * VIEW_MATRIX * vec4(bend.x, 0.0, bend.y, 0.0)).xy / clip.w;
            vec2 sample_uv = vec2(SCREEN_UV.x, 1.0 - SCREEN_UV.y) + offset * 0.5;
            vec4 image = texture(mirror, sample_uv);
            vec3 tint = image.rgb / max(image.a, 0.001);
            ALBEDO = OUTPUT_IS_SRGB ? tint : tint * tint;
            float breakup = clamp(0.94 - ripple.x * water_motion.y * distortion, 0.55, 1.0);
            ALPHA = strength * image.a * wet * breakup * (1.0 - smoothstep(0.04, 0.59, fog));
        }
        """;
}
