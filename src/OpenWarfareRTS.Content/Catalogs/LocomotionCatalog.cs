using System.Collections.ObjectModel;
using DeclarativeContent;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Content;

public sealed class LocomotionCatalog
{
    public ReadOnlyCollection<string> Terrains { get; }
    public ReadOnlyCollection<int> FlightObstacleHeights { get; }
    public ReadOnlyDictionary<string, Locomotor> Profiles { get; }
    private LocomotionCatalog(string[] terrains, int[] flightObstacleHeights, Dictionary<string, Locomotor> profiles)
    { Terrains = Array.AsReadOnly(terrains); FlightObstacleHeights = Array.AsReadOnly(flightObstacleHeights); Profiles = new(profiles); }
    public byte TerrainIndex(string name)
    {
        int index = Terrains.IndexOf(name);
        return index < 0 ? throw new ArgumentException("Unknown terrain: " + name) : checked((byte)index);
    }
    public static LocomotionCatalog Load(IEnumerable<ContentSource> sources)
    {
        var definitions = DefinitionSet.Load(sources);
        var registry = new TraitRegistry<string>()
            .Register<TerrainOptions>("Terrain", (_, _, options) => options)
            .Register<LocomotorOptions>("Locomotor", (_, _, options) => options);
        registry.ValidateTemplates(definitions);
        var terrains = new List<(string Id, TerrainOptions Options)>();
        var profiles = new Dictionary<string, LocomotorOptions>(StringComparer.Ordinal);
        foreach (var (id, node) in definitions.Concrete)
        {
            var traits = registry.Compile(id, node).Create(id);
            var terrain = traits.All<TerrainOptions>().SingleOrDefault();
            var profile = traits.All<LocomotorOptions>().SingleOrDefault();
            if ((terrain is null) == (profile is null)) throw node.Error(id, "Declare exactly one Terrain or Locomotor.");
            if (terrain is not null)
            {
                if (terrain.FlightObstacleHeight is < 0 or > 16384)
                    throw node.Error(id + ".Terrain.FlightObstacleHeight", "Expected a height in [0, 16384] world units.");
                terrains.Add((id, terrain));
            }
            else profiles.Add(id, profile!);
        }
        if (terrains.Count is < 1 or > 256 || terrains.Count(t => t.Options.Default) != 1)
            throw new ArgumentException("Declare 1..256 terrains and exactly one Default terrain.", nameof(sources));
        var ordered = terrains.OrderByDescending(t => t.Options.Default).ThenBy(t => t.Id, StringComparer.Ordinal).ToArray();
        var names = ordered.Select(t => t.Id).ToArray();
        var result = new Dictionary<string, Locomotor>(StringComparer.Ordinal);
        foreach (var (id, profile) in profiles.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var node = definitions.Concrete.Single(p => p.Key == id).Value;
            foreach (var name in profile.Terrain.Keys)
                if (!names.Contains(name))
                    throw node.Error(id + ".Locomotor.Terrain." + name, "Unknown terrain: " + name);
            try
            {
                result.Add(id, new(id, names.Select(name =>
                {
                    if (!profile.Terrain.TryGetValue(name, out var rule)) return TerrainRule.Ground;
                    if (rule.Speed == 0) return TerrainRule.Blocked;
                    return new TerrainRule(rule.Traverse, rule.CanStop ?? rule.Traverse,
                        rule.Speed ?? (rule.Traverse ? 1024 : 0), rule.Cost ?? (rule.Traverse ? 1024 : 0));
                }), maximumDepth: profile.MaximumDepth, pathfinding: profile.Pathfinding, drive: profile.Drive?.Compile()));
            }
            catch (ArgumentException error) { throw node.Error(id + ".Locomotor", error.Message); }
        }
        if (result.Count == 0) throw new ArgumentException("Declare at least one Locomotor.", nameof(sources));
        return new(names, ordered.Select(t => t.Options.FlightObstacleHeight).ToArray(), result);
    }
    private sealed class TerrainOptions
    {
        public bool Default { get; set; }
        public int FlightObstacleHeight { get; set; }
    }
    private sealed class LocomotorOptions
    {
        public Dictionary<string, RuleOptions> Terrain { get; set; } = new();
        public int MaximumDepth { get; set; } = int.MaxValue;
        public PathfindingStrategy Pathfinding { get; set; } = PathfindingStrategy.Default;
        public DriveOptions? Drive { get; set; }
    }
    private sealed class RuleOptions
    {
        public bool Traverse { get; set; } = true;
        public bool? CanStop { get; set; }
        public int? Speed { get; set; }
        public int? Cost { get; set; }
    }
}

internal sealed class DriveOptions
{
    public int? ForwardSpeed { get; set; }
    public int? ReverseSpeed { get; set; }
    public int? Acceleration { get; set; }
    public int? Braking { get; set; }
    public int? TurnRate { get; set; }
    public int? MinTurnRadius { get; set; }
    public int? ReverseApproachDistance { get; set; }
    public int? PivotTurnRate { get; set; }
    public int? StartTurnRadius { get; set; }
    public bool? ArcOnCourseChange { get; set; }

    public DriveSettings Compile(DriveSettings defaults = default) => new(
        ForwardSpeed ?? defaults.ForwardSpeed,
        ReverseSpeed ?? defaults.ReverseSpeed,
        Acceleration ?? defaults.Acceleration,
        Braking ?? defaults.Braking,
        TurnRate ?? defaults.TurnRate,
        MinTurnRadius ?? defaults.MinTurnRadius,
        ReverseApproachDistance ?? defaults.ReverseApproachDistance,
        PivotTurnRate ?? defaults.PivotTurnRate,
        StartTurnRadius ?? defaults.StartTurnRadius,
        ArcOnCourseChange ?? defaults.ArcOnCourseChange);
}
