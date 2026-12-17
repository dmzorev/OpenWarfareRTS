namespace OpenWarfareRTS.Core;

public enum AbilityKind { Weapon, Capture, Build, Harvest, Recon, Submerge, ActiveSonar, Deploy, ChangeAltitude }
public sealed record AbilityDefinition(string Id, string Mount, bool GroundTarget = false, bool AutoCast = false,
    AbilityKind Kind = AbilityKind.Weapon, int Range = 1024, int DurationTicks = 0, int CooldownTicks = 0,
    byte? SubmergeTerrain = null, string? DeployUnit = null, int Cost = 0, string? AmmoPool = null, int AmmoCost = 1)
{
    public bool OrbitalCruise { get; init; }
    public int? LowerAltitude { get; init; }
}
