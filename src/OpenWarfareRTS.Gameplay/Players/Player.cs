namespace OpenWarfareRTS.Core;

public sealed record PlayerDefinition(uint Id, string Name, long Credits = 0);
public readonly record struct PlayerPose(uint Id, string Name, long Credits, long EnergyProduced, long EnergyConsumed)
{
    // Derived query over immutable match rules. The player DTO contains only serializable resources.
    [System.Text.Json.Serialization.JsonIgnore]
    public ProductionAccess Production { get; init; }
    public long Energy => EnergyProduced - EnergyConsumed;
    public bool LowPower => Energy < 0;
}
public enum DestructionPolicy { Destroy, Invulnerable, Neutralize }
