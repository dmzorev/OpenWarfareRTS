using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Game;

public sealed record MatchDiagnostic(string Code, string Field, string Message);

public sealed class MatchResult
{
    public PreparedMatch? Value { get; }
    public IReadOnlyList<MatchDiagnostic> Diagnostics { get; }

    internal MatchResult(PreparedMatch match) => (Value, Diagnostics) = (match, []);
    private MatchResult(MatchDiagnostic error) => Diagnostics = [error];
    internal static MatchResult Error(string code, string field, string message) => new(new MatchDiagnostic(code, field, message));

    public PreparedMatch Require() => Value ?? throw new InvalidDataException(
        $"{Diagnostics[0].Code} ({Diagnostics[0].Field}): {Diagnostics[0].Message}");
}

public sealed class PreparedMatch
{
    private readonly MapMatch _plan;
    private readonly Dictionary<uint, uint> _teams;
    public MatchRecipe Recipe { get; }

    internal PreparedMatch(MapMatch plan, MatchRecipe recipe)
    {
        _plan = plan;
        Recipe = recipe;
        _teams = recipe.Seats.Where(s => s.StartId != null).ToDictionary(s => s.PlayerId, s => s.Team);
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
        var world = _plan.CreateWorld(mechanics, speedPerTick: Recipe.SpeedPerTick, workers: workers,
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
