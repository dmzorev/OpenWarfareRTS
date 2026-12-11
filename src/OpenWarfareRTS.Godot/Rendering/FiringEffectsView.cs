using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Firing, exhaust and impact cues evaluated from the shot clock in shared render batches.</summary>
internal sealed partial class FiringEffectsView
{
    private const float FlashSeconds = 0.075f, ImpactSeconds = 0.12f;
    internal const float LifetimeSeconds = 0.28f;
    internal static double LaunchLifetime(EffectStyle style) =>
        Math.Max(LifetimeSeconds, style.ProjectileEffects?.FlashSeconds ?? 0);

    private readonly ColoredMeshBatch _flashes = new(new QuadMesh { Size = Vector2.One }, "MuzzleFlashes", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
            void fragment() {
                vec2 p = UV - vec2(0.37, 0.5);
                float core = 1.0 - smoothstep(0.0, 0.13, length(p * vec2(1.0, 1.8)));
                float jet = (1.0 - smoothstep(0.0, 0.04, abs(p.y))) * smoothstep(-0.15, 0.0, p.x) *
                    (1.0 - smoothstep(0.05, 0.48, p.x));
                float flare = (1.0 - smoothstep(0.0, 0.035, abs(abs(p.y) - p.x * 0.7))) *
                    smoothstep(-0.01, 0.03, p.x) * (1.0 - smoothstep(0.05, 0.23, p.x));
                float glow = 1.0 - smoothstep(0.0, 0.36, length(p));
                ALBEDO = mix(COLOR.rgb, vec3(1.0, 0.98, 0.86), core);
                ALPHA = COLOR.a * max(max(core, jet), max(flare * 0.72, glow * glow * 0.35));
            }
            """ }
    });
    private readonly ColoredMeshBatch _tracers = new(new QuadMesh { Size = Vector2.One }, "BulletTracers", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
            void fragment() {
                float across = abs(UV.y - 0.5);
                float taper = mix(0.35, 1.0, UV.x);
                float hot = 1.0 - smoothstep(0.02, 0.23 * taper, across);
                float halo = 1.0 - smoothstep(0.0, 0.5 * taper, across);
                float profile = smoothstep(0.0, 0.55, UV.x) * (1.0 - smoothstep(0.89, 1.0, UV.x));
                ALBEDO = mix(COLOR.rgb, vec3(1.0, 0.99, 0.92), hot);
                ALPHA = COLOR.a * profile * max(hot, halo * 0.48);
            }
            """ }
    });
    private readonly ColoredMeshBatch _impacts = new(new QuadMesh { Size = Vector2.One }, "BulletImpacts", new ShaderMaterial
    {
        Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded, depth_draw_never, cull_disabled, shadows_disabled;
            void fragment() {
                vec2 p = UV - vec2(0.5);
                float shape = length(p) + 0.025 * sin(18.0 * p.x) * cos(24.0 * p.y);
                ALBEDO = COLOR.rgb * mix(1.0, 0.55, smoothstep(0.0, 0.35, shape));
                ALPHA = COLOR.a * (1.0 - smoothstep(0.04, 0.48, shape));
            }
            """ }
    });
    private readonly OmniLight3D[] _lights;
    private int _lightCount;
    internal Node3D Node { get; } = new() { Name = "FiringEffects" };

    internal FiringEffectsView(bool dynamicLights)
    {
        foreach (var batch in new[] { _flashes, _tracers, _impacts, _impactFragments, _waterRings })
        {
            batch.Node.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            Node.AddChild(batch.Node);
        }
        _lights = new OmniLight3D[dynamicLights ? 4 : 0];
        for (int i = 0; i < _lights.Length; i++)
        {
            var light = new OmniLight3D { LightColor = new("ffc27a"), OmniRange = 2.2f, Visible = false };
            Node.AddChild(light);
            _lights[i] = light;
        }
    }

    internal void BeginFrame()
    {
        _flashes.Clear();
        _tracers.Clear();
        _impacts.Clear();
        _impactFragments.Clear();
        _waterRings.Clear();
        _fragmentCount = 0;
        _lightCount = 0;
    }

    internal void DrawShot(Vector3 source, Vector3 target, EffectStyle style, float age, Vector3 cameraBack,
        float visibleFraction = 1, ImpactSurface surface = ImpactSurface.Dust)
    {
        if (style.SmallArms is not { } look || age < 0 || age >= LifetimeSeconds) return;
        var delta = target - source;
        float distance = delta.Length();
        var direction = distance > 0.003f ? delta / distance : Vector3.Forward;
        var flashColor = ColorOf(style.Color);
        var screen = Billboard(cameraBack, direction);
        // The lifetime of the flash is independent of the length of the tracer.
        if (age < FlashSeconds)
        {
            float decay = 1 - age / FlashSeconds;
            float size = (float)look.FlashSize * (0.8f + 0.2f * decay);
            Flash(source, direction, screen, size, flashColor, decay, (float)look.LightEnergy, 2.2f);
        }
        if (distance <= 0.003f) return;
        float travel = Math.Clamp(distance / (float)look.TracerSpeed, 0.045f, 0.16f);
        if (age < travel)
        {
            float phase = age / travel;
            float length = Math.Min((float)look.TracerLength, distance * 0.65f);
            float head = Mathf.Lerp(length, distance + length * 0.35f, phase);
            float tail = head - length;
            head = Math.Min(head, distance * visibleFraction);
            if (head - tail > 0.003f)
            {
                float width = (float)style.BeamWidth * 3;
                var up = cameraBack.Cross(direction).Normalized();
                if (up.LengthSquared() < 0.5f)
                    up = (MathF.Abs(direction.Y) < 0.99f ? Vector3.Up : Vector3.Right).Cross(direction).Normalized();
                var orientation = new Basis(direction, up, direction.Cross(up));
                var center = source + direction * ((tail + head) / 2);
                _tracers.Add(center, new(head - tail, width, 1), orientation, flashColor with { A = 0.9f });
            }
        }
        else if (visibleFraction == 1 && surface != ImpactSurface.Suppressed && age < travel + ImpactSeconds)
        {
            float phase = (age - travel) / ImpactSeconds;
            float size = (float)style.ImpactSize;
            if (surface is ImpactSurface.Metal or ImpactSurface.Air or ImpactSurface.SoftTarget or ImpactSurface.Neutral)
            {
                var color = surface == ImpactSurface.SoftTarget ? new Color(0.65f, 0.61f, 0.52f) : ColorOf(style.ImpactColor);
                Cloud(target, screen, size * (0.65f + phase), color with { A = 0.66f * (1 - phase) });
            }
            SurfaceResponse(target, direction, screen, surface, size, phase);
        }
    }

    internal void DrawProjectileLaunch(Vector3 source, Vector3 direction, EffectStyle style, float age, Vector3 cameraBack)
    {
        if (style.ProjectileEffects is not { } look || age < 0) return;
        var screen = Billboard(cameraBack, direction);
        if (look.FlashSize > 0 && age < look.FlashSeconds)
        {
            float decay = 1 - age / (float)look.FlashSeconds;
            float size = (float)look.FlashSize * (0.77f + 0.23f * decay);
            Flash(source, direction, screen, size, ColorOf(style.Color), decay, (float)look.LightEnergy, size * 4);
        }
        if (look.MuzzleSmokeSize > 0 && age < 0.28f)
        {
            float phase = age / 0.28f;
            float size = (float)look.MuzzleSmokeSize;
            float drift = look.ExhaustLength > 0 ? -(phase + 0.22f) : phase;
            var center = source + direction * (drift * size * 0.7f) + Vector3.Up * (phase * size * 0.35f);
            Cloud(center, screen, size * (0.65f + phase), new(0.66f, 0.61f, 0.52f, 0.55f * (1 - phase)));
        }
    }

    internal void DrawProjectileImpact(Vector3 target, EffectStyle style, float phase, Vector3 cameraBack,
        ImpactSurface surface = ImpactSurface.Neutral, Vector3 incoming = default)
    {
        if (style.ProjectileEffects is not { } look) return;
        var screen = Billboard(cameraBack, Vector3.Right);
        float size = (float)style.ImpactSize;
        if (phase < 0.42f && surface != ImpactSurface.Water)
        {
            float hot = 1 - phase / 0.42f;
            var color = ColorOf(style.ImpactColor).Lerp(new Color(1, 0.95f, 0.72f), hot);
            Cloud(target + Vector3.Up * (size * 0.12f), screen, size * (0.75f + phase * 1.8f), color with { A = hot });
        }
        float secondary = surface is ImpactSurface.Water or ImpactSurface.Metal
            ? size : (float)look.ImpactSmokeSize;
        if (secondary > 0) SurfaceResponse(target, incoming, screen, surface, secondary, phase);
    }

    internal void DrawExhaust(Vector3 tail, Vector3 forward, EffectStyle style, double time, long id, Vector3 cameraBack)
    {
        if (style.ProjectileEffects is not { ExhaustLength: > 0 } look) return;
        float length = (float)look.ExhaustLength * (0.88f + 0.12f * MathF.Sin((float)(time % 1000) * 2.7f + id % 17));
        var screen = Billboard(cameraBack, -forward);
        _flashes.Add(tail + screen.X * (length * 0.13f), new(length, (float)style.Size * 0.54f, 1),
            screen, ColorOf(style.Color) with { A = 0.84f });
    }

    private void Flash(Vector3 source, Vector3 direction, Basis screen, float size, Color color,
        float decay, float lightEnergy, float lightRange)
    {
        _flashes.Add(source + screen.X * (size * 0.13f), new(size, size * 0.66f, 1), screen,
            color with { A = decay * decay });
        if (lightEnergy <= 0 || _lightCount >= _lights.Length) return;
        var light = _lights[_lightCount++];
        light.Position = source + direction * 0.09f;
        light.OmniRange = lightRange;
        light.LightEnergy = lightEnergy * decay * decay;
        light.Visible = true;
    }

    private void Cloud(Vector3 point, Basis screen, float size, Color color) =>
        _impacts.Add(point, new(size, size, 1), screen, color);

    private static Color ColorOf(double[] color) => new((float)color[0], (float)color[1], (float)color[2]);

    internal void Publish()
    {
        _flashes.Publish();
        _tracers.Publish();
        _impacts.Publish();
        _impactFragments.Publish();
        _waterRings.Publish();
        for (int i = _lightCount; i < _lights.Length; i++) _lights[i].Visible = false;
    }

    private static Basis Billboard(Vector3 cameraBack, Vector3 direction)
    {
        var normal = cameraBack.Normalized();
        var right = direction.Slide(normal).Normalized();
        if (right.LengthSquared() < 0.5f)
            right = (MathF.Abs(normal.Y) < 0.99f ? Vector3.Up : Vector3.Forward).Cross(normal).Normalized();
        return new(right, normal.Cross(right), normal);
    }

    internal static bool Visible(FrameExchange.FrameLease? frame, WorldPosition point) =>
        frame is not { FogCellSize: > 0 } fog || (uint)point.X < (uint)fog.FogWidth && (uint)point.Y < (uint)fog.FogDepth &&
            VisibleCell(fog, point.X / fog.FogCellSize, point.Y / fog.FogCellSize);

    /// <summary>Stops the tracer at the first fog cell boundary, even when both ends are visible.</summary>
    internal static float VisibleFraction(FrameExchange.FrameLease? frame, WorldPosition source, WorldPosition target)
    {
        if (frame is not { FogCellSize: > 0 } fog) return 1;
        if (!Visible(fog, source)) return 0;
        int size = fog.FogCellSize, x = source.X / size, y = source.Y / size;
        double dx = (double)target.X - source.X, dy = (double)target.Y - source.Y;
        int stepX = Math.Sign(dx), stepY = Math.Sign(dy);
        double advanceX = stepX == 0 ? double.PositiveInfinity : size / Math.Abs(dx);
        double advanceY = stepY == 0 ? double.PositiveInfinity : size / Math.Abs(dy);
        double nextX = stepX == 0 ? double.PositiveInfinity : ((x + (stepX > 0 ? 1 : 0)) * (double)size - source.X) / dx;
        double nextY = stepY == 0 ? double.PositiveInfinity : ((y + (stepY > 0 ? 1 : 0)) * (double)size - source.Y) / dy;
        while (Math.Min(nextX, nextY) < 1)
        {
            double crossed = Math.Min(nextX, nextY);
            if (nextX == crossed) { x += stepX; nextX += advanceX; }
            if (nextY == crossed) { y += stepY; nextY += advanceY; }
            if (!VisibleCell(fog, x, y)) return (float)crossed;
        }
        return Visible(fog, target) ? 1 : MathF.BitDecrement(1);
    }

    private static bool VisibleCell(FrameExchange.FrameLease fog, int x, int y) =>
        (uint)x < (uint)fog.FogColumns && (uint)y < (uint)fog.FogRows &&
        fog.FogStates[y * fog.FogColumns + x] == CellVisibility.Visible;
}
