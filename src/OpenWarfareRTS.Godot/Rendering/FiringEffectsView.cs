using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Godot.Rendering;

/// <summary>Firing, exhaust and impact cues evaluated from the shot clock in shared render batches.</summary>
internal sealed partial class FiringEffectsView
{
    private const float ImpactSeconds = 0.12f;
    internal const float LifetimeSeconds = 0.28f;
    internal static double LaunchLifetime(EffectStyle style)
    {
        double visual = LifetimeSeconds;
        if (style.SmallArms is { GroundBurstSeconds: > 0 } burst)
            visual = Math.Max(visual, 0.16 + burst.GroundBurstSeconds);
        if (style.ProjectileEffects is { } launch)
        {
            visual = Math.Max(visual, launch.FlashSeconds);
            if (launch.MuzzleSmokeSize > 0) visual = Math.Max(visual, launch.MuzzleSmokeSeconds);
            if (launch.GroundDustSize > 0) visual = Math.Max(visual, launch.GroundDustSeconds);
        }
        return Math.Max(visual, style.Recoil?.Duration ?? 0);
    }

    internal static bool HasTracer(EffectStyle style, WeaponDefinition weapon, WorldEvent shot)
    {
        int every = style.SmallArms?.TracerEvery ?? 1;
        return every == 1 || (shot.Tick / Math.Max(1, weapon.BurstIntervalTicks) + shot.Entity.Value + shot.Mount) % every == 0;
    }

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
    private readonly ColoredMeshBatch _exhaust;
    private int _lightCount;
    internal Node3D Node { get; } = new() { Name = "FiringEffects" };

    internal FiringEffectsView(bool dynamicLights)
    {
        _exhaust = new(new QuadMesh { Size = Vector2.One }, "RocketExhaust", _flashes.Node.Multimesh.Mesh.SurfaceGetMaterial(0));
        foreach (var batch in new[] { _flashes, _exhaust, _tracers, _flames, _impacts, _impactFragments, _waterRings, _plasmaTrails, _plasmaImpacts, _plasmaWaves })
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
        _exhaust.Clear();
        _tracers.Clear();
        _flames.Clear();
        _impacts.Clear();
        _impactFragments.Clear();
        _waterRings.Clear();
        _plasmaTrails.Clear();
        _plasmaImpacts.Clear();
        _plasmaWaves.Clear();
        _fragmentCount = 0;
        _lightCount = 0;
    }

    internal void DrawShot(Vector3 source, Vector3 target, EffectStyle style, float age, Vector3 cameraBack,
        float visibleFraction = 1, ImpactSurface surface = ImpactSurface.Dust, bool tracer = true)
    {
        if (style.SmallArms is not { } look || age < 0 || age >= LaunchLifetime(style)) return;
        var delta = target - source;
        float distance = delta.Length();
        var direction = distance > 0.003f ? delta / distance : Vector3.Forward;
        var flashColor = ColorOf(style.Color);
        var screen = Billboard(cameraBack, direction);
        // The lifetime of the flash is independent of the length of the tracer.
        if (age < look.FlashSeconds)
        {
            float decay = 1 - age / (float)look.FlashSeconds;
            float size = (float)look.FlashSize * (0.8f + 0.2f * decay);
            Flash(source, direction, screen, size, flashColor, decay, (float)look.LightEnergy, 2.2f);
        }
        if (style.ProjectileEffects is { } muzzle) DrawMuzzleSmoke(source, direction, screen, muzzle, age);
        if (distance <= 0.003f) return;
        float travel = Math.Clamp(distance / (float)look.TracerSpeed, 0.045f, 0.16f);
        if (look.Flame)
        {
            DrawFlame(source, delta, screen, age, travel, visibleFraction, style);
            return;
        }
        if (age < travel && tracer)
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
        else if (age >= travel && visibleFraction == 1 && surface != ImpactSurface.Suppressed)
        {
            bool groundBurst = look.GroundBurstSeconds > 0 && surface is ImpactSurface.Dust or ImpactSurface.Mud or ImpactSurface.Stone;
            float phase = (age - travel) / (groundBurst ? (float)look.GroundBurstSeconds : ImpactSeconds);
            if (phase >= 1) return;
            float size = (float)style.ImpactSize;
            if (groundBurst)
            {
                float lift = Mathf.Sqrt(phase);
                var vertical = Billboard(cameraBack, Vector3.Up);
                var plume = target + Vector3.Up * (size * (0.18f + lift)) +
                    new Vector3(direction.X, 0, direction.Z) * (size * phase * 0.32f);
                _impacts.Add(plume, new(size * (0.9f + lift), size * (0.53f + phase), 1), vertical,
                    new(0.67f, 0.52f, 0.35f, 0.82f * (1 - phase)));
                if (phase < 0.24f)
                    Cloud(target + Vector3.Up * size * 0.16f, screen, size * 0.66f, new(1, 0.72f, 0.29f, 1 - phase / 0.24f));
                Fragments(target, direction, size, phase, new(0.46f, 0.34f, 0.22f, 1 - phase), 4, sparks: false);
            }
            if (surface is ImpactSurface.Metal or ImpactSurface.Air or ImpactSurface.SoftTarget or ImpactSurface.Neutral)
            {
                var color = surface == ImpactSurface.SoftTarget ? new Color(0.65f, 0.61f, 0.52f) : ColorOf(style.ImpactColor);
                Cloud(target, screen, size * (0.65f + phase), color with { A = 0.66f * (1 - phase) });
            }
            SurfaceResponse(target, direction, screen, surface, size, phase);
        }
    }

