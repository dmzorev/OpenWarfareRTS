using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Game;

/// <summary>Single-use, single-threaded composition of a standard game.</summary>
public sealed class GameBuilder
{
    private readonly string _gameId;
    private bool _built;

    private GameBuilder(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        _gameId = gameId;
    }

    public static GameBuilder Standard(string gameId) => new(gameId);

    public GameDefinition Build(GameManifest manifest, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (_built) throw new InvalidOperationException("This game has already been built.");
        stop.ThrowIfCancellationRequested();
        var catalog = manifest.LoadUnits();
        stop.ThrowIfCancellationRequested();
        _built = true;
        return new(_gameId, manifest, catalog);
    }
}
