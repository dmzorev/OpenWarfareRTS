using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Game;

/// <summary>Compiled rules shared by matches. Only Load methods access the host's content provider.</summary>
public sealed class GameDefinition
{
    // PlayerDefinition.Name participates in the economy hash. Keep the existing sandbox names by player ID.
    private static readonly string[] PlayerNames =
        ["Синий", "Красный", "Зелёный", "Золотой", "Бирюзовый", "Фиолетовый", "Оранжевый", "Розовый"];

    private readonly ContentFiles _files;
    private readonly GameSettings _settings;
    public string Id { get; }
    public UnitCatalog Catalog { get; }
    public string ContentFingerprint => Catalog.Summary.Fingerprint;

    internal GameDefinition(string id, GameManifest manifest, UnitCatalog catalog)
    {
        Id = id;
        Catalog = catalog;
        _files = manifest.Files;
        _settings = manifest.Settings;
    }

    public MatchInputs LoadDefaultMatch(CancellationToken stop = default) =>
        LoadMatch(_settings.Match.DefaultMap, stop: stop);

    public MatchInputs LoadMatch(string mapPath, string? startSetPath = null, CancellationToken stop = default) =>
        LoadMatch(mapPath, startSetPath, _files.Read, stop);

    /// <summary>Use the host's path policy for explicit files, bundle siblings and the default starting set.</summary>
    public MatchInputs LoadMatch(string mapPath, string? startSetPath, Func<string, ContentSource> read,
        CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var input = read(mapPath);
        var compiled = SceneMapBundle.IsPath(mapPath)
            ? SceneMapBundle.Read(input).LoadMap(mapPath, read, Catalog)
            : MapCompiler.Load(input, Catalog, cancellationToken: stop);
        stop.ThrowIfCancellationRequested();
        if (!compiled.Map.IsSkirmish && startSetPath is not null)
            throw new ArgumentException($"Map '{compiled.Map.Id}' has fixed placements and does not accept a starting set.");
        var set = compiled.Map.IsSkirmish ? StartingSet.Load(read(startSetPath ?? _settings.Match.DefaultStartSet)) : null;
        stop.ThrowIfCancellationRequested();
        return FromCompiled(compiled, set);
    }

