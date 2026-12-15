using System.Collections.ObjectModel;

namespace OpenWarfareRTS.Core.Navigation;

/// <summary>Speed uses 1024 as unity. Cost is an independent positive price per unit distance.</summary>
public readonly record struct TerrainRule(bool Traverse, bool CanStop, int Speed, int Cost)
{
    public static TerrainRule Ground => new(true, true, 1024, 1024);
    public static TerrainRule Blocked => new(false, false, 0, 0);
}

/// <summary>Planar drive in world units per tick and 1024 heading units per revolution.</summary>
public readonly record struct DriveSettings(int ForwardSpeed, int ReverseSpeed, int Acceleration, int Braking,
    int TurnRate, int MinTurnRadius, int ReverseApproachDistance, int PivotTurnRate = 0, int StartTurnRadius = 0,
    bool ArcOnCourseChange = false);

public sealed class Locomotor
{
    public static Locomotor Default { get; } = new("default", [TerrainRule.Ground]);
    public string Id { get; }
    public ReadOnlyCollection<TerrainRule> Rules { get; }
    public int MinimumCost { get; }
    public BodyShape Body { get; }
    public int MaximumDepth { get; }
    public PathfindingStrategy Pathfinding { get; }
    public DriveSettings? Drive { get; }
    internal bool CenterRouteSamples => Drive is { PivotTurnRate: > 0 } &&
        Body.HalfWidth is >= RouteGeometry.ExactStep / 2 and < RouteGeometry.ExactStep &&
        Body.HalfHeight is >= RouteGeometry.ExactStep / 2 and < RouteGeometry.ExactStep;
    internal string NavigationKey => $"{Id}:{(int)Body.Kind}:{Body.HalfWidth}:{Body.HalfHeight}:{Pathfinding}:{CenterRouteSamples}";
    public Locomotor(string id, IEnumerable<TerrainRule> rules, BodyShape? body = null, int maximumDepth = int.MaxValue,
        PathfindingStrategy pathfinding = PathfindingStrategy.Default, DriveSettings? drive = null)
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
        if (maximumDepth < 0) throw new ArgumentOutOfRangeException(nameof(maximumDepth));
        if (drive is { } d && (pathfinding == PathfindingStrategy.AirDirect || d.ForwardSpeed is < 1 or > 1024 ||
            d.ReverseSpeed < 0 || d.ReverseSpeed > d.ForwardSpeed || d.Acceleration is < 1 or > 1024 || d.Braking is < 1 or > 1024 ||
            d.TurnRate is < 1 or > 256 || d.PivotTurnRate is < 0 or > 256 || d.MinTurnRadius < 1 || d.ReverseApproachDistance < 0 ||
            (d.ReverseSpeed == 0) != (d.ReverseApproachDistance == 0)))
            throw new ArgumentException("Drive needs a ground pathfinder, forward speed, acceleration and braking in 1..1024, " +
                "turn rate in 1..256, pivot turn rate in 0..256, a positive turn radius, and a reverse speed and approach distance that are both positive or both zero.", nameof(drive));
        if (drive is { } turn && (turn.StartTurnRadius is < 0 or > 4096 ||
            turn.StartTurnRadius > 0 && (turn.PivotTurnRate == 0 || turn.StartTurnRadius < turn.MinTurnRadius)))
            throw new ArgumentException("StartTurnRadius must be zero or between MinTurnRadius and 4096 with pivot enabled.", nameof(drive));
        Body = body ?? BodyShape.Default; MaximumDepth = maximumDepth; Pathfinding = pathfinding;
        Id = id; Rules = Array.AsReadOnly(values); Drive = drive;
    }
    public Locomotor WithBody(BodyShape body) => body == Body ? this : new(Id, Rules, body, MaximumDepth, Pathfinding, Drive);
    public Locomotor WithDrive(DriveSettings drive) => drive == Drive ? this : new(Id, Rules, Body, MaximumDepth, Pathfinding, drive);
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
        if (grid.IsCliff(cell) || sample.Depth > MaximumDepth) return TerrainRule.Blocked;
        return !grid.CanStop(cell) && rule.CanStop ? rule with { CanStop = false } : rule;
    }
    public void WriteState(BinaryWriter writer)
    {
        // Keep the retired slope/step fields at their old default in the fingerprint.
        writer.Write(Id); Body.WriteState(writer); writer.Write(int.MaxValue); writer.Write(int.MaxValue); writer.Write(MaximumDepth); writer.Write(Rules.Count);
        foreach (var rule in Rules)
        { writer.Write(rule.Traverse); writer.Write(rule.CanStop); writer.Write(rule.Speed); writer.Write(rule.Cost); }
        if (Drive is { } drive)
        {
            writer.Write("Drive"); writer.Write(drive.ForwardSpeed); writer.Write(drive.ReverseSpeed);
            writer.Write(drive.Acceleration); writer.Write(drive.Braking); writer.Write(drive.TurnRate);
            writer.Write(drive.MinTurnRadius); writer.Write(drive.ReverseApproachDistance);
            if (drive.ArcOnCourseChange) writer.Write("ArcOnCourseChange");
            if (drive.StartTurnRadius != 0) { writer.Write("StartTurnRadius"); writer.Write(drive.StartTurnRadius); }
            if (drive.PivotTurnRate != 0) { writer.Write("PivotTurnRate"); writer.Write(drive.PivotTurnRate); }
        }
    }
}
