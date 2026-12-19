using OpenWarfareRTS.Godot.Controls;
using System;
using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Network;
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
    private (MatchSetupOptions Options, string Expected)? _pendingLobbySettings;
    private MatchSetupScreen? _matchSetup;
    private MenuBattle? _menuBattle;
    private bool _startedFromSetup, _verifyMatchSetup;
    private bool _verifyAiMatch;
    private string? _aiProfileId;
    private bool _canHandOver;
    private BotStatus? _opponent;
    private CampaignRun? _campaign;
    private bool _changingMission;
    private bool HasOpponent => _campaign != null || _opponent is not null || _networkMode != 0;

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
                GD.PushWarning(Loc.Format("lobby.map-unavailable", choice.Title, error.Message));
            }
        }
        if (_networkVerifyMapPath is { } verificationPath)
        {
            var map = Map(verificationPath);
            availableMaps.RemoveAll(item => item.Compiled.Map.Id == map.Map.Id);
            availableMaps.Add((new MatchChoice { Path = verificationPath, Title = map.Map.Id }, map));
            _networkVerifyMapId = map.Map.Id;
        }
        if (availableMaps.Count == 0) throw new InvalidDataException(Loc.Text("lobby.no-maps-available"));
        if (availableMaps.Any(item => !item.Compiled.Map.IsSkirmish)) throw new ArgumentException(Loc.Text("lobby.this-setup-screen-only-accepts-skirmish"));
        var sets = setChoices.Select(choice => Set(choice.Path)).ToArray();
        _setupMaps = availableMaps.ToDictionary(item => item.Compiled.Map.Id, item => (item.Compiled, item.Choice.Path));
        _setupSets = sets.ToDictionary(set => set.Id);
        if (_networkSmokeOutput is null)
        {
            try { _networkAdvertiser ??= new OpenWarfareRTS.Network.LanGames(() => System.Threading.Volatile.Read(ref _advertisement)?.Invoke()); }
            catch (System.Net.Sockets.SocketException error) { GD.PushWarning("LAN discovery: " + error.Message); }
            ListenForGameLists();
        }
        else if (_networkDebugLanRun is not null && _networkVerifyRole == "host")
            _networkAdvertiser ??= new(StarSessionProfile.DebugLan, () => System.Threading.Volatile.Read(ref _advertisement)?.Invoke());
        // A language change only rebuilds menu controls. Keep the compiled maps and the live background.
        void RebuildMenu()
        {
            if (_matchSetup == null || !IsInsideTree()) return;
            RemoveChild(_matchSetup);
            _matchSetup.QueueFree();
            CreateMenu();
            _matchSetup.OpenSettings();
        }
        void CreateMenu()
        {
            var maps = availableMaps.Select(item => (Loc.Text(item.Choice.Title), Loc.Text(item.Choice.Description), item.Compiled.Map)).ToArray();
            var modes = setChoices.Select((choice, i) => (Loc.Text(choice.Title), sets[i])).ToArray();
            _matchSetup = new()
            {
                LocalRegistry = _lanRegistry, Lobby = _manifest.Settings.Lobby,
                IsolatedDirectory = _networkSmokeOutput is null ? null : _networkVerifyDirectoryUrl,
                DebugLanTitle = NetworkDebugLanTitle, DebugLanBind = _networkDebugLanBind,
                CampaignPaths = settings.Campaigns, LoadCampaign = path => Campaign.Load(_manifest.Files.Read(path)),
                LoadMissionMap = LoadMissionMap
            };
            AddChild(_matchSetup);
            _matchSetup.Build(TerminalTheme(), catalog.Locomotion!, maps, modes,
                controls => AddSettingsControls(controls, RebuildMenu), LocalAiUnavailable, _manifest.Settings.Simulation.TickRate,
                availableMaps.FindIndex(item => item.Choice.Path == settings.DefaultMap),
                Array.FindIndex(setChoices, choice => choice.Path == settings.DefaultStartSet), _manifest.Settings.Simulation.SpeedPerTick, _fogHoldTicks, catalog.Summary.Fingerprint);
            _matchSetup.Launch += BeginMatchFromSetup;
            _matchSetup.MissionRequested += BeginMission;
            _matchSetup.ReplayRequested += BeginReplay;
            _matchSetup.ConfigurationChanged += previous => _pendingLobbySettings = (_matchSetup.Options, previous);
            _matchSetup.CancelNetwork += () => { if (_session?.Network is not null || _session?.Replay is not null) MatchSetupFailed(new OperationCanceledException(Loc.Text("lobby.connection-canceled")), true); };
        }
        CreateMenu();
        if (_campaign is { } mission)
        {
            _campaign = null; // Only a successful map selection may enter the mission.
            _matchSetup!.OpenCampaign(mission, launch: true);
            return;
        }
        if (_afterMatch is { } next)
        {
            _afterMatch = null;
            if (next.Journal != null) _openReplayPath = next.Journal;
            else _matchSetup!.OpenRematch(next.Settings);
        }
        if (_activeManifestPath == ContentRoot + "isometric/game.yaml" &&
            !_verifyMatchSetup && !_verifyNetwork && _verifyReplayPath is null && _openReplayPath is null)
        {
            try
            {
                _menuBattle = new(this, _manifest, new MenuBattleScenario(_manifest), TeamColor) { ShadowsEnabled = _showUnitShadows };
            }
            catch (Exception error) when (!_verifyMenu) { GD.PushWarning(Loc.Text("lobby.background-match") + error.Message); }
        }
        if (_verifyReplayPath is not null) { _ = VerifyReplayFlow(); }
        else if (_openReplayPath is not null) { _matchSetup!.OpenReplayPage(); BeginReplay(_openReplayPath); }
        else if (_verifyMenu) { _ = VerifyMenuFlow(); }
        else if (_verifyNetwork) SelectNetworkVerificationMatch();
        else if (_verifyAiMatch) SelectAiVerificationMatch();
        else if (_verifySceneMapMenu) SelectSceneMapVerification();
        else if (_verifyMatchSetup) SelectVerificationMatch();
    }

    private GameMap? _previewSceneMap;

    private CompiledMap LoadMissionMap(string path)
    {
        // Scene projections retain their bundle until launch. Drop a discarded preview.
        if (_previewSceneMap != null) _sceneMaps.Remove(_previewSceneMap);
        _previewSceneMap = null;
        if (SceneMapBundle.IsPath(path))
        {
            var projection = LoadSceneProjection(path, _installedCatalog);
            _previewSceneMap = projection.Map;
            return projection;
        }
        var file = _manifest.Files.Read(path);
        if (!path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            return MapCompiler.Load(file, _installedCatalog);
        var source = MapSource.FromM1(file, _installedCatalog);
        if (_manifest.ReadTerrainArtwork() is { } art)
            source = TerrainDecoration.Apply(source, _installedCatalog, seed: 1,
                artwork: TerrainArtwork.Load(art, _installedCatalog.Locomotion!));
        return MapCompiler.Compile(source, _installedCatalog);
    }

    private void BeginMission(CampaignRun run, CompiledMap map)
    {
        if (_session != null) return;
        try
        {
            _campaign = run;
            _configuredOptions = null;
            _networkMode = 0;
            _fogViewer = 1;
            var builder = GameBuilder.Standard(_game.Id).AddModule(new CampaignScenario());
            _localMatch = run.Prepare(builder, _manifest, map);
            _matchFogMode = _localMatch.Recipe.Fog;
            _mapMatch = _localMatch.Placement;
            _count = _mapMatch.UnitCount;
            _matchSetup!.SetLaunching(true, Loc.Text("network.preparing-battlefield"));
            StartSession();
        }
        catch (Exception error) when (error is ContentException or ArgumentException or IOException or InvalidDataException
            or System.Text.Json.JsonException)
        {
            MatchSetupFailed(error, canRetry: true);
        }
    }

    private void BeginMatchFromSetup()
    {
        if (_session is not null) return;
        try
        {
            _networkMode = _matchSetup!.NetworkMode;
            _configuredOptions = _matchSetup.Options;
            if (_networkMode != 0 && _setupMaps[_configuredOptions.Map].Projection.Map.Slots.Count < 2)
                throw new ArgumentException(Loc.Text("network.direct-play-requires-at-least-two"));
            _networkAddress = _matchSetup.NetworkAddress; _networkPort = _matchSetup.NetworkPort;
            _networkPin = _matchSetup.NetworkPin;
            _networkPlayer = _matchSetup.NetworkPlayer; _networkCapacity = _matchSetup.NetworkCapacity;
            _fogViewer = _networkMode == 2 ? _networkPlayer : 1u;
            _matchFogMode = _matchSetup!.SelectedFog;
            if (_networkMode == 0)
            {
                _localMatch = PrepareLocal(_configuredOptions);
                _mapMatch = _localMatch.Placement;
            }
            else
            {
                _networkInputs.Clear();
                _networkDocument = PrepareLobby(_configuredOptions);
                _mapMatch = BindLobby(_networkDocument).Placement;
            }
            _count = _mapMatch.UnitCount;
            _matchSetup!.SetLaunching(true, Loc.Text("network.preparing-battlefield"));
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
                GD.PushWarning(Loc.Text("lobby.background-match") + error.Message);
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
                try
                {
                    var document = PrepareLobby(pending.Options);
                    network.ConfigureLobby(document.Write(), document.Recipe!.Seats.Select(MatchDocument.Controller).ToArray(), pending.Expected);
                    _pendingLobbySettings = null;
                }
                catch (InvalidOperationException) { } // An earlier change is still pending.
                catch (Exception e) when (e is ContentException or ArgumentException or IOException or InvalidDataException)
                {
                    _pendingLobbySettings = null;
                    _matchSetup!.ApplyOptions(network.LobbySettings);
                    GD.PushWarning(e.Message);
                }
            }
            if (_publications.Count != 0) _matchSetup!.ShowDirectoryPublication(string.Join("\n", _publications.Select(p => p.Publication.Status).Distinct()));
            _matchSetup!.SetNetworkStatus(NetworkStatusText(network), network.Fingerprint);
            _matchSetup.UpdateNetworkLobby(network);
            if (_verifyNetwork && network.State.Match != Guid.Empty && network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Lobby)
            {
                if (_networkSmokeOutput is not null && !_networkSmokeJoined)
                {
                    _networkSmokeJoined = true;
                    ReportNetworkSmoke(network.IsHost ? "lobby_created" : "joined", new { match = network.State.Match, player = network.Player });
                }
                VerifyDirectoryCapacities(network);
                if (_networkVerifyLan != null && _networkDebugLanRun is null &&
                    (!VerifyLobbyNames(network) || network.Player == 2 && !VerifyGuestChoices(network))) return;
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
                _networkDocument = MatchDocument.Read(joined.LobbySettings);
                _configuredOptions = _networkDocument.Options;
                _mapMatch = BindLobby(_networkDocument).Placement;
                _canHandOver = joined.IsHost && Standby(_configuredOptions) != null;
                _matchFogMode = (OpenWarfareRTS.Core.Visibility.FogMode)_configuredOptions.Fog;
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

    private void MatchSetupFailed(Exception error, bool canRetry)
    {
        _session?.Dispose();
        ClosePublications();
        System.Threading.Volatile.Write(ref _advertisement, null);
        _session = null;
        _pendingLobbySettings = null;
        _networkMode = 0;
        _mapMatch = null;
        _canHandOver = false;
        _networkDocument = null;
        _networkInputs.Clear();
        _opponent = null;
        _localMatch = null;
        _campaign = null;
        bool verification = _verifyCampaign || _verifyMatchSetup || _verifyNetwork || _verifyReplayPath is not null;
        if (verification || !canRetry) GD.PushError(error.ToString());
        if (verification) GetTree().Quit(1);
        else _matchSetup?.SetLaunching(!canRetry, Loc.Text("network.match-failed-to-start") + Loc.Text(error.Message));
    }
}
