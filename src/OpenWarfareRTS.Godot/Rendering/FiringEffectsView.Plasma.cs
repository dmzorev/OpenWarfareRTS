using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed partial class FiringEffectsView
{
    // One camera-facing quad per shot. Alpha encodes the projected tail length in diameters.
    private readonly ColoredMeshBatch _plasmaTrails = new(new QuadMesh { Size = Vector2.One }, "PlasmaTrails", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
            void fragment() {
                vec2 p = vec2((UV.x - 0.833333) * 3.0, UV.y - 0.5);
                float r = length(p);
                float glow = 1.0 - smoothstep(0.0, 0.5, r);
                float core = 1.0 - smoothstep(0.09, 0.19, r);
                float along = smoothstep(-max(0.001, 2.45 * COLOR.a), 0.0, p.x);
                float width = 0.035 + 0.31 * along;
                float cross_section = abs(p.y) / width;
                float wake = along * (1.0 - smoothstep(-0.15, 0.0, p.x));
                float strand = wake * (1.0 - smoothstep(0.0, 0.29, cross_section));
                float haze = wake * (1.0 - smoothstep(0.0, 1.0, cross_section));
                ALBEDO = mix(COLOR.rgb, vec3(0.88, 1.0, 1.0), max(core, strand * 0.64));
                ALPHA = min(1.0, core + 0.64 * glow * glow + 0.52 * haze + 0.55 * strand);
            }
            """ }
    });

    // The impact clock comes from simulation ticks so the pulse freezes and resumes with the match.
    private readonly ColoredMeshBatch _plasmaImpacts = new(new QuadMesh { Size = Vector2.One }, "PlasmaImpacts", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
            void fragment() {
                vec2 p = UV * 2.0 - 1.0;
                float phase = COLOR.a;
                float r = length(p);
                float angle = atan(p.y, p.x + 0.00001);
                float fade = 1.0 - phase;
                float front = 0.12 + 0.79 * (1.0 - fade * fade);
                float plume = sin(angle * 5.0 + 1.8 * sin(7.0 * angle) + phase * 1.2);
                float rays = pow(abs(plume), 16.0);
                float sparks = rays * smoothstep(front - 0.27, front, r) * (1.0 - smoothstep(front, front + 0.11, r));
                float core = (1.0 - smoothstep(0.035, 0.42, r)) * (1.0 - smoothstep(0.08, 0.52, phase));
                float mist = (1.0 - smoothstep(0.0, front, r)) * fade;
                float energy = core * 1.65 + fade * (sparks + mist * 0.86);
                ALBEDO = mix(COLOR.rgb, vec3(0.93, 1.0, 1.0), min(1.0, core * 1.6 + sparks * 0.85));
                ALPHA = min(1.0, energy) * (1.0 - smoothstep(0.84, 1.0, r));
            }
            """ }
    });

    private readonly ColoredMeshBatch _plasmaWaves = new(new QuadMesh { Size = Vector2.One }, "PlasmaWaves", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
            void fragment() {
                vec2 p = UV * 2.0 - 1.0;
                float phase = COLOR.a;
                float r = length(p);
                float angle = atan(p.y, p.x + 0.00001);
                float fade = 1.0 - phase;
                float front = 0.12 + 0.79 * (1.0 - fade * fade);
                float ripple = sin(9.0 * angle + phase * 14.0) + 0.6 * sin(17.0 * angle - phase * 11.0);
                float d = abs(r - front * (1.0 + 0.019 * ripple));
                float ring = 1.0 - smoothstep(0.0, 0.012 + 0.035 * fade, d);
                float halo = 1.0 - smoothstep(0.0, 0.13, d);
                ALBEDO = mix(COLOR.rgb, vec3(0.62, 1.0, 1.0), ring * 0.45);
                ALPHA = fade * min(1.0, ring + halo * 0.48) * (1.0 - smoothstep(0.94, 1.0, r));
            }
            """ }
    });

    internal void DrawPlasmaTrail(Vector3 point, Vector3 step, double flightTicks, EffectStyle style, Vector3 cameraBack)
    {
        const float diameter = 0.54f;
        var screen = Billboard(cameraBack, step);
        float length = Math.Clamp((float)flightTicks, 0, 1.7f) * step.Dot(screen.X);
        var tint = ColorOf(style.Color) with { A = Math.Clamp(length / (diameter * 2.45f), 0, 1) };
        _plasmaTrails.Add(point - screen.X * diameter, new(diameter * 3, diameter, 1), screen, tint);
    }

    private void PlasmaImpact(Vector3 target, EffectStyle style, Basis screen, float phase, ImpactSurface surface)
    {
        float size = (float)style.ImpactSize;
        bool air = surface == ImpactSurface.Air;
        var center = air ? target : target + Vector3.Up * (size * (0.12f + phase * 0.5f));
        var tint = ColorOf(style.ImpactColor);
        var pulse = tint with { A = phase };
        _plasmaImpacts.Add(center, new(1.7f * size, 1.7f * size, 1), screen, pulse);
        _plasmaWaves.Add(target + Vector3.Up * 0.045f, new(2.6f * size, 2.6f * size, 1),
            air ? screen : HorizontalQuad, pulse);
        float hot = Math.Max(0, 1 - phase * 2.4f);
        Light(center + Vector3.Up * 0.28f, tint, 3.2f * hot * hot, size * 2.1f);
    }
}
