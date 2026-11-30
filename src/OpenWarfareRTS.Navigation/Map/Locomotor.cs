using System.Collections.ObjectModel;

namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Speed uses 1024 as unity. Cost is an independent positive price per unit distance.</summary>
public readonly record struct TerrainRule(bool Traverse, bool CanStop, int Speed, int Cost)
{
    public static TerrainRule Ground => new(true, true, 1024, 1024);
    public static TerrainRule Blocked => new(false, false, 0, 0);
}

public sealed class Locomotor
{
    public static Locomotor Default { get; } = new("default", [TerrainRule.Ground]);
    public string Id { get; }
    public ReadOnlyCollection<TerrainRule> Rules { get; }
    public int MinimumCost { get; }
    public BodyShape Body { get; }
    public int MaximumSlope { get; }
    public int MaximumStep { get; }
    public int MaximumDepth { get; }
    public PathfindingStrategy Pathfinding { get; }
    internal string NavigationKey => $"{Id}:{(int)Body.Kind}:{Body.HalfWidth}:{Body.HalfHeight}:{Pathfinding}";
    public Locomotor(string id, IEnumerable<TerrainRule> rules, BodyShape? body = null, int maximumSlope = int.MaxValue, int maximumStep = int.MaxValue, int maximumDepth = int.MaxValue, PathfindingStrategy pathfinding = PathfindingStrategy.Default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var values = rules.ToArray();
        if (values.Length is < 1 or > 256) throw new ArgumentException("A locomotor needs 1..256 terrain rules.", nameof(rules));
        foreach (var value in values)
            if (value.Traverse ? value.Speed is < 1 or > 1024 || value.Cost is < 1 or > 65536 :
                value.CanStop || value.Speed != 0 || value.Cost != 0)
                throw new ArgumentException("Traversable terrain needs speed 1..1024 and cost 1..65536; blocked terrain has no stop/speed/cost.", nameof(rules));
        if (!values.Any(r => r.Traverse)) throw new ArgumentException("A locomotor needs traversable ground.", nameof(rules));
        MinimumCost = values.Where(r => r.Traverse).Min(r => r.Cost);
        if (maximumSlope < 0 || maximumStep < 0 || maximumDepth < 0) throw new ArgumentOutOfRangeException(nameof(maximumSlope));
        Body = body ?? BodyShape.Default; MaximumSlope = maximumSlope; MaximumStep = maximumStep; MaximumDepth = maximumDepth; Pathfinding = pathfinding;
        Id = id; Rules = Array.AsReadOnly(values);
    }
    public Locomotor WithBody(BodyShape body) => body == Body ? this : new(Id, Rules, body, MaximumSlope, MaximumStep, MaximumDepth, Pathfinding);
    internal TerrainRule At(NavigationGrid grid, int cell, bool upper = false) =>
        At(grid, cell, grid.TerrainAt(cell, upper));

    internal TerrainRule At(NavigationGrid grid, WorldPosition point)
    {
        int cell = grid.CellAt(point);
        return grid.HasSplitTerrain ? At(grid, cell, grid.TerrainAt(point)) : At(grid, cell);
    }

    public TerrainRule RuleAt(NavigationGrid grid, WorldPosition point) => At(grid, point);

    public TerrainRule RuleAt(NavigationGrid grid, int cell, bool upper) => At(grid, cell, upper);

    private TerrainRule At(NavigationGrid grid, int cell, byte terrain)
    {
        var sample = grid.SurfaceAt(cell); var rule = Rules[terrain];
        if (sample.Slope > MaximumSlope || sample.Depth > MaximumDepth) return TerrainRule.Blocked;
        return !grid.CanStop(cell) && rule.CanStop ? rule with { CanStop = false } : rule;
    }
    public void WriteState(BinaryWriter writer)
    {
        writer.Write(Id); Body.WriteState(writer); writer.Write(MaximumSlope); writer.Write(MaximumStep); writer.Write(MaximumDepth); writer.Write(Rules.Count);
        foreach (var rule in Rules)
        { writer.Write(rule.Traverse); writer.Write(rule.CanStop); writer.Write(rule.Speed); writer.Write(rule.Cost); }
    }
}
