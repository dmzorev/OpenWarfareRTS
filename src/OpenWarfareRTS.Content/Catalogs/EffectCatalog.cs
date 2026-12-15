using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using DeclarativeContent;

namespace OpenWarfareRTS.Content;

public sealed record MountedRocketStyle(double ChassisOffset, double TailOffset, double Height, double LaunchPitch, bool FollowsBody);
public sealed record SmallArmsStyle(double FlashSize, double TracerLength, double TracerSpeed, double LightEnergy,
    double FallbackMuzzleHeight, double FlashSeconds = 0.075, int TracerEvery = 1, double GroundBurstSeconds = 0, bool Flame = false);
public sealed record ProjectileEffectStyle(double FlashSize, double FlashSeconds, double MuzzleSmokeSize,
    double ImpactSmokeSize, double ExhaustLength, double LightEnergy, double MuzzleSmokeSeconds = 0.28,
    double? MuzzleSmokeTravel = null, double GroundDustSize = 0, double GroundDustSeconds = 0.8, double GroundDustBias = 0.2, bool Plasma = false);
public sealed record RocketPhaseStyle(double ExhaustLength, double SmokeSize, int SmokeTicks, double SmokeOpacity);
public sealed record RocketMotorStyle(double? BoostSeconds, double BlendSeconds, RocketPhaseStyle Boost, RocketPhaseStyle Sustain,
    double? CoastAt = null);
public enum WeaponShotSound { Rifle, MachineGun, Cannon, Artillery, Rocket, HeavyRocket, Throw, Beam, RotaryCannon, HeavyGunner, Flame }
public sealed record ImpactAftermathStyle(double Size, double ScorchSeconds, double DustSeconds);
public sealed record RecoilStyle(double Travel, double KickSeconds, double ReturnSeconds)
{
    public double Duration => KickSeconds + ReturnSeconds;

    public float Displacement(double age)
    {
        if (age <= 0 || age >= Duration) return 0;
        if (age < KickSeconds) return (float)(Travel * Smooth(age / KickSeconds));
        return (float)(Travel * (1 - Smooth((age - KickSeconds) / ReturnSeconds)));

        static double Smooth(double t) => t * t * (3 - 2 * t);
    }
}
public sealed record EffectStyle(double[] Color, double Size, double[] ImpactColor, double ImpactSize, int DurationTicks,
    double BeamWidth, string? ProjectileTexture = null, double SmokeSize = 0.12, int SmokeTicks = 15,
    MountedRocketStyle? MountedRocket = null, string? ProjectileModel = null, bool BubbleTrail = false,
    SmallArmsStyle? SmallArms = null, ProjectileEffectStyle? ProjectileEffects = null, RecoilStyle? Recoil = null,
    RocketMotorStyle? RocketMotor = null, WeaponShotSound? ShotSound = null, ImpactAftermathStyle? ImpactAftermath = null,
    bool AirDrop = false, int? AirLaunchDelayTicks = null);

