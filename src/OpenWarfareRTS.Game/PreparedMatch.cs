using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Game;

public sealed record MatchDiagnostic(string Code, string Field, string Message, string? UnitId = null);

public sealed class MatchResult
{
    public PreparedMatch? Value { get; }
    public IReadOnlyList<MatchDiagnostic> Diagnostics { get; }

    internal MatchResult(PreparedMatch match) => (Value, Diagnostics) = (match, []);
    private MatchResult(MatchDiagnostic error) => Diagnostics = [error];
    internal static MatchResult Error(string code, string field, string message, string? unitId = null) =>
        new(new MatchDiagnostic(code, field, message, unitId));

    public PreparedMatch Require() => Value ?? throw new InvalidDataException(
        $"{Diagnostics[0].Code} ({Diagnostics[0].Field}): {Diagnostics[0].Message}");
}

public sealed record LocalRunOptions(int Workers = 1, bool StartPaused = false, bool Realtime = true,
    double PlaybackSpeed = 1, bool ProjectLaunchAim = false, int MaximumEventBacklog = 65536, long? EndTick = null,
    Action<SimulationWorld>? ObserveTick = null);

/// <summary>Read-only access to the diagnostics of one running bot.</summary>
public sealed class BotStatus
{
    private readonly ISkirmishPlanner _planner;
    public uint PlayerId { get; }
    public string Diagnostics => _planner.Diagnostics;
    internal BotStatus(uint playerId, ISkirmishPlanner planner) => (PlayerId, _planner) = (playerId, planner);
}

public sealed class PreparedMatch
{
    private sealed class CheckedPlanner(uint player, ISkirmishPlanner inner) : ISavableSkirmishPlanner
    {
        public string Diagnostics => inner.Diagnostics;
        private ISavableSkirmishPlanner Savable => inner as ISavableSkirmishPlanner ??
            throw new NotSupportedException($"Planner for player {player} does not implement ISavableSkirmishPlanner.");
        public int StateVersion => Savable.StateVersion;
        public void WriteState(BinaryWriter writer, SimulationWorld world) => Savable.WriteState(writer, world);
        public void ReadState(BinaryReader reader, SimulationWorld world) => Savable.ReadState(reader, world);

        public WorldCommand[] Plan(SimulationWorld world)
        {
            var commands = inner.Plan(world) ?? throw new InvalidOperationException("Bot returned a null command batch.");
            for (int i = 0; i < commands.Length; i++)
            {
                ref readonly var command = ref commands[i];
                if (command.Issuer != player || command.Tick != world.Tick + 1 || command.Sequence != i + 1)
                    throw new InvalidOperationException($"Invalid command stamp from bot {player} at tick {world.Tick}.");
            }
            return commands;
        }
    }

    private readonly Dictionary<uint, SkirmishAiProfile> _profiles = [];
    public MapMatch Placement { get; }
    private readonly Dictionary<uint, uint> _teams;
    public MatchRecipe Recipe { get; }
    public BuildingVariants Buildings { get; }
    public MatchPresentation Presentation => _extensions.Presentation;
    public UnitActionMenu Actions { get; }

    private readonly GameExtensions _extensions;

    private readonly VictorySetup? _victory;

    internal PreparedMatch(MapMatch plan, MatchRecipe recipe, MatchInputs inputs, GameExtensions extensions, VictorySetup? victory)
    {
        _victory = victory;
        _extensions = extensions;
        Placement = plan;
        Actions = extensions.Behaviors.Commands.ForMap(plan.Map.Catalog);
        Recipe = recipe;
        Buildings = plan.Products;
        _teams = recipe.Seats.Where(s => s.StartId != null).ToDictionary(s => s.PlayerId, s => s.Team);
        // Journal playback needs only the recorded commands. A live restart requires the exact planners.
        if (!recipe.Rules.Where(r => !r.IsElimination).SequenceEqual(extensions.Rules)) return;
        foreach (var seat in recipe.Seats)
            if (seat.Bot is { } bot && bot.PolicyVersion == SkirmishAi.PolicyVersion &&
                inputs.TryProfile(bot.ProfileId, seat.Faction?.Id, out var profile) && profile.Fingerprint == bot.ProfileFingerprint)
                _profiles.Add(seat.PlayerId, profile.Definition);
    }

    /// <summary>Create an independent planner on the world owner, including after a handover.</summary>
    public ISkirmishPlanner CreateBot(uint player, long initialTick = 0)
    {
        if (!_profiles.TryGetValue(player, out var profile))
            throw new InvalidDataException($"Player {player} requires the recorded AI profile and policy version.");
        var bot = Recipe.Seats.Single(s => s.PlayerId == player).Bot!;
        var planner = _extensions.CreateBot(new(Placement.Map, profile, bot.Start, player, initialTick))
            ?? throw new InvalidOperationException($"Bot factory returned null for player {player}.");
        return Recipe.Rules.Any(r => r.IsBot) ? new CheckedPlanner(player, planner) : planner;
    }