    public MatchInputs FromCompiled(CompiledMap map, StartingSet? set = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.ContentFingerprint != ContentFingerprint)
            throw new ArgumentException("Map was compiled for a different base catalog.", nameof(map));
        if (map.Map.IsSkirmish != (set is not null))
            throw new ArgumentException(map.Map.IsSkirmish ? "Select a starting set." : "Fixed placements do not accept a starting set.", nameof(set));
        return new(map, set);
    }

    public MatchResult Prepare(MatchInputs inputs, MatchRequest request, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Seats);
        stop.ThrowIfCancellationRequested();
        int tickRate = request.TickRate ?? _settings.Simulation.TickRate;
        int speed = request.SpeedPerTick ?? _settings.Simulation.SpeedPerTick;
        if (tickRate is < 1 or > 1000) return MatchResult.Error("tick-rate.invalid", "TickRate", "Expected 1..1000 Hz.");
        if (speed is < 1 or > 1024) return MatchResult.Error("speed.invalid", "SpeedPerTick", "Expected 1..1024.");
        if (!Enum.IsDefined(request.Authority))
            return MatchResult.Error("authority.invalid", "Authority", "Invalid command authority.");

        var fog = request.Fog ?? FogMode.Visible;
        var vision = request.Vision ?? new VisionOptions();
        if (!Enum.IsDefined(fog) || !Enum.IsDefined(vision.RadarStyle) || vision.FogCellSize <= 0 ||
            vision.FogVisibilityHoldTicks is < 0 or > 250)
            return MatchResult.Error("vision.invalid", "Vision", "Invalid fog mode, radar style, cell size or hold duration.");
        if (fog == FogMode.Visible)
            vision = new(ColoredRadar: vision.ColoredRadar, RadarStyle: vision.RadarStyle);

        if (request.Seats.Count > PlayerNames.Length)
            return MatchResult.Error("seats.capacity", "Seats", $"At most {PlayerNames.Length} seats are supported.");
        var seats = new ResolvedSeat[request.Seats.Count];
        var players = new HashSet<uint>();
        var starts = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < seats.Length; i++)
        {
            var seat = request.Seats[i];
            if (seat is null || seat.PlayerId == 0 || seat.PlayerId > PlayerNames.Length || seat.Team > PlayerNames.Length)
                return MatchResult.Error("seat.invalid", $"Seats[{i}]", "Invalid player or team.");
            if (!players.Add(seat.PlayerId))
                return MatchResult.Error("seat.duplicate", $"Seats[{i}].PlayerId", $"Duplicate player {seat.PlayerId}.");
            if (seat.StartId is { } start)
            {
                if (!inputs.Map.Slots.Contains(start))
                    return MatchResult.Error("seat.start.unknown", $"Seats[{i}].StartId", $"Unknown start '{start}'.");
                if (!starts.Add(start))
                    return MatchResult.Error("seat.start.duplicate", $"Seats[{i}].StartId", $"Duplicate start '{start}'.");
            }
            seats[i] = new(seat.PlayerId, seat.StartId, seat.Team, seat.StartId is null ? null : PlayerNames[seat.PlayerId - 1]);
        }
        if (inputs.Map.IsSkirmish ? starts.Count == 0 : starts.Count != inputs.Map.Slots.Count)
            return MatchResult.Error("seat.start.missing", "Seats", inputs.Map.IsSkirmish
                ? "Assign at least one player." : "Assign all fixed slots.");
        Array.Sort(seats, (a, b) => a.PlayerId.CompareTo(b.PlayerId));
        return Bind(inputs, new(Id, inputs, request.Seed, tickRate, speed, request.Authority, fog, vision, seats), stop);
    }

    /// <summary>Recreate the recorded plan exactly. Never fill gaps from current defaults or reopen files.</summary>
    public MatchResult Bind(MatchInputs inputs, MatchRecipe recipe, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(recipe);
        stop.ThrowIfCancellationRequested();
        if (recipe.GameId != Id) return Mismatch("game", nameof(recipe.GameId), recipe.GameId, Id);
        if (recipe.ContentFingerprint != ContentFingerprint)
            return Mismatch("content", nameof(recipe.ContentFingerprint), recipe.ContentFingerprint, ContentFingerprint);
        if (inputs.Compiled.ContentFingerprint != ContentFingerprint)
            return Mismatch("content", nameof(recipe.ContentFingerprint), ContentFingerprint, inputs.Compiled.ContentFingerprint);
        if (recipe.MapId != inputs.Map.Id) return Mismatch("map", nameof(recipe.MapId), recipe.MapId, inputs.Map.Id);
        if (recipe.EffectiveContentFingerprint != inputs.Compiled.EffectiveContentFingerprint)
            return Mismatch("content.effective", nameof(recipe.EffectiveContentFingerprint), recipe.EffectiveContentFingerprint, inputs.Compiled.EffectiveContentFingerprint);
        if (recipe.GameplayFingerprint != inputs.Compiled.GameplayFingerprint)
            return Mismatch("map.gameplay", nameof(recipe.GameplayFingerprint), recipe.GameplayFingerprint, inputs.Compiled.GameplayFingerprint);
        if (recipe.StartSetId != inputs.StartSet?.Id)
            return Mismatch("set", nameof(recipe.StartSetId), recipe.StartSetId, inputs.StartSet?.Id);
        if (recipe.StartSetFingerprint != inputs.StartSet?.Fingerprint)
            return Mismatch("set.fingerprint", nameof(recipe.StartSetFingerprint), recipe.StartSetFingerprint, inputs.StartSet?.Fingerprint);

        var assignments = recipe.Seats.Where(s => s.StartId != null).ToDictionary(s => s.StartId!,
            s => new PlayerDefinition(s.PlayerId, s.WorldName!), StringComparer.Ordinal);
        try
        {
            var plan = inputs.Map.Prepare(assignments, inputs.StartSet, recipe.Seed);
            stop.ThrowIfCancellationRequested();
            return new(new PreparedMatch(plan, recipe));
        }
        catch (ContentException error) { return MatchResult.Error("placement.invalid", "Map", error.Message); }

        static MatchResult Mismatch(string code, string field, string? expected, string? actual) =>
            MatchResult.Error(code + ".mismatch", field, $"Expected '{expected}', found '{actual}'.");
    }
}
