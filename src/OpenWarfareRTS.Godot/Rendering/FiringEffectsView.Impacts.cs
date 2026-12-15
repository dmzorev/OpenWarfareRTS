using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Godot.Rendering;

internal enum ImpactSurface { Suppressed, Neutral, Air, Dust, Mud, Stone, Water, Metal, SoftTarget }

internal sealed partial class FiringEffectsView
{
    private const int FragmentBudget = 4096;
    private static readonly Basis HorizontalQuad = new(Vector3.Right, Vector3.Forward, Vector3.Up);
    private int _fragmentCount;
    private readonly ColoredMeshBatch _impactFragments = new(new BoxMesh { Size = Vector3.One }, "ImpactFragments");
    private readonly ColoredMeshBatch _waterRings = new(new QuadMesh { Size = Vector2.One }, "WaterRings", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;
            void fragment() {
                float radius = length(UV - vec2(0.5));
                float ring = 1.0 - smoothstep(0.012, 0.045, abs(radius - 0.39));
                float inner = 1.0 - smoothstep(0.01, 0.027, abs(radius - 0.26));
                ALBEDO = COLOR.rgb;
                ALPHA = COLOR.a * max(ring, inner * 0.37);
            }
            """ }
    });

    internal static ImpactSurface SurfaceOf(UnitCatalog catalog, ImpactContact? contact)
    {
        if (contact is not { } hit) return ImpactSurface.Neutral;
        if (hit.UnitType is { } unit && (uint)unit < (uint)catalog.Units.Count)
        {
            var target = catalog.Units[unit];
            return target.Armor switch
            {
                "Light" or "Mechanical" or "Missile" => ImpactSurface.Metal,
                "Building" => ImpactSurface.Stone,
                "Living" => ImpactSurface.SoftTarget,
                _ when target.Flight is not null || target.Locomotor.Id is "vehicle" or "wheeled" or "tracked" or "tracked-tank"
                    || target.Locomotor.Id.StartsWith("naval", StringComparison.Ordinal) => ImpactSurface.Metal,
                _ when target.Footprint is not null => ImpactSurface.Stone,
                _ => ImpactSurface.SoftTarget
            };
        }
        if (hit.Airborne) return ImpactSurface.Air;
        var names = catalog.Locomotion?.Terrains;
        var terrain = hit.Terrain is { } index && names is not null && index < names.Count ? names[index] : null;
        return terrain switch
        {
            "water" => ImpactSurface.Water,
            "mud" or "swamp" => ImpactSurface.Mud,
            "road" or "concrete" or "mountains" or "very-steep-slope" => ImpactSurface.Stone,
            _ => ImpactSurface.Dust
        };
    }

    private void SurfaceResponse(Vector3 point, Vector3 incoming, Basis screen, ImpactSurface surface, float size, float phase)
    {
        float fade = 1 - phase;
        switch (surface)
        {
            case ImpactSurface.Dust:
                Cloud(point + Vector3.Up * (size * (0.13f + phase * 0.55f)), screen,
                    size * (0.7f + phase * 1.35f), new(0.68f, 0.53f, 0.34f, 0.75f * fade));
                break;
            case ImpactSurface.Mud:
                Cloud(point + Vector3.Up * (size * 0.12f), screen,
                    size * (0.7f + phase * 0.8f), new(0.36f, 0.25f, 0.16f, 0.68f * fade));
                Fragments(point, incoming, size * 0.62f, phase, new(0.42f, 0.28f, 0.14f, fade), 4, sparks: false);
                break;
            case ImpactSurface.Stone:
                Cloud(point + Vector3.Up * (size * (0.11f + phase * 0.33f)), screen,
                    size * (0.52f + phase), new(0.57f, 0.55f, 0.50f, 0.61f * fade));
                Fragments(point, incoming, size * 0.55f, phase, new(0.72f, 0.69f, 0.62f, fade), 3, sparks: false);
                break;
            case ImpactSurface.Water:
                float lift = MathF.Sin(Mathf.Pi * phase);
                float height = size * (0.55f + lift * 1.8f);
                var vertical = Billboard(screen.Z, Vector3.Up);
                // The billboard's X axis points upwards along the jet.
                _impacts.Add(point + Vector3.Up * height * 0.36f, new(height, size * (0.53f + phase * 0.76f), 1),
                    vertical, new(0.72f, 0.90f, 1, 0.92f * fade * fade));
                _waterRings.Add(point + Vector3.Up * 0.025f, new(size * (0.8f + phase * 3.3f), size * (0.8f + phase * 3.3f), 1),
                    HorizontalQuad, new(0.64f, 0.85f, 0.96f, 0.8f * fade));
                Fragments(point, Vector3.Zero, size, phase, new(0.74f, 0.91f, 1, fade), 5, sparks: false);
                break;
            case ImpactSurface.Metal:
                const float sparkLife = 0.75f;
                if (phase < sparkLife)
                    Fragments(point, incoming, size * 1.75f, phase / sparkLife,
                        new(1, 0.77f, 0.33f, 1 - phase / sparkLife), 5, sparks: true);
                break;
        }
    }

    private void Fragments(Vector3 point, Vector3 incoming, float size, float phase, Color color, int count, bool sparks)
    {
        float turn = point.X * 1.37f + point.Z * 2.19f;
        var bias = -new Vector3(incoming.X, 0, incoming.Z) * (sparks ? 1.1f : 0.7f);
        for (int i = 0; i < count && _fragmentCount < FragmentBudget; i++, _fragmentCount++)
        {
            float angle = turn + i * (Mathf.Tau / count);
            var radial = (new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) + bias).Normalized();
            float speed = size * (0.65f + i * 0.17f);
            float lift = size * (0.7f + (i % 3) * 0.27f);
            var center = point + radial * (speed * (phase + 0.11f)) + Vector3.Up * (lift * (0.08f + phase * (1 - phase)));
            var direction = (radial * speed + Vector3.Up * (lift * (1 - 2 * phase))).Normalized();
            var up = MathF.Abs(direction.Y) < 0.99f ? Vector3.Up : Vector3.Right;
            float width = size * (sparks ? 0.07f : 0.095f);
            float length = width * (sparks ? 4.2f - phase * 1.5f : 1.6f);
            _impactFragments.Add(center, new(width, width, length), Basis.LookingAt(direction, up), color);
        }
    }
}
