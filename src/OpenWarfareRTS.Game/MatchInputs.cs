using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using DeclarativeContent;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Game;

/// <summary>Local inputs. Only the explicit profile loading methods may read files.</summary>
public sealed class MatchInputs
{
    internal sealed record Profile(SkirmishAiProfile Definition, string Fingerprint);
    private readonly Dictionary<(string Id, string? Faction), Profile> _profiles;
    internal IReadOnlyDictionary<string, WorldPosition> Rallies { get; }
    private readonly ContentFiles _files;
    private readonly string _aiConfig;
    private readonly string _configuredProfileId;
    internal IReadOnlyDictionary<string, Faction> Factions { get; }
    internal CompiledMap Compiled { get; }
    public GameMap Map => Compiled.Map;
    public StartingSet? StartSet { get; }
    public string DefaultProfileId { get; }

    internal MatchInputs(CompiledMap compiled, StartingSet? startSet, ContentFiles files, string config, IReadOnlyDictionary<string, Faction> factions,
        string configuredProfileId, Dictionary<(string Id, string? Faction), Profile>? profiles = null, string? selectedProfileId = null,
        IReadOnlyDictionary<string, WorldPosition>? rallies = null)
    {
        Factions = factions;
        Compiled = compiled;
        StartSet = startSet;
        _files = files;
        _aiConfig = config;
        _configuredProfileId = configuredProfileId;
        DefaultProfileId = selectedProfileId ?? configuredProfileId;
        _profiles = profiles ?? new();
        Rallies = rallies ?? new Dictionary<string, WorldPosition>(StringComparer.Ordinal);
    }

    public string ProfileFor(string? factionId) => factionId != null && Factions.TryGetValue(factionId, out var faction)
        ? faction.ProfileFor(DefaultProfileId) : DefaultProfileId;

    public MatchInputs WithDefaultBotProfile() => WithBotProfile(_files.Read(_aiConfig), _configuredProfileId);

    /// <summary>Bind the profile to this map's unit indices. The latest selection is the default for bots without a profile ID.</summary>
    public MatchInputs WithBotProfile(ContentSource source, string profileId)
    {
        var profiles = new Dictionary<(string Id, string? Faction), Profile>(_profiles);
        Profile Compile(string id, Faction? faction)
        {
            var definition = SkirmishAiCatalog.Load(source, Map.Catalog, id, faction?.Products);
            return new(definition, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(definition))));
        }
        var standard = profiles[(profileId, null)] = Compile(profileId, null);
        foreach (var (id, faction) in Factions)
        {
            profiles[(profileId, id)] = faction.Products.Count == 0 ? standard : Compile(profileId, faction);
            string selected = faction.ProfileFor(profileId);
            if (selected != profileId) profiles[(selected, id)] = Compile(selected, faction);
        }
        return new(Compiled, StartSet, _files, _aiConfig, Factions, _configuredProfileId, profiles, profileId, Rallies);
    }

    /// <summary>Use authored rally points for a two-start land map. Every bot must then have its own start marker.</summary>
    public MatchInputs WithRally(string startId, WorldPosition point)
    {
        if (!Map.IsSkirmish || Map.Slots.Count != 2 || !Map.Slots.Contains(startId))
            throw new ArgumentException($"Expected a known start on a two-start skirmish map, got '{startId}'.", nameof(startId));
        var grid = Map.Grid;
        if (point.X < 0 || point.Y < 0 || point.X >= grid.Width * grid.CellSize || point.Y >= grid.Height * grid.CellSize)
            throw new ArgumentOutOfRangeException(nameof(point), $"Rally for '{startId}' is outside '{Map.Id}'.");
        var rallies = new Dictionary<string, WorldPosition>(Rallies, StringComparer.Ordinal)
        {
            [startId] = point with { Elevation = grid.SurfaceElevationAt(point) }
        };
        return new(Compiled, StartSet, _files, _aiConfig, Factions, _configuredProfileId, _profiles, DefaultProfileId, rallies);
    }

    internal bool TryProfile(string? id, string? faction, [NotNullWhen(true)] out Profile? profile) =>
        _profiles.TryGetValue((id ?? DefaultProfileId, faction), out profile);
}
