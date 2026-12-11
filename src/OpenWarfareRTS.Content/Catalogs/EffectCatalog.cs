using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using DeclarativeContent;

namespace OpenWarfareRTS.Content;

public sealed record MountedRocketStyle(double ChassisOffset, double TailOffset, double Height, double LaunchPitch, bool FollowsBody);
public sealed record SmallArmsStyle(double FlashSize, double TracerLength, double TracerSpeed, double LightEnergy,
    double FallbackMuzzleHeight);
public sealed record ProjectileEffectStyle(double FlashSize, double FlashSeconds, double MuzzleSmokeSize,
    double ImpactSmokeSize, double ExhaustLength, double LightEnergy);
public sealed record EffectStyle(double[] Color, double Size, double[] ImpactColor, double ImpactSize, int DurationTicks,
    double BeamWidth, string? ProjectileTexture = null, double SmokeSize = 0.12, int SmokeTicks = 15,
    MountedRocketStyle? MountedRocket = null, string? ProjectileModel = null, bool BubbleTrail = false,
    SmallArmsStyle? SmallArms = null, ProjectileEffectStyle? ProjectileEffects = null);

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
            if (rocket is not null && o.ProjectileTexture is null && o.ProjectileModel is null)
                throw node.Error(id + ".Effect.MountedRocket", "A mounted rocket requires a projectile texture or model.");
            var smallArms = o.SmallArms;
            var projectile = o.ProjectileEffects;
            result.Add(id, new(o.Color, o.Size, o.ImpactColor, o.ImpactSize, o.DurationTicks, o.BeamWidth, o.ProjectileTexture,
                o.SmokeSize, o.SmokeTicks, rocket is null ? null :
                new(rocket.ChassisOffset, rocket.TailOffset, rocket.Height, rocket.LaunchPitch, rocket.FollowsBody), o.ProjectileModel, o.BubbleTrail,
                smallArms is null ? null : new(smallArms.FlashSize, smallArms.TracerLength, smallArms.TracerSpeed,
                    smallArms.LightEnergy, smallArms.FallbackMuzzleHeight),
                projectile is null ? null : new(projectile.FlashSize, projectile.FlashSeconds, projectile.MuzzleSmokeSize,
                    projectile.ImpactSmokeSize, projectile.ExhaustLength, projectile.LightEnergy)));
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
        public SmallArmsOptions? SmallArms { get; set; }
        public ProjectileEffectOptions? ProjectileEffects { get; set; }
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
    }
    private sealed class ProjectileEffectOptions
    {
        [Range(0.0, 8.0)] public double FlashSize { get; set; }
        [Range(0.02, 0.5)] public double FlashSeconds { get; set; } = 0.1;
        [Range(0.0, 8.0)] public double MuzzleSmokeSize { get; set; }
        [Range(0.0, 16.0)] public double ImpactSmokeSize { get; set; }
        [Range(0.0, 8.0)] public double ExhaustLength { get; set; }
        [Range(0.0, 4.0)] public double LightEnergy { get; set; }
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
