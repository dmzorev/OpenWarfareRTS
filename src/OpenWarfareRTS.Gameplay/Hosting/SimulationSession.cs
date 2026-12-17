namespace OpenWarfareRTS.Core;

/// <summary>Built-in RTS session with gameplay command helpers and its typed frame exchange.</summary>
public class SimulationSession : SimulationSession<SimulationWorld, WorldCommand, WorldEvent>
{
    public FrameExchange Frames { get; }

    public SimulationSession(Func<SimulationWorld> createWorld, IEnumerable<WorldCommand>? scriptedCommands = null,
        long? endTick = null, bool realtime = true, int maximumEventBacklog = 65536, double playbackSpeed = 1, bool startPaused = false,
        Func<SimulationWorld, WorldCommand[]>? collectCommands = null,
        Action<SimulationWorld, IReadOnlyList<WorldCommand>>? validateTurn = null, Action<SimulationWorld>? observeTick = null,
        bool projectLaunchAim = false, SessionRecording<WorldCommand>? playback = null,
        SessionBoundary<WorldCommand>? resume = null)
        : this(new FrameExchange(projectLaunchAim), createWorld, scriptedCommands, endTick, realtime, maximumEventBacklog, playbackSpeed, startPaused,
            collectCommands, validateTurn, observeTick, playback, resume) { }

    private SimulationSession(FrameExchange frames, Func<SimulationWorld> createWorld, IEnumerable<WorldCommand>? scriptedCommands,
        long? endTick, bool realtime, int maximumEventBacklog, double playbackSpeed, bool startPaused,
        Func<SimulationWorld, WorldCommand[]>? collectCommands, Action<SimulationWorld, IReadOnlyList<WorldCommand>>? validateTurn,
        Action<SimulationWorld>? observeTick, SessionRecording<WorldCommand>? playback, SessionBoundary<WorldCommand>? resume)
        : base(createWorld, scriptedCommands, endTick, realtime, maximumEventBacklog, playbackSpeed, startPaused,
            Publisher(frames, observeTick), collectCommands, validateTurn, playback, resume)
    {
        Frames = frames;
    }

    private static Func<SimulationWorld, bool> Publisher(FrameExchange frames, Action<SimulationWorld>? observe)
    {
        if (observe == null) return frames.TryPublish;
        // The last frame may have to be retried while every slot is leased.
        long observed = -1;
        return world =>
        {
            if (world.Tick != observed)
            {
                observe(world);
                observed = world.Tick;
            }
            return frames.TryPublish(world);
        };
    }

    public long Submit(CommandKind kind, WorldPosition position = default, EntityId entity = default, int unitType = 0,
        uint owner = 0, int animation = 0, int durationTicks = 1, AnimationTrack track = AnimationTrack.Weapon,
        uint states = 0, EntityId targetEntity = default, EntitySet? recipients = null, bool queued = false, string? action = null, string? queue = null, int amount = 1, bool repeat = false, bool enabled = false, long taskId = 0, int quarterTurns = 0)
        => base.Submit(new WorldCommand(0, 0, 0, kind, entity, position, unitType, owner, animation, durationTicks, track, states, targetEntity, recipients, queued, action, queue, amount, repeat, enabled, taskId) { QuarterTurns = quarterTurns });

    /// <summary>Issue a registered transition at a chosen location, or at the actor's current location.</summary>
    public long Transform(EntityId entity, string action, WorldPosition? position = null, int quarterTurns = 0) =>
        Submit(new WorldCommand(0, 0, 0, CommandKind.Transform, entity, position ?? default, Action: action)
            { TransformHere = !position.HasValue, QuarterTurns = quarterTurns });

    public long AttackContact(EntitySet recipients, uint viewer, long contactId, bool queued = false) =>
        Submit(ContactCommand(recipients, viewer, contactId, queued));

    public static WorldCommand ContactCommand(EntitySet recipients, uint viewer, long contactId, bool queued = false)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contactId);
        return new WorldCommand(0, 0, 0, CommandKind.AttackContact, recipients.Ids[0], Owner: viewer,
            Recipients: recipients, Queued: queued) { ContactId = contactId };
    }

    protected override void ValidateInput(WorldCommand command)
    {
        if (command.Kind == CommandKind.Custom && !command.IsValidCustomAction())
            throw new ArgumentException("Invalid custom action.", nameof(command));
        if (!Enum.IsDefined(command.Kind)) throw new ArgumentOutOfRangeException("kind");
    }

    public long Issue(UnitAction action) => Submit(ToCommand(action));

    public static WorldCommand StanceCommand(EntitySet recipients, UnitStance stance) =>
        StanceCommand(recipients, stance, CombatStances.Standard);

    public static WorldCommand StanceCommand(EntitySet recipients, UnitStance stance, CombatStances stances)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(stances);
        if (!stances.Contains(stance)) throw new ArgumentOutOfRangeException(nameof(stance));
        return new(0, 0, 0, CommandKind.SetStance, recipients.Ids[0], Recipients: recipients, Amount: (int)stance);
    }

    public static WorldCommand ToCommand(UnitAction action)
    {
        ArgumentNullException.ThrowIfNull(action.Recipients);
        CommandKind kind = action.Kind switch
        {
            UnitActionKind.Land => CommandKind.Land,
            UnitActionKind.ReturnToBase => CommandKind.ReturnToBase,
            UnitActionKind.ReloadDrone => CommandKind.ReloadDrone,
            UnitActionKind.LaunchDrones => CommandKind.LaunchDrones,
            UnitActionKind.RecallDrones => CommandKind.RecallDrones,
            UnitActionKind.Move => action.Recipients.Count == 1 ? CommandKind.Move : CommandKind.MoveSelected,
            UnitActionKind.Defend => CommandKind.Defend,
            UnitActionKind.Follow => CommandKind.Follow,
            UnitActionKind.Patrol => CommandKind.Patrol,
            UnitActionKind.ForceFire => CommandKind.ForceFire,
            UnitActionKind.AttackMove => CommandKind.AttackMove,
            UnitActionKind.Attack => CommandKind.AttackTarget,
            UnitActionKind.Repair => CommandKind.RepairTarget,
            UnitActionKind.Enter => CommandKind.Enter,
            UnitActionKind.Pickup => CommandKind.Pickup,
            UnitActionKind.Unload => CommandKind.Unload,
            UnitActionKind.UnloadAt => CommandKind.UnloadAt,
            UnitActionKind.Build => CommandKind.BuildSite,
            UnitActionKind.Capture => CommandKind.CaptureTarget,
            UnitActionKind.Custom => CommandKind.Custom,
            UnitActionKind.Ability => CommandKind.UseAbility,
            UnitActionKind.Stop => CommandKind.Stop,
            UnitActionKind.HoldPosition => CommandKind.HoldPosition,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        if (kind == CommandKind.UseAbility && string.IsNullOrWhiteSpace(action.Action)) throw new ArgumentException("An ability action requires its registered ID.", nameof(action));
        var command = new WorldCommand(0, 0, 0, kind, action.Recipients.Ids[0], action.Position, TargetEntity: action.Target, Recipients: action.Recipients, Queued: action.Queued, Action: action.Action);
        if (kind == CommandKind.Custom && !command.IsValidCustomAction())
            throw new ArgumentException("Invalid custom action.", nameof(action));
        return command;
    }
}
