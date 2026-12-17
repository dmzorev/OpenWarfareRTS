using Godot;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>One instanced mesh for all bursts. Its quads expand in camera space,
/// while the ejection, gravity and dust drift are evaluated in world space.</summary>
internal sealed class GroundSprayView
{
    internal GroundSpray Effects { get; }
    private readonly ShaderMaterial _material;
    private readonly ColoredMeshBatch _batch;
    private bool _visible;
    private Transform3D _view;
    private Projection _projection;

    internal GroundSprayView(Node parent, Vector2 size, Vector2 wind, Func<System.Numerics.Vector3, GroundSpray.Surface> sample)
    {
        Effects = new(sample);
        _material = new ShaderMaterial { Shader = new Shader { Code = ShaderCode } };
        _material.SetShaderParameter("map_size", size);
        _material.SetShaderParameter("drift", wind * .32f);
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        Vector2[] corners = [new(-1, -1), new(1, -1), new(1, 1), new(-1, -1), new(1, 1), new(-1, 1)];
        for (int i = 0; i < 10; i++)
        foreach (var corner in corners)
        {
            tool.SetUV(new(i, 0));
            tool.AddVertex(new(corner.X, corner.Y, 0));
        }
        var mesh = tool.Commit();
        mesh.CustomAabb = new Aabb(-Vector3.One * 1.2f, Vector3.One * 2.4f);
        _batch = new(mesh, "GroundSpray", _material, customData: true);
        _batch.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        parent.AddChild(_batch.Node);
    }

    internal void UseFog(FogWorldView fog) => fog.UseSurfaceFog(_material);

    internal void Begin(uint viewer, double seconds)
    {
        Effects.Begin(viewer, seconds);
        var camera = _batch.Node.GetViewport().GetCamera3D();
        if (camera == null)
        {
            _projection = default;
            return;
        }
        _view = camera.GetCameraTransform().AffineInverse();
        _projection = camera.GetCameraProjection();
    }

    // Leave room for the rear axle, airborne particles and a pan into the trail.
    // Vehicles outside the view still leave persistent ground tracks.
    internal bool NearView(Vector3 position)
    {
        var eye = _view * position;
        var clip = _projection * new Vector4(eye.X, eye.Y, eye.Z, 1);
        return Math.Abs(clip.X) <= clip.W + 2.5f * _projection.X.X &&
               Math.Abs(clip.Y) <= clip.W + 2.5f * _projection.Y.Y;
    }

    internal void Publish()
    {
        var active = Effects.Active;
        if (active.IsEmpty && !_visible) return;
        _visible = !active.IsEmpty;
        _batch.Clear();
        foreach (ref readonly var b in active)
        {
            var basis = new Basis(new(b.Side.X, 0, b.Side.Y), Vector3.Up, new(b.Direction.X, 0, b.Direction.Y));
            _batch.Add(new(b.Origin.X, b.Origin.Y, b.Origin.Z), Vector3.One, basis,
                new((float)(Effects.Time - b.Start), (int)b.Material, b.Power, b.Seed));
        }
        _batch.Publish();
    }

    private const string ShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;
        uniform sampler2D fog_mask : filter_linear, repeat_disable;
        uniform bool fog_enabled = false;
        uniform vec2 map_size;
        uniform vec2 drift;
        varying vec2 local;
        varying flat vec4 tint;
        varying flat vec2 noise_offset;
        varying flat float cloud;

        vec3 variation(float id) {
            vec3 p = fract(vec3(id) * vec3(0.1031, 0.1030, 0.0973));
            p += dot(p, p.yzx + 33.33);
            return fract((p.xxy + p.yzz) * p.zyx);
        }

