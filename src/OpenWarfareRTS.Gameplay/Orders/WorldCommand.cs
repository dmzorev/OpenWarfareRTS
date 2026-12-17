using System.Text.Json.Serialization;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Core.Orders;

public enum CommandKind { Move, MoveAll, Scatter, Spawn, Destroy, BlockCell, UnblockCell, MoveGroup, PlayAnimation, SetVisualStates, Aim, ClearAim, ToggleVisualState, AttackMove, AttackTarget, Stop, HoldPosition, MoveSelected, RepairTarget, Remove, UseAbility, SetAutoCast, EnqueueTask, CancelTasks, PlaceProduced, SetRally, CaptureTarget, Enter, Unload, UnloadAt, PlanConstruction, BuildSite, CancelConstruction, GrantCondition, RevokeCondition, StartUpgrade, CancelUpgrade, Transform, Land, ReturnToBase, AttackContact, Pickup, ReloadDrone, Defend, Follow, SetStance, Patrol, ForceFire, LaunchDrones, RecallDrones, Custom, Surrender }

public readonly record struct WorldCommand(long Tick, uint Issuer, long Sequence, CommandKind Kind,
    EntityId Entity = default, WorldPosition Position = default, int UnitType = 0, uint Owner = 0,
    int Animation = 0, int DurationTicks = 1, AnimationTrack Track = AnimationTrack.Weapon, uint States = 0, EntityId TargetEntity = default,
    EntitySet? Recipients = null, bool Queued = false, string? Action = null, string? Queue = null, int Amount = 1, bool Repeat = false, bool Enabled = false, long TaskId = 0) : ISessionCommand<WorldCommand>
{
    /// <summary>Condition to grant. A duration of zero makes the grant indefinite.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public GameplayConditions Condition { get; init; }
    /// <summary>Token of the grant to revoke on this entity.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ConditionGrantId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int QuarterTurns { get; init; }

    /// <summary>Use the actor's current location instead of Position when transforming.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TransformHere { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ContactId { get; init; }

    internal static bool ValidActionId(string? id) => id is { Length: > 0 and <= 96 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    /// <summary>One canonical payload shared by local sessions, journals and both sides of the wire.</summary>
    public bool IsValidCustomAction() => Kind == CommandKind.Custom && ValidActionId(Action) &&
        Entity != default && (Recipients == null || Recipients.Ids[0] == Entity) &&
        (TargetEntity == default || Position == default) &&
        this == new WorldCommand(Tick, Issuer, Sequence, Kind, Entity, Position,
            TargetEntity: TargetEntity, Recipients: Recipients, Queued: Queued, Action: Action);

    /// <summary>The issuing seat is stamped by the session. No target, owner override or payload.</summary>
    public static WorldCommand Surrender() => new(0, 0, 0, CommandKind.Surrender);

    public bool IsValidSurrender() => Issuer is > 0 and <= 8 && this == Surrender().WithStamp(Tick, Issuer, Sequence);

    public bool HasValidContactTarget() => ContactId == 0 ? Kind != CommandKind.AttackContact :
        ContactId > 0 && TargetEntity == default && Kind is CommandKind.AttackContact or CommandKind.AttackTarget or
            CommandKind.CaptureTarget or CommandKind.UseAbility or CommandKind.RepairTarget or CommandKind.Enter;

    public WorldCommand WithStamp(long tick, uint issuer, long sequence) => this with { Tick = tick, Issuer = issuer, Sequence = sequence };
}

public enum WorldEventKind { Spawned, Destroyed, MissingEntity, NoRoute, CellOccupied, CellBlocked, InvalidPresentation, AnimationPlayed, DestinationAdjusted, InvalidOrder, QueueFull, WeaponFired, Damaged, Repaired, ProjectileImpact, ProjectileExpired, TerrainStranded, Removed, ActionUnavailable, TaskAdded, TaskCancelled, ProductionReady, Produced, ProductionBlocked, RallyChanged, OwnerChanged, EnteredTransport, Unloaded, TransportFull, UnloadBlocked, ConstructionStarted, ConstructionCompleted, ConstructionCancelled, ConditionGranted, ConditionRevoked, CommandDenied, ActorTransformed, TransformationCompleted, TransformationCancelled, BridgeCollapsed, BridgeRestored, TransitEntered, TransitExited, TransitClosed, TransitRestored, ProjectileIntercepted, Custom, PlayerEliminated, MatchEnded }
public readonly record struct DestructionMotion(WorldPosition Previous, FacingDirection Facing, bool Airborne,
    byte? SupportTerrain = null, bool UnderBridge = false, float Submergence = 0, int? DropToElevation = null)
{
    public DestructionHit? Hit { get; init; }
    public FacingDirection WeaponFacing { get; init; }
    public uint VisualStates { get; init; }
}
public readonly record struct WorldEvent(long Tick, WorldEventKind Kind, EntityId Entity,
    WorldPosition Position = default, int UnitType = -1, int Animation = -1, int DurationTicks = 0, AnimationTrack Track = AnimationTrack.Weapon,
    int Amount = 0, EntityId TargetEntity = default, int Mount = 0, WorldPosition SourcePosition = default, long ProjectileId = 0, uint Owner = 0, uint PreviousOwner = 0)
{
    [JsonIgnore]
    public OpenWarfareRTS.Core.Visibility.FogEventVisibility? Visibility { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MatchOutcome? Outcome { get; init; }
    [JsonIgnore] internal EventData? Data { get; init; }
    [JsonIgnore] public string? CustomId => Data?.Id;
    public bool TryGet<T>(SimulationEvent<T> channel, out T value) where T : unmanaged
    {
        if (Kind == WorldEventKind.Custom && Data is EventData<T> data && data.Id == channel.Id)
        {
            value = data.Value;
            return true;
        }
        value = default;
        return false;
    }

    public WorldEvent? ForViewer(uint viewer)
    {
        if (Data?.Audience == OutputAudience.Owner && (viewer == 0 || Owner != viewer)) return null;
        return Visibility is null ? this : Visibility.ForViewer(this, viewer);
    }

    /// <summary>Sprite projection of the emitter and the actual target at the time of the event.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public HoverEndpoints Hover { get; init; }
    [JsonIgnore] public ProjectileDeparture Departure { get; init; }
    [JsonIgnore] public ImpactContact? Impact { get; init; }
    [JsonIgnore] public DestructionMotion? Destruction { get; init; }
    [JsonIgnore] public int Outlet { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public GameplayConditions Condition { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ConditionGrantId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int QuarterTurns { get; init; }
}