/// <summary>Adapter-only presentation keyed by semantic weapon ID; excluded from gameplay hashes.</summary>
public sealed class EffectCatalog
{
    public ReadOnlyDictionary<string, EffectStyle> Weapons { get; }
    private EffectCatalog(Dictionary<string, EffectStyle> weapons) => Weapons = new(weapons);
    public static EffectCatalog Load(IEnumerable<ContentSource> sources)
    {
        var definitions = DefinitionSet.Load(sources);
        var registry = new TraitRegistry<string>().Register<Options>("Effect", (_, _, o) => o, required: true);
        registry.ValidateTemplates(definitions);
        var result = new Dictionary<string, EffectStyle>(StringComparer.Ordinal);
        foreach (var (id, node) in definitions.Concrete)
        {
            var o = registry.Compile(id, node).Create(id).Single<Options>();
            if (o.Color.Length != 3 || o.ImpactColor.Length != 3 || o.Color.Concat(o.ImpactColor).Any(v => !double.IsFinite(v) || v < 0 || v > 1)) throw node.Error(id + ".Effect", "Colors require three finite values in 0..1.");
            if (o.ProjectileTexture is { } texture && !texture.StartsWith("res://", StringComparison.Ordinal))
                throw node.Error(id + ".Effect.ProjectileTexture", "Expected a Godot resource path.");
            if (o.ProjectileModel is { } model && (!model.StartsWith("res://", StringComparison.Ordinal) ||
                !model.EndsWith(".glb", StringComparison.Ordinal) || o.ProjectileTexture is not null))
                throw node.Error(id + ".Effect.ProjectileModel", "Expected a GLB resource in place of ProjectileTexture.");
            var rocket = o.MountedRocket;
            if (o.AirDrop && (o.ProjectileModel is null || rocket is not null || o.BubbleTrail))
                throw node.Error(id + ".Effect.AirDrop", "An air drop requires a projectile model without a rocket rack or bubble trail.");
            if (rocket is not null && o.ProjectileTexture is null && o.ProjectileModel is null)
                throw node.Error(id + ".Effect.MountedRocket", "A mounted rocket requires a projectile texture or model.");
            var smallArms = o.SmallArms;
            var projectile = o.ProjectileEffects;
            var recoil = o.Recoil;
            var motor = o.RocketMotor;
            if (o.AirLaunchDelayTicks is int delay && (delay is < 0 or > 3 || o.AirDrop || rocket is not null ||
                o.ProjectileModel is null || o.BubbleTrail || motor is null))
                throw node.Error(id + ".Effect.AirLaunchDelayTicks", "An air launch requires a model, motor and a delay of 0–3 ticks.");
            var aftermath = o.ImpactAftermath;
            result.Add(id, new(o.Color, o.Size, o.ImpactColor, o.ImpactSize, o.DurationTicks, o.BeamWidth, o.ProjectileTexture,
                o.SmokeSize, o.SmokeTicks, rocket is null ? null :
                new(rocket.ChassisOffset, rocket.TailOffset, rocket.Height, rocket.LaunchPitch, rocket.FollowsBody), o.ProjectileModel, o.BubbleTrail,
                smallArms is null ? null : new(smallArms.FlashSize, smallArms.TracerLength, smallArms.TracerSpeed,
                    smallArms.LightEnergy, smallArms.FallbackMuzzleHeight, smallArms.FlashSeconds, smallArms.TracerEvery, smallArms.GroundBurstSeconds, smallArms.Flame),
                projectile is null ? null : new(projectile.FlashSize, projectile.FlashSeconds, projectile.MuzzleSmokeSize,
                    projectile.ImpactSmokeSize, projectile.ExhaustLength, projectile.LightEnergy, projectile.MuzzleSmokeSeconds,
                    projectile.MuzzleSmokeTravel, projectile.GroundDustSize, projectile.GroundDustSeconds, projectile.GroundDustBias, projectile.Plasma),
                recoil is null ? null : new(recoil.Travel, recoil.KickSeconds, recoil.ReturnSeconds),
                motor is null ? null : new(motor.BoostSeconds, motor.BlendSeconds, motor.Boost.ToStyle(), motor.Sustain.ToStyle(), motor.CoastAt),
                o.ShotSound, aftermath is null ? null : new(aftermath.Size, aftermath.ScorchSeconds, aftermath.DustSeconds), o.AirDrop, o.AirLaunchDelayTicks));
        }
        return new(result);
    }
    private sealed class Options
    {
        public double[] Color { get; set; } = [1, 0.8, 0.2];
        public double[] ImpactColor { get; set; } = [1, 0.4, 0.1];
        [Range(0.01, 4)] public double Size { get; set; } = 0.15;
        [Range(0.01, 16)] public double ImpactSize { get; set; } = 0.7;
        [Range(1, 1000)] public int DurationTicks { get; set; } = 6;
        [Range(0.01, 1)] public double BeamWidth { get; set; } = 0.04;
        public string? ProjectileTexture { get; set; }
        public string? ProjectileModel { get; set; }
        public bool BubbleTrail { get; set; }
        public bool AirDrop { get; set; }
        public int? AirLaunchDelayTicks { get; set; }
        public SmallArmsOptions? SmallArms { get; set; }
        public ProjectileEffectOptions? ProjectileEffects { get; set; }
        public RecoilOptions? Recoil { get; set; }
        public RocketMotorOptions? RocketMotor { get; set; }
        public WeaponShotSound? ShotSound { get; set; }
        public ImpactAftermathOptions? ImpactAftermath { get; set; }
        [Range(0.01, 4)] public double SmokeSize { get; set; } = 0.12;
        [Range(1, 120)] public int SmokeTicks { get; set; } = 15;
        public RocketOptions? MountedRocket { get; set; }
    }
    private sealed class SmallArmsOptions
    {
        [Range(0.01, 2)] public double FlashSize { get; set; } = 0.3;
        [Range(0.01, 4)] public double TracerLength { get; set; } = 0.8;
        [Range(1.0, 256.0)] public double TracerSpeed { get; set; } = 38;
        [Range(0.0, 4.0)] public double LightEnergy { get; set; }
        [Range(0.0, 8.0)] public double FallbackMuzzleHeight { get; set; }
        [Range(0.02, 0.2)] public double FlashSeconds { get; set; } = 0.075;
        [Range(0.0, 1.0)] public double GroundBurstSeconds { get; set; }
        public bool Flame { get; set; }
        [Range(1, 16)] public int TracerEvery { get; set; } = 1;
    }
    private sealed class ProjectileEffectOptions
    {
        public bool Plasma { get; set; }
        [Range(0.0, 8.0)] public double FlashSize { get; set; }
        [Range(0.02, 0.5)] public double FlashSeconds { get; set; } = 0.1;
        [Range(0.0, 8.0)] public double MuzzleSmokeSize { get; set; }
        [Range(0.0, 16.0)] public double ImpactSmokeSize { get; set; }
        [Range(0.0, 8.0)] public double ExhaustLength { get; set; }
        [Range(0.0, 4.0)] public double LightEnergy { get; set; }
        [Range(0.02, 3.0)] public double MuzzleSmokeSeconds { get; set; } = 0.28;
        [Range(-8.0, 8.0)] public double? MuzzleSmokeTravel { get; set; }
        [Range(0.0, 8.0)] public double GroundDustSize { get; set; }
        [Range(0.02, 3.0)] public double GroundDustSeconds { get; set; } = 0.8;
        [Range(-2.0, 2.0)] public double GroundDustBias { get; set; } = 0.2;
    }
    private sealed class ImpactAftermathOptions
    {
        [Range(0.25, 4.0)] public double Size { get; set; } = 1.0;
        [Range(0.0, 40.0)] public double ScorchSeconds { get; set; } = 7.0;
        [Range(0.0, 8.0)] public double DustSeconds { get; set; } = 1.8;
    }
    private sealed class RecoilOptions
    {
        [Range(0.0, 2.0)] public double Travel { get; set; }
        [Range(0.005, 0.4)] public double KickSeconds { get; set; } = 0.025;
        [Range(0.01, 2.0)] public double ReturnSeconds { get; set; } = 0.135;
    }
    private sealed class RocketMotorOptions
    {
        [Range(0.0, 4.0)] public double? BoostSeconds { get; set; }
        [Range(0.01, 1.0)] public double BlendSeconds { get; set; } = 0.12;
        [Required] public RocketPhaseOptions Boost { get; set; } = new();
        [Required] public RocketPhaseOptions Sustain { get; set; } = new();
        [Range(0.35, 1.0)] public double? CoastAt { get; set; }
    }
    private sealed class RocketPhaseOptions
    {
        [Range(0.0, 8.0)] public double ExhaustLength { get; set; }
        [Range(0.0, 4.0)] public double SmokeSize { get; set; }
        [Range(1, 120)] public int SmokeTicks { get; set; } = 15;
        [Range(0.0, 1.0)] public double SmokeOpacity { get; set; } = 0.78;

        public RocketPhaseStyle ToStyle() => new(ExhaustLength, SmokeSize, SmokeTicks, SmokeOpacity);
    }
    private sealed class RocketOptions
    {
        [Range(-16.0, 16.0)] public double ChassisOffset { get; set; }
        [Range(-16.0, 16.0)] public double TailOffset { get; set; }
        [Range(0.0, 8.0)] public double Height { get; set; }
        [Range(0.0, 90.0)] public double LaunchPitch { get; set; }
        public bool FollowsBody { get; set; }
    }
}