        void vertex() {
            vec3 origin = MODEL_MATRIX[3].xyz;
            vec3 side = MODEL_MATRIX[0].xyz;
            vec3 ahead = MODEL_MATRIX[2].xyz;
            float age = INSTANCE_CUSTOM.x;
            float power = INSTANCE_CUSTOM.z;
            float id = UV.x;
            bool dust = INSTANCE_CUSTOM.y < 0.5;
            bool mud = INSTANCE_CUSTOM.y > 1.5;
            vec3 r = variation(51.0 * INSTANCE_CUSTOM.w + 7.0 * id);
            vec3 pos = origin;
            vec3 color;
            float alpha;
            float radius;
            vec2 shape = VERTEX.xy;
            local = shape;
            noise_offset = r.xy * 17.0;
            cloud = !mud && id < 2.0 ? 1.0 : 0.0;
            if (cloud > 0.5) {
                float life = (dust ? 0.78 : 0.38) * (0.78 + 0.46 * r.z);
                float t = clamp(age / life, 0.0, 1.0);
                float spread = (dust ? 0.27 : 0.21) * (0.72 + power * 0.28);
                radius = spread * (0.38 + 1.25 * t) * (0.81 + 0.48 * r.x);
                pos += side * (0.06 + r.y * 0.34) * t - ahead * spread * (0.18 + 0.64 * t);
                pos.xz += drift * age * (0.38 + 0.62 * t);
                pos.y += radius * (0.33 + 0.78 * t + 0.32 * r.y);
                color = mix(vec3(0.63, 0.49, 0.34), vec3(0.87, 0.78, 0.61), r.z);
                if (!dust) color = vec3(0.99, 0.75, 0.41);
                alpha = power * (dust ? 0.33 : 0.35) * smoothstep(0.0, 0.12, t) * (1.0 - smoothstep(0.14, 1.0, t));
                shape.x *= 1.18;
                noise_offset += t * vec2(0.82, -0.75);
            } else {
                // Compact grains behind the tyre. Clumps of mud are heavier and darker.
                float force = 0.32 + 0.68 * power;
                float lift = (0.62 + 1.27 * r.x) * (dust ? 0.5 : (mud ? 1.05 : 1.15)) * force;
                vec3 velocity = (side * (0.16 + r.y * 1.00) - ahead * (0.48 + 1.04 * r.z)) * force;
                velocity.y = lift;
                pos += velocity * age;
                pos.y -= 4.1 * age * age;
                float t = age * 4.1 / lift;
                radius = (0.006 + 0.011 * r.z) * (mud ? 1.55 : 1.18) * (0.6 + 0.4 * power);
                color = mud ? mix(vec3(0.18, 0.105, 0.054), vec3(0.48, 0.33, 0.19), r.y)
                            : mix(vec3(0.56, 0.33, 0.12), vec3(1.0, 0.88, 0.62), r.y);
                alpha = min(power * 1.7, 0.94) * (1.0 - smoothstep(0.76, 1.0, t));
                if (dust && id > 3.5) alpha = 0.0;
                velocity.y -= 8.2 * age;
                vec2 streak = (VIEW_MATRIX * vec4(velocity, 0.0)).xy;
                float speed = length(streak);
                vec2 dir = streak / max(0.001, speed);
                shape = dir * (shape.x * (1.0 + 0.49 * speed)) + vec2(-dir.y, dir.x) * shape.y;
            }
            if (fog_enabled) {
                float fog = textureLod(fog_mask, pos.xz / map_size, 0.0).a;
                alpha *= 1.0 - smoothstep(0.04, 0.46, fog);
            }
            tint = vec4(OUTPUT_IS_SRGB ? color : color * color, alpha);
            vec4 eye = VIEW_MATRIX * vec4(pos, 1.0);
            if (alpha > 0.002) eye.xy += radius * shape;
            POSITION = PROJECTION_MATRIX * eye;
        }

        float noise_at(vec2 p) {
            vec2 ip = floor(p);
            vec2 f = smoothstep(vec2(0.0), vec2(1.0), fract(p));
            vec2 v = vec2(1.0, 23.0);
            float a = dot(ip, v);
            return mix(mix(variation(a).x, variation(a + 1.0).x, f.x),
                       mix(variation(a + 23.0).x, variation(a + 24.0).x, f.x), f.y);
        }

        void fragment() {
            float d = dot(local, local);
            if (cloud > 0.5) {
                float billow = noise_at(local * 2.4 + noise_offset);
                float detail = noise_at(local * 5.3 - noise_offset);
                ALBEDO = tint.rgb * (0.89 + 0.20 * detail);
                ALPHA = tint.a * (0.38 + 0.62 * billow) *
                    (1.0 - smoothstep(0.0, 0.52 + 0.38 * billow + 0.10 * detail, d));
            } else {
                ALBEDO = tint.rgb * (1.0 + 0.21 * local.y);
                ALPHA = tint.a * (1.0 - smoothstep(0.32, 1.0, d));
            }
        }
        """;
}
