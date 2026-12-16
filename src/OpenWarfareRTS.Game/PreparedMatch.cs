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
    double PlaybackSpeed = 1, bool ProjectLaunchAim = false, int MaximumEventBacklog = 65536, long? EndTick = null);

/// <summary>Read-only access to the diagnostics of one running bot.</summary>
public sealed class BotStatus
{
    private readonly SkirmishAi _planner;
    public uint PlayerId { get; }
    public string Diagnostics => _planner.Diagnostics;
    internal BotStatus(uint playerId, SkirmishAi planner) => (PlayerId, _planner) = (playerId, planner);
}

public sealed class PreparedMatch
{
    private readonly Dictionary<uint, SkirmishAiProfile> _profiles = [];
    public MapMatch Placement { get; }
    private readonly Dictionary<uint, uint> _teams;
    public MatchRecipe Recipe { get; }

    internal PreparedMatch(MapMatch plan, MatchRecipe recipe, MatchInputs inputs)
    {
        Placement = plan;
        Recipe = recipe;
        _teams = recipe.Seats.Where(s => s.StartId != null).ToDictionary(s => s.PlayerId, s => s.Team);
        // Journal playback needs only the recorded commands. A live restart requires the exact planners.
        foreach (var seat in recipe.Seats)
            if (seat.Bot is { } bot && bot.PolicyVersion == SkirmishAi.PolicyVersion &&
                inputs.TryProfile(bot.ProfileId, out var profile) && profile.Fingerprint == bot.ProfileFingerprint)
                _profiles.Add(seat.PlayerId, profile.Definition);
    }

    public SimulationSession StartLocal(LocalRunOptions? options = null) => StartLocal(options, out _);

    public SimulationSession StartLocal(LocalRunOptions? options, out IReadOnlyList<BotStatus> bots)
    {
        options ??= new();
        var planners = new List<SkirmishAi>();
        var status = new List<BotStatus>();
        foreach (var seat in Recipe.Seats)
        {
            if (seat.Bot is not { } bot) continue;
            if (!_profiles.TryGetValue(seat.PlayerId, out var profile))
                throw new InvalidDataException($"Player {seat.PlayerId} requires the recorded AI profile '{bot.ProfileId}' and policy version {bot.PolicyVersion}.");
            var planner = bot.Start.Create(Placement.Map.Catalog, Placement.Map.Grid, profile, seat.PlayerId);
            planners.Add(planner);
            status.Add(new(seat.PlayerId, planner));
        }
        bots = status.AsReadOnly();
        // Recipe seats are ordered by issuer. Each planner numbers its own commands consecutively.
        WorldCommand[] Collect(SimulationWorld world) => planners.Count == 1
            ? planners[0].Plan(world) : planners.SelectMany(ai => ai.Plan(world)).ToArray();
        return new SimulationSession(() => CreateWorld(options.Workers), endTick: options.EndTick,
            realtime: options.Realtime, maximumEventBacklog: options.MaximumEventBacklog,
            playbackSpeed: options.PlaybackSpeed, startPaused: options.StartPaused,
            collectCommands: planners.Count == 0 ? null : Collect, projectLaunchAim: options.ProjectLaunchAim);
    }

    /// <summary>Create a fresh world at tick zero on its owner thread. The caller owns disposal.</summary>
    public SimulationWorld CreateWorld(int workers = 1, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var vision = Recipe.Vision;
        var mechanics = new GameplayMechanics
        {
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
