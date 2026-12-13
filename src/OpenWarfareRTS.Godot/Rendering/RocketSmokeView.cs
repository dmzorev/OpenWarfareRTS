using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;

namespace OpenWarfareRTS.Godot.Rendering;

internal sealed class RocketSmokeView
{
    private const int MaxSmokePuffs = 4096;
    internal readonly record struct Motor(float Exhaust, float SmokeSize, float SmokeTicks, float SmokeOpacity)
    {
        public static Motor At(EffectStyle style, WeaponDefinition weapon, in ProjectilePose shot, double time, int tickRate)
        {
            if (style.AirLaunchDelayTicks is > 0 && shot.Departure.Tick > 0)
            {
                time -= 1 + style.AirLaunchDelayTicks.Value;
                if (time < shot.Departure.Tick) return default;
            }
            if (style.RocketMotor is not { } motor)
                return new((float)(style.ProjectileEffects?.ExhaustLength ?? 0), (float)style.SmokeSize, style.SmokeTicks, 0.78f);
            float blend = 1;
            if (shot.Departure.Tick > 0)
            {
                double boost = motor.BoostSeconds ?? Math.Max(0.2, (double)weapon.VerticalLaunchTicks / tickRate);
                // Ignition covers the configured vertical leg even if the usual boost is shorter.
                boost = Math.Max(boost, (double)weapon.VerticalLaunchTicks / tickRate);
                blend = Mathf.SmoothStep(0, 1, (float)(((time - shot.Departure.Tick) / tickRate - boost) / motor.BlendSeconds));
            }
            float intensity = 1;
            if (motor.CoastAt is double coast && weapon.HasFlightProfile && shot.LaunchProjection is { } flight)
            {
                float cutoff = (float)coast;
                float progress = flight.ProfileProgress;
                if (progress >= cutoff) return default;

                // Keep a middle phase on short flights as well as on long flights.
                blend = Math.Max(blend, Mathf.SmoothStep(cutoff * 0.30f, cutoff * 0.52f, progress));
                intensity = 1 - Mathf.SmoothStep(cutoff * 0.80f, cutoff, progress);
            }
            return new(Mix(motor.Boost.ExhaustLength, motor.Sustain.ExhaustLength) * intensity,
                Mix(motor.Boost.SmokeSize, motor.Sustain.SmokeSize),
                Mix(motor.Boost.SmokeTicks, motor.Sustain.SmokeTicks),
                Mix(motor.Boost.SmokeOpacity, motor.Sustain.SmokeOpacity) * intensity);

            float Mix(double from, double to) => (float)(from + (to - from) * blend);
        }
    }

    private readonly record struct SmokePuff(Vector3 Position, WorldPosition GroundPoint, float Size, float Opacity, double Start, float Duration);
    private readonly List<SmokePuff> _puffs = [];
    private readonly ColoredMeshBatch _smoke = SmokeBatch();

    internal MultiMeshInstance3D Node => _smoke.Node;
    internal void Clear() => _puffs.Clear();

    private static ColoredMeshBatch SmokeBatch()
    {
        var texture = new GradientTexture2D
        {
            Width = 32, Height = 32, Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new(0.5f, 0.5f), FillTo = new(1, 0.5f),
            Gradient = new Gradient
            {
                Offsets = [0, 0.45f, 1],
                Colors = [Colors.White, new(1, 1, 1, 0.6f), new(1, 1, 1, 0)]
            }
        };
        var material = new StandardMaterial3D
        {
            AlbedoTexture = texture, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, BillboardKeepScale = true,
            VertexColorUseAsAlbedo = true, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha
        };
        return new(new QuadMesh { Size = Vector2.One }, "RocketSmoke", material);
    }

    internal void Emit(Vector3 from, Vector3 to, ProjectilePose shot, Motor motor, long tick)
    {
        if (motor.SmokeSize < 0.01f || motor.SmokeOpacity < 0.01f || _puffs.Count >= MaxSmokePuffs) return;
        float distance = from.DistanceTo(to);
        int samples = Math.Clamp(Mathf.CeilToInt(distance / Math.Max(0.12f, motor.SmokeSize * 0.76f)), 1, 5);
        for (int i = 0; i < samples && _puffs.Count < MaxSmokePuffs; i++)
        {
            float fraction = distance < 0.001f ? 0 : (i + 0.5f) / samples;
            var point = new WorldPosition(Along(shot.Previous.X, shot.Current.X, fraction),
                Along(shot.Previous.Y, shot.Current.Y, fraction), Along(shot.Previous.Elevation, shot.Current.Elevation, fraction));
            _puffs.Add(new(from.Lerp(to, fraction), point, motor.SmokeSize, motor.SmokeOpacity, tick + (double)fraction, motor.SmokeTicks));
        }

        static int Along(int a, int b, float t) => a + (int)(((long)b - a) * (double)t);
    }

    internal void Publish(double time, FrameExchange.FrameLease? observation)
    {
        _smoke.Clear();
        int write = 0;
        for (int read = 0; read < _puffs.Count; read++)
        {
            var puff = _puffs[read];
            float age = (float)((time - puff.Start) / puff.Duration);
            if (age >= 1) continue;
            _puffs[write++] = puff;
            if (age < 0 || !FiringEffectsView.Visible(observation, puff.GroundPoint)) continue;
            float size = puff.Size * (1 + age * 1.9f);
            var color = new Color(0.66f + 0.16f * (1 - age), 0.64f + 0.11f * (1 - age), 0.61f, puff.Opacity * (1 - age) * (1 - age));
            _smoke.Add(puff.Position + Vector3.Up * (age * puff.Size), Vector3.One * size, 0, color);
        }
        if (write < _puffs.Count) _puffs.RemoveRange(write, _puffs.Count - write);
        _smoke.Publish();
    }
}
