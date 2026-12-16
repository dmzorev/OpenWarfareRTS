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
    private readonly Dictionary<string, Profile> _profiles;
    internal IReadOnlyDictionary<string, WorldPosition> Rallies { get; }
    private readonly ContentFiles _files;
    private readonly string _aiConfig;
    private readonly string _configuredProfileId;
    internal CompiledMap Compiled { get; }
    public GameMap Map => Compiled.Map;
    public StartingSet? StartSet { get; }
    public string DefaultProfileId { get; }

    internal MatchInputs(CompiledMap compiled, StartingSet? startSet, ContentFiles files, string config,
        string configuredProfileId, Dictionary<string, Profile>? profiles = null, string? selectedProfileId = null,
        IReadOnlyDictionary<string, WorldPosition>? rallies = null)
    {
        Compiled = compiled;
        StartSet = startSet;
        _files = files;
        _aiConfig = config;
        _configuredProfileId = configuredProfileId;
        DefaultProfileId = selectedProfileId ?? configuredProfileId;
        _profiles = profiles ?? new(StringComparer.Ordinal);
        Rallies = rallies ?? new Dictionary<string, WorldPosition>(StringComparer.Ordinal);
    }

    public MatchInputs WithDefaultBotProfile() => WithBotProfile(_files.Read(_aiConfig), _configuredProfileId);

    /// <summary>Bind the profile to this map's unit indices. The latest selection is the default for bots without a profile ID.</summary>
    public MatchInputs WithBotProfile(ContentSource source, string profileId)
    {
        var definition = SkirmishAiCatalog.Load(source, Map.Catalog, profileId);
        // Hash only the resolved profile, independent of YAML formatting and other profiles in the file.
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(definition)));
        var profiles = new Dictionary<string, Profile>(_profiles, StringComparer.Ordinal)
        {
            [profileId] = new(definition, fingerprint)
        };
        return new(Compiled, StartSet, _files, _aiConfig, _configuredProfileId, profiles, profileId, Rallies);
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
        return new(Compiled, StartSet, _files, _aiConfig, _configuredProfileId, _profiles, DefaultProfileId, rallies);
    }

    internal bool TryProfile(string? id, [NotNullWhen(true)] out Profile? profile) =>
        _profiles.TryGetValue(id ?? DefaultProfileId, out profile);
}