    internal void DrawProjectileLaunch(Vector3 source, Vector3 direction, EffectStyle style, float age, Vector3 cameraBack,
        Vector3? ground = null)
    {
        if (style.ProjectileEffects is not { } look || age < 0) return;
        var screen = Billboard(cameraBack, direction);
        if (look.FlashSize > 0 && age < look.FlashSeconds)
        {
            float decay = 1 - age / (float)look.FlashSeconds;
            float size = (float)look.FlashSize * (0.77f + 0.23f * decay);
            Flash(source, direction, screen, size, ColorOf(style.Color), decay, (float)look.LightEnergy, size * 4);
        }
        DrawMuzzleSmoke(source, direction, screen, look, age);
        if (ground is { } anchor && look.GroundDustSize > 0 && age < look.GroundDustSeconds)
        {
            float phase = age / (float)look.GroundDustSeconds;
            float size = (float)look.GroundDustSize;
            float spread = size * (0.37f + 0.98f * Mathf.Sqrt(phase));
            bool vertical = Math.Abs(direction.Y) > 0.96f;
            var forward = vertical ? Vector3.Forward : new Vector3(direction.X, 0, direction.Z).Normalized();
            if (forward == Vector3.Zero) forward = Vector3.Forward;
            var side = Vector3.Up.Cross(forward);
            var tint = new Color(0.59f, 0.50f, 0.39f, 0.52f * Math.Min(1, age / 0.06f) * (1 - phase));
            float bias = vertical ? 0 : (float)look.GroundDustBias;
            var center = anchor + forward * (spread * bias) + Vector3.Up * (0.10f + phase * size * 0.28f);
            Cloud(center + side * spread, screen, size * (0.62f + phase), tint);
            Cloud(center - side * spread, screen, size * (0.55f + phase), tint);
            Cloud(center + forward * (bias < 0 ? -spread : spread), screen, size * (0.70f + phase), tint);
            if (vertical) Cloud(center - forward * spread, screen, size * (0.66f + phase), tint);
        }
    }

