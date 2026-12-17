using OpenWarfareRTS.Core.Capture;
using System.Text.Json.Serialization;

namespace OpenWarfareRTS.Core.Presentation;

public enum AnimationTrack { Body, Weapon }
public readonly record struct AnimationPlayback(int Animation, long StartTick, int DurationTicks)
{
    public static AnimationPlayback None => new(-1, 0, 0);
    public bool IsActive(long tick) => Animation >= 0 && tick >= StartTick && (DurationTicks == 0 || tick - StartTick < DurationTicks);
}
public readonly record struct EntityPresentation(uint Owner, FacingDirection PreviousBodyFacing, FacingDirection BodyFacing,
    FacingDirection PreviousWeaponFacing, FacingDirection WeaponFacing, AnimationPlayback Body, AnimationPlayback Weapon, uint States);
public readonly record struct EmitterVisual(int JamRange, int StealthRange, long DeployStartTick, int DeployTicks, bool Moving, bool HasStealthRotor);
public readonly record struct CargoDescent(long StartTick, int Ticks, WorldPosition Destination, WorldPosition? Origin = null);
public readonly record struct SubmergencePose(float PreviousDepth, float Depth, bool Diving);
public readonly record struct OrderGuide(UnitActionKind Kind, long StartedTick, WorldPosition Position,
    EntityId Target = default, int Ability = -1, long ContactId = 0, long Cohort = 0);

public readonly record struct EntityPose(EntityId Id, int UnitType, WorldPosition Previous, WorldPosition Current,
    EntityPresentation Presentation = default, OrderSnapshot Order = default, int Health = 0, int WeaponOffset = 0, int WeaponCount = 0, bool TerrainStranded = false, bool HasRally = false, WorldPosition Rally = default, EntityId Carrier = default, ConstructionProgress Construction = default, bool AutoBuild = false, SupplyPose Supply = default, UpgradePose Upgrade = default, CaptureTargetProgress Capture = default)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Experience { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ulong ReadyActions { get; init; }
    [JsonIgnore]
    public OrderGuide? Guide { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public EntityId RallyTarget { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public UnitStance Stance { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int QuarterTurns { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Cloaked { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SubmergencePose Submergence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnderBridge { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TransitPose Transit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TransitEndpointPose TransitEndpoint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public EmitterVisual Emitter { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TransformationPose Transformation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AmmoSnapshot Ammo { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public FlightSnapshot Flight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExternalCargo { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CargoDescent CargoDrop { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public EntityId DroneController { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EscortArmed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EscortReturning { get; init; }
}
