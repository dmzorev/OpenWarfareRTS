using DeclarativeContent;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Game;

/// <summary>Single-use, single-threaded composition of a standard game.</summary>
public sealed class GameBuilder
{
    private readonly string _gameId;
    private readonly List<(string Id, int Version, IGameModule Module)> _modules = [];
    private bool _built;

    private GameBuilder(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        _gameId = gameId;
    }

    public static GameBuilder Standard(string gameId) => new(gameId);

    public GameBuilder AddModule(IGameModule module)
    {
        if (_built) throw new InvalidOperationException("This builder is closed.");
        ArgumentNullException.ThrowIfNull(module);
        string id = module.Id;
        int version = module.RulesVersion;
        if (!MatchRule.ValidId(id) || version <= 0 || _modules.Any(m => m.Id == id))
            throw new ArgumentException($"Invalid or duplicate module '{id}' (version {version}).", nameof(module));
        _modules.Add((id, version, module));
        return this;
    }

    public GameDefinition Build(GameManifest manifest, CancellationToken stop = default) =>
        BuildWithScripts(manifest, [], stop);

    internal GameDefinition BuildWithScripts(GameManifest manifest, IReadOnlyList<ContentSource> scripts,
        CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (_built) throw new InvalidOperationException("This game has already been built.");
        stop.ThrowIfCancellationRequested();
        _built = true;
        var extensions = new ExtensionBuilder();
        foreach (var (id, version, module) in _modules)
        {
            stop.ThrowIfCancellationRequested();
            var registration = new GameRegistration(extensions, id, version);
            try { module.Register(registration); }
            finally { registration.Close(); }
        }
        stop.ThrowIfCancellationRequested();
        var catalog = extensions.UnitTraits == null ? manifest.LoadUnits() : manifest.LoadUnitsWithTraits(extensions.UnitTraits);
        var resolved = extensions.Build(scripts.Count == 0 ? manifest.Mechanics : [.. manifest.Mechanics, .. scripts], catalog.Traits);
        stop.ThrowIfCancellationRequested();
        return new(_gameId, manifest, catalog, resolved);
    }
}