    private void DrawMuzzleSmoke(Vector3 source, Vector3 direction, Basis screen, ProjectileEffectStyle look, float age)
    {
        if (look.MuzzleSmokeSize <= 0 || age >= look.MuzzleSmokeSeconds) return;
        float phase = age / (float)look.MuzzleSmokeSeconds;
        float size = (float)look.MuzzleSmokeSize;
        float travel = look.MuzzleSmokeTravel is { } authored ? (float)authored * Mathf.Sqrt(phase) :
            (look.ExhaustLength > 0 ? -(phase + 0.22f) : phase) * size * 0.7f;
        var center = source + direction * travel + Vector3.Up * (phase * size * 0.35f);
        var color = new Color(0.66f, 0.61f, 0.52f, 0.55f * (1 - phase));
        Cloud(center, screen, size * (0.65f + phase), color);
        if (look.MuzzleSmokeTravel is not null)
            Cloud(source.Lerp(center, 0.47f), screen, size * (0.42f + phase * 0.52f), color with { A = color.A * 0.54f });
    }

    internal static WorldPosition? GroundDustPoint(WorldEvent shot, EffectStyle style, NavigationGrid? grid, int waterTerrain)
    {
        if (style.ProjectileEffects is not { GroundDustSize: > 0 } || grid is null || shot.Departure.Tick == 0) return null;
        var origin = shot.Departure.Origin;
        if ((uint)origin.X >= (long)grid.Width * grid.CellSize || (uint)origin.Y >= (long)grid.Height * grid.CellSize ||
            grid.TerrainAt(origin) == waterTerrain) return null;
        int height = grid.SurfaceElevationAt(origin);
        return Math.Abs((long)origin.Elevation - height) <= WorldPosition.UnitsPerCell / 5 ? origin with { Elevation = height } : null;
    }

    internal void DrawProjectileImpact(Vector3 target, EffectStyle style, float phase, Vector3 cameraBack,
        ImpactSurface surface = ImpactSurface.Neutral, Vector3 incoming = default)
    {
        if (style.ProjectileEffects is not { } look) return;
        var screen = Billboard(cameraBack, Vector3.Right);
        if (look.Plasma)
        {
            PlasmaImpact(target, style, screen, phase, surface);
            return;
        }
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

    internal void DrawExhaust(Vector3 tail, Vector3 forward, EffectStyle style, RocketSmokeView.Motor motor,
        double time, long id, Vector3 cameraBack)
    {
        if (motor.Exhaust < 0.01f) return;
        float length = motor.Exhaust * (0.88f + 0.12f * MathF.Sin((float)(time % 1000) * 2.7f + id % 17));
        var screen = Billboard(cameraBack, -forward);
        _exhaust.Add(tail + screen.X * (length * 0.13f), new(length, Math.Min((float)style.Size * 0.54f, length * 0.5f), 1),
            screen, ColorOf(style.Color) with { A = 0.84f });
    }

    private void Flash(Vector3 source, Vector3 direction, Basis screen, float size, Color color,
        float decay, float lightEnergy, float lightRange)
    {
        _flashes.Add(source + screen.X * (size * 0.13f), new(size, size * 0.66f, 1), screen,
            color with { A = decay * decay });
        Light(source + direction * 0.09f, new Color(0xffc27affu), lightEnergy * decay * decay, lightRange);
    }

    private void Light(Vector3 position, Color color, float energy, float range)
    {
        if (energy <= 0 || _lightCount >= _lights.Length) return;
        var light = _lights[_lightCount++];
        light.Position = position;
        light.LightColor = color;
        light.OmniRange = range;
        light.LightEnergy = energy;
        light.Visible = true;
    }

    private void Cloud(Vector3 point, Basis screen, float size, Color color) =>
        _impacts.Add(point, new(size, size, 1), screen, color);

    private static Color ColorOf(double[] color) => new((float)color[0], (float)color[1], (float)color[2]);

    internal void Publish()
    {
        _flashes.Publish();
        _exhaust.Publish();
        _tracers.Publish();
        _flames.Publish();
        _impacts.Publish();
        _impactFragments.Publish();
        _waterRings.Publish();
        _plasmaTrails.Publish();
        _plasmaImpacts.Publish();
        _plasmaWaves.Publish();
        for (int i = _lightCount; i < _lights.Length; i++) _lights[i].Visible = false;
    }

    internal static Basis Billboard(Vector3 cameraBack, Vector3 direction)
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