    public LocalMatchSession StartLocal(LocalRunOptions? options = null) => StartLocal(options, out _);

    public LocalMatchSession StartLocal(LocalRunOptions? options, out IReadOnlyList<BotStatus> bots) =>
        StartLocalCore(options ?? new(), null, out bots);

    /// <summary>Always creates a separate session. Await Ready before replacing a live match.</summary>
    public LocalMatchSession ResumeLocal(LocalMatchSave save, LocalRunOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (save.Recipe.Digest != Recipe.Digest) throw new InvalidDataException("Saved match recipe differs.");
        return StartLocalCore(options ?? new(), save, out _);
    }

    private LocalMatchSession StartLocalCore(LocalRunOptions options, LocalMatchSave? save, out IReadOnlyList<BotStatus> bots)
    {
        var planners = new List<(uint Player, ISkirmishPlanner Bot)>();
        var status = new List<BotStatus>();
        foreach (var seat in Recipe.Seats)
        {
            if (seat.Bot is null) continue;
            var planner = CreateBot(seat.PlayerId, save?.Tick ?? 0);
            planners.Add((seat.PlayerId, planner));
            status.Add(new(seat.PlayerId, planner));
        }
        bots = status.AsReadOnly();
        // Recipe seats are ordered by issuer. Each planner numbers its own commands consecutively.
        WorldCommand[] Collect(SimulationWorld world) => planners.Count == 1
            ? Plan(planners[0], world) : planners.SelectMany(ai => Plan(ai, world)).ToArray();
        static WorldCommand[] Plan((uint Player, ISkirmishPlanner Bot) ai, SimulationWorld world) =>
            world.Match?.IsActive(ai.Player) == false ? [] : ai.Bot.Plan(world);
        return new LocalMatchSession(this, options, planners, bots, planners.Count == 0 ? null : Collect, save);
    }

    /// <summary>Run a new world synchronously with a fixed input log. No planner is started.
    /// The horizon is an upper bound. An outcome ends the run immediately.
    /// The observer runs on tick zero and after each completed tick. The validator sees the next turn before Step.</summary>
    public SimulationReport RunHeadless(long ticks, IEnumerable<WorldCommand>? commands = null, int workers = 1,
        Action<SimulationWorld>? observeTick = null, Action<SimulationWorld, IReadOnlyList<WorldCommand>>? validateTurn = null,
        CancellationToken stop = default)
    {
        if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
        stop.ThrowIfCancellationRequested();
        var ordered = commands?.OrderBy(c => c.Tick).ToArray() ?? [];
        if (ordered.Length != 0 && (ordered[0].Tick < 1 || ordered[^1].Tick > ticks))
            throw new ArgumentException("Command outside the requested tick range.", nameof(commands));
        using var world = CreateWorld(workers, stop);
        observeTick?.Invoke(world);
        int cursor = 0;
        while (world.Tick < ticks && !world.IsFinished)
        {
            stop.ThrowIfCancellationRequested();
            int start = cursor;
            while (cursor < ordered.Length && ordered[cursor].Tick == world.Tick + 1) cursor++;
            validateTurn?.Invoke(world, new ArraySegment<WorldCommand>(ordered, start, cursor - start));
            world.Step(ordered.AsSpan(start, cursor - start), stop);
            observeTick?.Invoke(world);
        }
        return world.Report();
    }

    /// <summary>Create a fresh world at tick zero on its owner thread. The caller owns disposal.</summary>
    public SimulationWorld CreateWorld(int workers = 1, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var vision = Recipe.Vision;
        var mechanics = new GameplayMechanics
        {
            UnitCommands = Actions.Commands,
            Events = _extensions.Behaviors.Events,
            UnitTraits = _extensions.Behaviors.Compile(Placement, _extensions.Declarations),
            Transformations = _extensions.Behaviors.Transformations,
            EndOfTick = _extensions.Declarations.ForWorld(Placement),
            Victory = _victory,
            Buildings = Buildings,
            ProductionRate = _extensions.Production,
            FogMode = Recipe.Fog,
            FogCellSize = Recipe.Fog == FogMode.Visible ? null : vision.FogCellSize,
            FogVisibilityHoldTicks = vision.FogVisibilityHoldTicks,
            TerrainOccludesVision = vision.TerrainOccludesVision,
            TerrainOccludesFog = vision.TerrainOccludesFog,
            DownhillVision = vision.DownhillVision,
            ColoredRadar = vision.ColoredRadar,
            RadarStyle = vision.RadarStyle
        };
        var world = Placement.CreateWorld(mechanics, speedPerTick: Recipe.SpeedPerTick, workers: workers,
            restrictPlayerCommands: Recipe.Authority == CommandAuthority.Players, tickRate: Recipe.TickRate);
        try
        {
            world.SetInitialTeams(_teams);
            stop.ThrowIfCancellationRequested();
            return world;
        }
        catch
        {
            world.Dispose();
            throw;
        }
    }
}
