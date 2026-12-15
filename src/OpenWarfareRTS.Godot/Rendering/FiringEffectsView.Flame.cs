using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed partial class FiringEffectsView
{
    private readonly ColoredMeshBatch _flames = new(new QuadMesh { Size = Vector2.One }, "FlameStream", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, depth_draw_never, cull_disabled, shadows_disabled;
            void fragment() {
                vec2 p = UV * 2.0 - 1.0;
                float r = length(p) + 0.09 * sin(7.0*p.x + 5.0*p.y) * cos(8.0*p.y);
                vec3 edge = vec3(0.87, 0.085, 0.012);
                vec3 fire = mix(COLOR.rgb, edge, smoothstep(0.25, 0.83, r));
                ALBEDO = mix(fire, vec3(1.0, 0.97, 0.61), 1.0 - smoothstep(0.0, 0.43, r));
                ALPHA = COLOR.a * (1.0 - smoothstep(0.22, 1.0, r));
            }
            """ }
    });

    private void DrawFlame(Vector3 source, Vector3 delta, Basis screen, float age, float travel,
        float visibleFraction, EffectStyle style)
    {
        // Stagger the billboards across one pulse. Previously emitted flames dissipate on their own.
        const int steps = 12;
        const float pulse = 0.08f;
        float spacing = MathF.Abs(delta.Dot(screen.X)) * pulse / (steps * travel);
        var hot = ColorOf(style.Color);
        var cool = ColorOf(style.ImpactColor);
        for (int i = 0; i < steps; i++)
        {
            float t = (age - pulse * i / steps) / travel;
            if (t < 0 || t > visibleFraction) continue;
            float width = (float)style.BeamWidth + (float)style.ImpactSize * t;
            float sway = MathF.Sin(i * 1.57f + t * 9) * width * (0.04f + 0.16f * t);
            var center = source + delta * t + screen.Y * sway + Vector3.Up * (0.12f * t * t);
            var color = hot.Lerp(cool, t);
            _flames.Add(center, new(Math.Max(spacing * 3, width * 1.45f), width, 1), screen, color with { A = 0.92f - 0.38f * t });
        }
    }
}
