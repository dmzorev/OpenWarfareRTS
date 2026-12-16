using System;
using DeclarativeContent;
using Godot;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private GameDefinition _game = null!;
    private PreparedMatch? _localMatch;
    private MatchInputs? _botInputs;
    private Dictionary<string, (CompiledMap Projection, string Path)> _setupMaps = new();
    private Dictionary<string, StartingSet> _setupSets = new();
    private MatchSetupOptions? _configuredOptions;
    private string? _pendingLobbySettings;
    private MatchSetupScreen? _matchSetup;
    private MenuBattle? _menuBattle;
    private bool _startedFromSetup, _verifyMatchSetup;
    private bool _verifyAiMatch;
    private string? _aiProfileId;
    private SkirmishAiProfile? _opponentProfile;
    private BotStatus? _opponent;
    private bool HasOpponent => _opponent is not null || _opponentProfile is not null;

    private double _registryRetry;
    private void ListenForGameLists()
    {
        _registryRetry = 5;
        try
        {
            _lanRegistry = new(() => System.Threading.Volatile.Read(ref _advertisement)?.Invoke());
            if (_matchSetup is not null) _matchSetup.LocalRegistry = _lanRegistry;
        }
        catch (System.Net.Sockets.SocketException e) when (e.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse) { /* Another local instance serves this machine. */ }
        catch (System.Net.Sockets.SocketException e) { GD.PushWarning("LAN registry: " + e.Message); }
    }

    private void OpenMatchSetup(UnitCatalog catalog)
    {
        CompiledMap Map(string path) => SceneMapBundle.IsPath(path)
            ? LoadSceneProjection(path, catalog) : MapCompiler.Load(ReadMapSource(path), catalog);
        StartingSet Set(string path) => StartingSet.Load(ReadMapSource(path));
        var settings = _manifest.Settings.Match;
        var mapChoices = settings.Maps.Length == 0 ? [new MatchChoice { Path = settings.DefaultMap, Title = settings.DefaultMap }] : settings.Maps;
        var setChoices = settings.StartingSets.Length == 0 ? [new MatchChoice { Path = settings.DefaultStartSet, Title = settings.DefaultStartSet }] : settings.StartingSets;
        var availableMaps = new List<(MatchChoice Choice, CompiledMap Compiled)>();
        foreach (var choice in mapChoices)
        {
            try { availableMaps.Add((choice, Map(choice.Path))); }
            catch (Exception error) when ((SceneMapBundle.IsPath(choice.Path) || choice.Path.EndsWith(".ortmap.json", StringComparison.OrdinalIgnoreCase) ||
                choice.Path.EndsWith(".mapsource.json", StringComparison.OrdinalIgnoreCase)) &&
                error is IOException or InvalidDataException or ContentException or System.Text.Json.JsonException)
            {
                GD.PushWarning($"Карта {choice.Title} недоступна. {error.Message}");
            }
        }
        if (_networkVerifyMapPath is { } verificationPath)
        {
            var map = Map(verificationPath);
            availableMaps.RemoveAll(item => item.Compiled.Map.Id == map.Map.Id);
            availableMaps.Add((new MatchChoice { Path = verificationPath, Title = map.Map.Id }, map));
            _networkVerifyMapId = map.Map.Id;
        }
        if (availableMaps.Count == 0) throw new InvalidDataException("Нет доступных карт матча.");
        var maps = availableMaps.Select(item => (item.Choice.Title, item.Choice.Description, item.Compiled.Map)).ToArray();
        if (maps.Any(choice => !choice.Item3.IsSkirmish)) throw new ArgumentException("Экран настройки принимает только skirmish-карты.");
        var modes = setChoices.Select(choice => (choice.Title, Set(choice.Path))).ToArray();
        _setupMaps = availableMaps.ToDictionary(item => item.Compiled.Map.Id, item => (item.Compiled, item.Choice.Path));
        _setupSets = modes.ToDictionary(m => m.Item2.Id, m => m.Item2);
        try { _networkAdvertiser ??= new OpenWarfareRTS.Network.LanGames(() => System.Threading.Volatile.Read(ref _advertisement)?.Invoke()); }
        catch (System.Net.Sockets.SocketException error) { GD.PushWarning("LAN discovery: " + error.Message); }
        ListenForGameLists();
        _matchSetup = new() { LocalRegistry = _lanRegistry };
        AddChild(_matchSetup);
        _matchSetup.Build(TerminalTheme(), catalog.Locomotion!, maps, modes, AddSettingsControls, LocalAiUnavailable, _manifest.Settings.Simulation.TickRate,
            availableMaps.FindIndex(item => item.Choice.Path == settings.DefaultMap),
            Array.FindIndex(setChoices, choice => choice.Path == settings.DefaultStartSet), _manifest.Settings.Simulation.SpeedPerTick, _fogHoldTicks, catalog.Summary.Fingerprint);
        _matchSetup.Launch += BeginMatchFromSetup;
        _matchSetup.ReplayRequested += BeginReplay;
        _matchSetup.ConfigurationChanged += () => _pendingLobbySettings = _matchSetup.Options.Serialize();
        _matchSetup.CancelNetwork += () => { if (_session?.Network is not null || _session?.Replay is not null) MatchSetupFailed(new OperationCanceledException("Подключение отменено."), true); };
        if (_activeManifestPath == ContentRoot + "isometric/game.yaml" &&
            !_verifyMatchSetup && !_verifyNetwork && _verifyReplayPath is null && _openReplayPath is null)
        {
            try
            {
                _menuBattle = new(this, _manifest, new MenuBattleScenario(_manifest), TeamColor) { ShadowsEnabled = _showUnitShadows };
            }
            catch (Exception error) when (!_verifyMenu) { GD.PushWarning("Фоновый матч: " + error.Message); }
        }
        if (_verifyReplayPath is not null) { _ = VerifyReplayFlow(); }
        else if (_openReplayPath is not null) { _matchSetup.OpenReplayPage(); BeginReplay(_openReplayPath); }
        else if (_verifyMenu) { _ = VerifyMenuFlow(); }
        else if (_verifyNetwork) SelectNetworkVerificationMatch();
        else if (_verifyAiMatch) SelectAiVerificationMatch();
        else if (_verifySceneMapMenu) SelectSceneMapVerification();
        else if (_verifyMatchSetup) SelectVerificationMatch();
    }

    private void BeginMatchFromSetup()
    {
        if (_session is not null) return;
        try
        {
            _networkMode = _matchSetup!.NetworkMode;
            _configuredOptions = _matchSetup.Options;
            if (_networkMode != 0 && _setupMaps[_configuredOptions.Map].Projection.Map.Slots.Count < 2)
                throw new ArgumentException("Прямая игра требует хотя бы двух игровых сторон.");
            _networkAddress = _matchSetup.NetworkAddress; _networkPort = _matchSetup.NetworkPort;
            _networkPin = _matchSetup.NetworkPin; _networkDelay = _matchSetup.NetworkInputDelay;
            _networkPlayer = _matchSetup.NetworkPlayer; _networkAiPlayers = _matchSetup.NetworkAiPlayers; _networkCapacity = _matchSetup.NetworkCapacity;
            _fogViewer = _networkMode == 2 ? _networkPlayer : 1u;
            _matchFogMode = _matchSetup!.SelectedFog;
            if (_networkMode == 0)
            {
                _localMatch = PrepareLocal(_configuredOptions);
                _mapMatch = _localMatch.Placement;
            }
            else
            {
                _mapMatch = PrepareMap(_configuredOptions);
                _opponentProfile = SkirmishAiCatalog.Load(ReadMapSource(_manifest.Settings.Match.AiConfig),
                    _mapMatch.Map.Catalog, _aiProfileId ?? _manifest.Settings.Match.AiProfileFor(_setupMaps[_mapMatch.Map.Id].Path));
            }
            _count = _mapMatch.UnitCount;
            _matchSetup!.SetLaunching(true, "Подготовка поля боя…");
            StartSession();
        }
        catch (Exception error) when (error is ContentException or ArgumentException or InvalidDataException or IOException or System.Security.Cryptography.CryptographicException or OpenWarfareRTS.Network.MatchDirectoryException)
        {
            MatchSetupFailed(error, canRetry: true);
        }
    }

    private void UpdateMatchSetup()
    {
        if (_menuBattle is { } battle)
        {
            try
            {
                battle.Update(_matchSetup!.MainPageVisible && _session is null);
                _matchSetup.UseLiveBackground(battle.DisplayTick >= 0);
            }
            catch (Exception error) when (!_verifyMenu)
            {
                GD.PushWarning("Фоновый матч: " + error.Message);
                _matchSetup!.UseLiveBackground(false);
                StopMenuBattle();
            }
        }
        if (_session is null) return;
        if (_session.Completion.IsCompleted)
        {
            try { _session.Completion.GetAwaiter().GetResult(); }
            catch (Exception error)
            {
                MatchSetupFailed(error, canRetry: true);
                return;
            }
        }

        if (_session.Network is { } network)
        {
            if (network.IsHost && _pendingLobbySettings is { } pending)
            {
                try { network.ConfigureLobby(pending, MatchSetupOptions.Parse(pending).Seats.Select(s => s.Controller).ToArray()); _pendingLobbySettings = null; }
                catch (InvalidOperationException) { }
            }
            if (_publications.Count != 0) _matchSetup!.ShowDirectoryPublication(string.Join("\n", _publications.Select(p => p.Publication.Status).Distinct()));
            _matchSetup!.SetNetworkStatus(NetworkStatusText(network), network.Fingerprint);
            _matchSetup.UpdateNetworkLobby(network);
            if (_verifyNetwork && network.State.Match != Guid.Empty && network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Lobby)
            {
                VerifyDirectoryCapacities(network);
                if (network.Player != 0 && _networkReadyRevision != network.State.Revision) { network.Ready(network.State.Revision); _networkReadyRevision = network.State.Revision; }
                if (network.IsHost && network.State.Spectators == _networkVerifySpectators && network.State.Slots.All(p => p.Controller != OpenWarfareRTS.Network.SlotController.Human || p.Connected && p.Ready)) network.Start();
            }
        }
        using var frame = _session.Frames.AcquireLatest();
        if (frame is null) return;
        try
        {
            if (_session.Network is { } joined)
            {
                _configuredOptions = MatchSetupOptions.Parse(joined.LobbySettings);
                _mapMatch = PrepareMap(_configuredOptions); _matchFogMode = (OpenWarfareRTS.Core.Visibility.FogMode)_configuredOptions.Fog;
                _fogViewer = joined.Player; _networkPlayer = joined.Player;
            }
            _startedFromSetup = true;
            BuildBattleScene(_mapMatch?.Map.Catalog ?? _catalog!);
            StopMenuBattle();
            AddNetworkStatus(); AddReplayControls();
            _focusStartingBase = true;
            _matchSetup!.Hide();
            _matchSetup.QueueFree();
            _matchSetup = null;
            _session.SetPlayback(_playbackSpeed, _paused || _verifyMatchSetup);
        }
        catch (Exception error)
        {
            MatchSetupFailed(error, canRetry: false);
        }
    }

    private void StopMenuBattle()
    {
        _menuBattle?.Dispose();
        _menuBattle = null;
    }

    private MapMatch PrepareMap(MatchSetupOptions options)
    {
        if (!_setupMaps.TryGetValue(options.Map, out var map))
            throw new InvalidDataException($"Не установлена версия карты '{options.Map}' с отпечатком {options.MapFingerprint}.");
        if (!_setupSets.TryGetValue(options.Mode, out var set))
            throw new InvalidDataException($"Не установлена версия стартового набора '{options.Mode}' с отпечатком {options.StartingSetFingerprint}.");
        return options.Prepare(map.Projection.Map, set);
    }
    private SimulationWorld CreateConfiguredWorld(MapMatch map, MatchSetupOptions options)
    {
        return options.CreateWorld(map, _workers, _networkMode != 0 || options.Local || options.Seats.Any(s => s.Controller == OpenWarfareRTS.Network.SlotController.Ai));
    }

    private void MatchSetupFailed(Exception error, bool canRetry)
    {
        _session?.Dispose();
        ClosePublications();
        System.Threading.Volatile.Write(ref _advertisement, null);
        _session = null;
        _pendingLobbySettings = null;
        _networkMode = 0;
        _mapMatch = null;
        _opponentProfile = null;
        _opponent = null;
        _localMatch = null;
        bool verification = _verifyMatchSetup || _verifyNetwork || _verifyReplayPath is not null;
        if (verification || !canRetry) GD.PushError(error.ToString());
        if (verification) GetTree().Quit(1);
        else _matchSetup?.SetLaunching(!canRetry, "Матч не запущен. " + error.Message);
    }
}
