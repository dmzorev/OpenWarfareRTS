using System;
using System.Diagnostics;
using System.Text.Json;
using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Godot.Audio;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox : Node3D
{
    internal const string PlaytestReadyLine = "OPENRTS_PLAYTEST_READY";
    private bool _managedPlaytest, _playtestReady;
    private Task<int>? _playtestStop;
    private SandboxSession? _session;
    private bool _networkEnded;
    private bool _fogScenario;
    private bool _sensorScenario;
    private bool _jammingScenario;
    private bool _sensorVisibility;
    private bool _verifySensors;
    private int _fogHoldTicks;
    private OpenWarfareRTS.Core.Visibility.FogMode _matchFogMode = OpenWarfareRTS.Core.Visibility.FogMode.Visible;
    private FogDisplayStyle _fogStyle = FogDisplayStyle.Soft;
    private bool PlayerFog => _underpassScenario || _fogScenario || _mapMatch is not null &&
        (_sensorVisibility || _matchFogMode != OpenWarfareRTS.Core.Visibility.FogMode.Visible);
    private uint _fogViewer = 1;
    private FogWorldView? _fogView;
    private UnitCatalog? _catalog;
    private MapMatch? _mapMatch;
    private WorldView? _view;
    private SpriteWorldView? _sprites;
    private CombatEffectsView? _combatEffects;
    private CombatAudio? _combatAudio;
    private bool _showcase, _assetShowcase, _verifyPresentation, _naval;
    private bool _verifyActions, _productionScenario;
    private readonly SelectionState _selection = new();
    private EntityId _selected { get => _selection.Primary; set => _selection.Change(value.Value == 0 ? [] : [value], SelectionChange.Replace); }
    private EntityPose[] _displayPoses = [];
    private int _displayCount;
    private MultiMeshInstance3D? _selectionRing;
    private string? _capturePath;
    private Camera3D? _camera;
    private Vector3 _initialCameraRotation;
    private Label? _label;
    private int _count = 10000, _ticks = DiagnosticScenario.DefaultTicks;
    private bool _verifySimulation, _verifyDrones, _pacedVerification, _verificationDone;
    private bool _verifyControls, _verifyRtsControls;
    private bool _buildings, _verifyBuildings, _skirmish, _verifySkirmish;
    private bool _navigation, _navigationL2, _reverseJobs, _leftGoal;
    private int _workers = 4;
    private ObstacleView? _obstacles;
    private NavigationGrid? _displayGrid;
    private string _notice = "";
    private float _baseCameraSize, _mapWidth, _mapDepth;
    private double _playbackSpeed = 1;
    private bool _paused;

    public override void _Ready()
    {
        if (TryStartDebugLanApi(OS.GetCmdlineUserArgs())) return;
        bool verify = Array.Exists(OS.GetCmdlineUserArgs(), a => a == "--verify");
        bool verifyDrive = OS.GetCmdlineUserArgs().Contains("--verify-drive");
        _managedPlaytest = OS.GetCmdlineUserArgs().Contains("--managed-playtest");
        bool checkBundles = false;
        try
        {
            using var languageSettings = new ConfigFile();
            Loc.Initialize(languageSettings, TerminalSettingsPath);
            string? mapPath = null, startSetPath = null, modPath = null;
            bool bridgeSectionsSpecified = false;
            LocalMapPlaytest? localPlaytest = null;
            foreach (string arg in OS.GetCmdlineUserArgs())
            {
                if (arg == "--jamming") { _jammingScenario = _fogScenario = _buildings = _showcase = true; continue; }
                if (arg is "--verify" or "--verify-drive") continue;
                if (arg == "--ramps") { _ramps = _showcase = true; continue; }
                if (arg == "--verify-ramps") { _verifyRamps = _paused = true; continue; }
                if (arg is "--bridge-underpass" or "--verify-bridge-underpass")
                {
                    _underpassScenario = _bridges = _showcase = true;
                    if (arg == "--verify-bridge-underpass") _verifyUnderpass = _paused = true;
                    continue;
                }
                if (arg is "--bridges" or "--verify-bridges")
                {
                    _bridges = _showcase = true;
                    if (arg == "--verify-bridges") _verifyBridges = _paused = true;
                    continue;
                }
                if (arg.StartsWith("--bridge-sections=", StringComparison.Ordinal) &&
                    int.TryParse(arg["--bridge-sections=".Length..], out int sections) && sections is >= 2 and <= 6)
                { _bridgeSections = sections; bridgeSectionsSpecified = true; continue; }
                if (arg.StartsWith("--lan-test=", StringComparison.Ordinal)) { _networkVerifyLan = arg[11..]; continue; }
                if (arg.StartsWith("--directory-test=", StringComparison.Ordinal)) { _networkVerifyDirectoryUrl = arg[17..]; continue; }
                if (arg.StartsWith("--debug-network-smoke=", StringComparison.Ordinal)) { _networkSmokeOutput = arg["--debug-network-smoke=".Length..]; continue; }
                if (arg.StartsWith("--debug-lan-run=", StringComparison.Ordinal)) { _networkDebugLanRun = arg["--debug-lan-run=".Length..]; continue; }
                if (arg.StartsWith("--debug-lan-bind=", StringComparison.Ordinal)) { _networkDebugLanBind = arg["--debug-lan-bind=".Length..]; continue; }
                if (arg.StartsWith("--verify-network=", StringComparison.Ordinal)) { _verifyNetwork = true; _networkVerifyRole = arg[17..]; continue; }
                if (arg.StartsWith("--network-port=", StringComparison.Ordinal)) { _networkVerifyPort = int.Parse(arg[15..]); continue; }
                if (arg.StartsWith("--network-map=", StringComparison.Ordinal)) { _networkVerifyMapPath = arg[14..]; continue; }
                if (arg.StartsWith("--network-pin-file=", StringComparison.Ordinal)) { _networkVerifyPinFile = arg[19..]; continue; }
                if (arg.StartsWith("--verify-replay=", StringComparison.Ordinal)) { _verifyReplayPath = arg[16..]; continue; }
                if (arg.StartsWith("--replay=", StringComparison.Ordinal)) { _openReplayPath = arg[9..]; continue; }
                if (arg.StartsWith("--replay-map=", StringComparison.Ordinal)) { _replayMapPath = arg[13..]; continue; }
                if (arg.StartsWith("--replay-start-set=", StringComparison.Ordinal)) { _replaySetPath = arg[19..]; continue; }
                if (arg == "--record-playtest") { _recordPlaytest = true; continue; }
                if (arg == "--managed-playtest") continue;
                if (arg == "--verify-campaign") { _verifyCampaign = true; continue; }
                if (arg == "--verify-menu") { _verifyMenu = true; continue; }
                if (arg.StartsWith("--menu-captures=", StringComparison.Ordinal)) { _menuCaptures = arg[16..]; continue; }
                if (arg == "--network-net3") { _networkVerifyNet3 = true; continue; }
                if (arg == "--network-reconnect") { _networkVerifyReconnect = true; continue; }
                if (arg.StartsWith("--network-spectators=", StringComparison.Ordinal)) { _networkVerifySpectators = int.Parse(arg["--network-spectators=".Length..]); if (_networkVerifySpectators is < 0 or > 1) throw new ArgumentException("Verification supports at most one spectator."); continue; }
                if (arg.StartsWith("--network-ui-delay-ms=", StringComparison.Ordinal)) { _networkVerifyUiDelay = int.Parse(arg["--network-ui-delay-ms=".Length..]); if (_networkVerifyUiDelay is < 0 or > 10000) throw new ArgumentException("Invalid verification UI delay."); continue; }
                if (arg.StartsWith("--mod=", StringComparison.Ordinal) && arg.Length > 6) { modPath = arg[6..]; continue; }
                if (arg.StartsWith("--fog-hold=", StringComparison.Ordinal) && int.TryParse(arg[11..], out int hold) && hold is >= 0 and <= 250) { _fogHoldTicks = hold; continue; }
                if (arg == "--verify-fog-match") { _verifyFogMatch = _verifyMatchSetup = true; continue; }
                if (arg == "--verify-fog") { _verifyFog = _fogScenario = _showcase = _verifySimulation = true; _ticks = 160; continue; }
                if (arg == "--fog") { _fogScenario = _showcase = true; continue; }
                if (arg is "--sensors" or "--verify-sensors")
                {
                    _sensorScenario = _fogScenario = _showcase = true;
                    _fogStyle = FogDisplayStyle.Compare;
                    if (arg == "--verify-sensors") { _verifySensors = _verifySimulation = true; _ticks = 12; }
                    continue;
                }
                if (arg == "--naval") { _naval = true; mapPath = NavalScenario.MapPath; continue; }
                if (arg == "--aviation") { mapPath = AviationScenario.Map; continue; }
                if (arg == "--drones") { mapPath = MapScenario.DroneMap; continue; }
                if (arg == "--interception") { mapPath = InterceptionScenario.Map; continue; }
                if (arg == "--verify-drones") { _verifyDrones = _verifySimulation = true; mapPath = MapScenario.DroneMap; continue; }
                if (arg == "--verify-drone-switch") { _verifyDroneSwitch = _paused = true; mapPath = MapScenario.DroneMap; continue; }
                if (arg == "--verify-utility-drones")
                {
                    _verifyUtilityDrones = _paused = true;
                    modPath = "content/labs/utility-drones-game.yaml";
                    mapPath = "labs/maps/utility-drones.yaml";
                    continue;
                }
                if (arg == "--verify-aviation") { _verifyAviation = _verifySimulation = true; mapPath = AviationScenario.Map; _ticks = AviationScenario.Ticks; continue; }
                if (arg == "--verify-actions") { _verifyActions = _buildings = _showcase = _paused = true; continue; }
                if (arg == "--verify-production") { _productionScenario = _buildings = _showcase = _verifySimulation = true; _ticks = 160; continue; }
                if (arg.StartsWith("--map=", StringComparison.Ordinal) && arg.Length > 6) { mapPath = arg[6..]; continue; }
                if (arg.StartsWith("--local-playtest=", StringComparison.Ordinal))
                {
                    localPlaytest = LocalMapPlaytest.Read(arg["--local-playtest=".Length..]);
                    continue;
                }
                if (arg.StartsWith("--start-set=", StringComparison.Ordinal) && arg.Length > 12) { startSetPath = arg[12..]; continue; }
                if (arg == "--skirmish") { _skirmish = _buildings = _showcase = true; continue; }
                if (arg == "--check-scene-maps") { checkBundles = true; continue; }
                if (arg == "--verify-initial-properties") { _verifyInitialProperties = _verifySceneMapMenu = _verifyMatchSetup = true; continue; }
                if (arg == "--verify-scene-map-menu") { _verifySceneMapMenu = _verifyMatchSetup = true; continue; }
                if (arg == "--verify-match-setup") { _verifyMatchSetup = true; continue; }
                if (arg == "--verify-ai-match") { _verifyAiMatch = _verifyMatchSetup = true; continue; }
                if (arg.StartsWith("--ai-profile=", StringComparison.Ordinal) && arg.Length > 13) { _aiProfileId = arg[13..]; continue; }
                if (arg == "--verify-skirmish") { _verifySkirmish = _skirmish = _buildings = _showcase = true; _paused = true; continue; }
                if (arg == "--buildings") { _buildings = _showcase = true; continue; }
                if (arg == "--verify-buildings") { _verifyBuildings = _buildings = _showcase = true; _verifySimulation = true; _ticks = BuildingScenario.VerificationTicks; continue; }
                if (arg == "--showcase") { _showcase = true; continue; }
                if (arg == "--verify-presentation") { _verifyPresentation = _showcase = true; continue; }
                if (arg.StartsWith("--capture=", StringComparison.Ordinal)) { _capturePath = arg[10..]; continue; }
                if (arg == "--verify-simulation") { _verifySimulation = true; continue; }
                if (arg == "--verify-rts-controls") { _verifyRtsControls = _verifyControls = _showcase = true; _paused = true; continue; }
                if (arg == "--verify-controls") { _verifyControls = true; _paused = true; continue; }
                if (arg == "--realtime") { _pacedVerification = true; continue; }
                if (arg == "--navigation") { _navigation = true; continue; }
                if (arg == "--navigation-l2") { _navigationL2 = true; continue; }
                if (arg == "--reverse-jobs") { _reverseJobs = true; continue; }
                if (arg.StartsWith("--count=", StringComparison.Ordinal) && int.TryParse(arg[8..], out int value) && value is >= 1 and <= 1000000) { _count = value; continue; }
                if (arg.StartsWith("--ticks=", StringComparison.Ordinal) && int.TryParse(arg[8..], out value) && value is >= 1 and <= 1000000) { _ticks = value; continue; }
                if (arg.StartsWith("--fps=", StringComparison.Ordinal) && int.TryParse(arg[6..], out value) && value is >= 1 and <= 240) { Engine.MaxFps = value; continue; }
                if (arg.StartsWith("--workers=", StringComparison.Ordinal) && int.TryParse(arg[10..], out value) && value is >= 1 and <= 64) { _workers = value; continue; }
                throw new ArgumentException("Параметры: --naval, --drones, --bridge-underpass, --verify-bridge-underpass, --bridges, --verify-bridges, --bridge-sections=2..6, --ramps, --verify-ramps, --mod=id|path, --sensors, --fog, --fog-hold=0..250, --skirmish, --verify-match-setup, --verify-ai-match, --ai-profile=id, --map=path, --start-set=path, --buildings, --verify-buildings, --verify-actions, --verify-production, --showcase, --verify-presentation, --capture=path, --verify, --verify-simulation, --verify-controls, --realtime, --navigation, --navigation-l2, --workers=1..64, --reverse-jobs, --count=1..1000000 (лимит диагностического стенда), --ticks=1..1000000, --fps=1..240.");
            }
            if (_navigationL2 && !_navigation) throw new ArgumentException("--navigation-l2 требует --navigation.");
            if (_verifyRamps && mapPath is null) _ramps = _showcase = true;
            bool replayRequested = _openReplayPath is not null || _verifyReplayPath is not null;
            if (replayRequested && (mapPath is not null || _skirmish || _verifySimulation) ||
                !replayRequested && (_replayMapPath is not null || _replaySetPath is not null))
                throw new ArgumentException("Выберите повтор и при необходимости укажите --replay-map и --replay-start-set.");
            if ((_recordPlaytest || _managedPlaytest) && localPlaytest is null)
                throw new ArgumentException("Запуск playtest требует проверенных параметров из редактора.");
            if (_managedPlaytest) _playtestStop = Task.Run(() =>
            {
                using var input = Console.OpenStandardInput();
                return input.ReadByte();
            });
            if (_networkVerifyMapPath is not null && !_verifyNetwork)
                throw new ArgumentException("--network-map is a network verification option.");
            ValidateNetworkSmoke();
            if (localPlaytest is not null && (mapPath is null || startSetPath is not null || _skirmish || mapPath == AviationScenario.Map))
                throw new ArgumentException("Local playtest requires its compiled map and uses its validated starting set.");
            bool droneSensorLab = mapPath == MapScenario.DroneMap && _sensorScenario && !_verifySensors;
            if (mapPath is not null && (_showcase && !droneSensorLab || _navigation || _verifyControls || verify))
                throw new ArgumentException("--map выбирает отдельный сценарий.");
            if (_ramps && (_buildings || _skirmish || _navigation || _fogScenario || _verifySimulation || _verifyControls || verify))
                throw new ArgumentException("--ramps выбирает отдельный полигон.");
            if (_bridges && (mapPath is not null || startSetPath is not null || replayRequested || _ramps || _buildings ||
                _navigation || _fogScenario || _verifySimulation || _verifyControls || verify))
                throw new ArgumentException("--bridges выбирает отдельный полигон.");
            if (bridgeSectionsSpecified && (!_bridges || _underpassScenario))
                throw new ArgumentException("--bridge-sections используется с --bridges или --verify-bridges.");
            if (_underpassScenario && _verifyBridges) throw new ArgumentException("Выберите одну проверку мостов.");
            if (mapPath is not null) _buildings = _showcase = true;
            bool defaultSkirmish = !_navigation && !_verifySimulation && !_verifyControls && !verify && !verifyDrive && !_showcase &&
                !Array.Exists(OS.GetCmdlineUserArgs(), a => a.StartsWith("--count=", StringComparison.Ordinal));
            bool showSetup = defaultSkirmish && startSetPath is null;
            if (_aiProfileId is not null && !showSetup)
                throw new ArgumentException("--ai-profile требует запуск через экран настройки.");
            if (_verifyMatchSetup && !showSetup)
                throw new ArgumentException("--verify-match-setup требует запуск через экран настройки.");
            if (defaultSkirmish) _skirmish = _buildings = _showcase = true;
            if (_showcase && _navigation) throw new ArgumentException("Полигон и диагностическая навигация — отдельные режимы.");
            if (_showcase && _count != ShowcaseScenario.UnitCount && Array.Exists(OS.GetCmdlineUserArgs(), a => a.StartsWith("--count=", StringComparison.Ordinal)))
                throw new ArgumentException("Полигон содержит 10 юнитов; для нагрузок используйте --navigation --count=... .");
            if (startSetPath is not null && (mapPath is null && !_skirmish || _verifySkirmish))
                throw new ArgumentException("--start-set доступен при запуске skirmish.");
            if (_verifyBuildings) { _verifySimulation = true; _ticks = BuildingScenario.VerificationTicks; }
            if (_verifyPresentation) { _verifySimulation = true; _ticks = 12; }
            if ((verify ? 1 : 0) + (_verifySimulation ? 1 : 0) + (_verifyControls ? 1 : 0) > 1) throw new ArgumentException("Выберите один режим проверки.");
            var contentFiles = Content.Files;
            string? manifestPath = modPath is null ? null : ResolveManifestPath(contentFiles, modPath);
            if ((mapPath ?? _replayMapPath) is { } bundleMap && SceneMapBundle.IsPath(bundleMap))
            {
                string bundlePath = Path.IsPathRooted(bundleMap) || bundleMap.StartsWith("res://", StringComparison.Ordinal) ? bundleMap
                    : bundleMap.StartsWith("content/", StringComparison.Ordinal) ? "res://" + bundleMap : ContentRoot + bundleMap;
                manifestPath ??= SceneMapBundle.Read(ReadFile(bundlePath)).Mod;
            }
            bool topdownVerification = checkBundles || _verifySceneMapMenu || _verifyInitialProperties;
            manifestPath ??= topdownVerification ? ContentRoot + "topdown/game.yaml" : verifyDrive ? ContentRoot + "isometric/game.yaml" : ContentRoot + GameContent.ResolveManifest(contentFiles, null);
            _activeManifestPath = manifestPath;
            _manifest = LoadManifest(_activeManifestPath);
            _assetShowcase = _showcase && !_naval && !_buildings && !_fogScenario && !_bridges && !_ramps &&
                !_verifyPresentation && !_verifyControls && _manifest.Settings.Presentation.Camera == GameCamera.Isometric;
            _ranges = new(pose => _sprites!.DisplayPosition(pose, _displayAlpha));
            _alerts.Defaults = _manifest.Settings.Presentation;
            _ranges.LoadDefaults(_manifest.Settings.SensorRanges);
            if (_showcase) LoadTerminalSettings(loadView: showSetup || !_verifySimulation);
            var unitSources = _manifest.Rules.Select(source =>
            {
                string text = source.Text;
                if (_sensorScenario) text = FogScenario.AddSensorProfiles(text);
                if (_fogScenario && !_jammingScenario) text = FogScenario.AddVision(text);
                return source with { Text = text };
            });
            if (!_ramps && !_sensorScenario && !_fogScenario)
                _game = GameBuilder.Standard(MatchDocument.GameId(
                    _activeManifestPath.StartsWith(ContentRoot, StringComparison.Ordinal)
                        ? _activeManifestPath[ContentRoot.Length..] : _activeManifestPath, modPath)).Build(_manifest);
            _catalog = _game?.Catalog ?? (_ramps ? LoadRampCatalog() : _manifest.LoadUnits(unitSources, _sensorScenario ?
                _manifest.Weapons.Select(source => source with { Text = FogScenario.AddRadarWeapons(source.Text) }) : null));
            Hotkeys.ValidateButtons(_catalog);
            _installedCatalog = _catalog;
            if (verifyDrive)
            {
                VerifyDrive(_catalog);
                GetTree().Quit();
                return;
            }
            if (_ramps) _rampScenario = new(_catalog);
            if (_bridges) _bridgeGrid = BuildBridgeGrid(_catalog.Locomotion!);
            _sensorVisibility = _catalog.Units.Any(unit => unit.Sensors is not null);
            if (_verifySkirmish) _sensorVisibility = false; // This scripted laboratory controls and inspects both players.
            if (checkBundles)
            {
                CheckInstalledSceneMaps(_catalog);
                GetTree().Quit();
                return;
            }
            if (showSetup)
            {
                OpenMatchSetup(_catalog);
                if (_verifyCampaign) _ = VerifyCampaignFlow();
                return;
            }
            if (_skirmish || mapPath is not null)
            {
                string selectedPath = mapPath ?? _manifest.Settings.Match.DefaultMap;
                if (localPlaytest is not null)
                {
                    var compiled = SceneMapBundle.IsPath(selectedPath)
                        ? LoadSceneProjection(selectedPath, _catalog, localPlaytest)
                        : MapCompiler.Read(ReadMapSource(selectedPath), _catalog);
                    localPlaytest.CheckMap(compiled);
                    PreparePlaytest(localPlaytest, compiled);
                }
                else if (_naval)
                    _mapMatch = NavalScenario.Load(_catalog, ReadMapSource(selectedPath));
                else if (_game is not null && mapPath is not (AviationScenario.Map or InterceptionScenario.Map))
                {
                    _localMatch = PrepareDirectMatch(selectedPath, startSetPath);
                    _mapMatch = _localMatch.Placement;
                }
                else _mapMatch = SceneMapBundle.IsPath(selectedPath)
                    ? MapScenario.PrepareDefault(LoadSceneMap(selectedPath, _catalog), ReadMapSource, startSetPath, _manifest.Settings.Match.DefaultStartSet)
                    : mapPath == AviationScenario.Map ? AviationScenario.Load(_catalog, ReadMapSource(mapPath)) : mapPath == InterceptionScenario.Map
                        ? InterceptionScenario.Load(_catalog, ReadMapSource) : MapScenario.Load(_catalog, ReadMapSource, mapPath ?? _manifest.Settings.Match.DefaultMap, startSetPath, _manifest.Settings.Match.DefaultStartSet);
                if (_sensorScenario || mapPath == InterceptionScenario.Map) _matchFogMode = OpenWarfareRTS.Core.Visibility.FogMode.Hidden;
                ArgumentNullException.ThrowIfNull(_mapMatch);
                _skirmish = _naval || _mapMatch.Map.IsSkirmish || mapPath is AviationScenario.Map or MapScenario.DroneMap or InterceptionScenario.Map;
                if (_mapMatch.Map.Grid.HasSurface && !_skirmish) _buildings = false;
                if (_verifyRamps && !_mapMatch.Map.Grid.HasSlopedSurface)
                    throw new ArgumentException("--verify-ramps requires a reference map with ramps.");
            }
            if (_showcase) _count = _mapMatch?.UnitCount ?? (_underpassScenario ? 7 : _bridges ? BridgeUnitCount : _ramps ? RampScenario.UnitCount : _buildings ? BuildingScenario.UnitCount : ShowcaseScenario.UnitCount);
            if (verify)
            {
                var preview = PreviewRenderer.Create(_catalog.Units[0], _count);
                AddChild(preview);
                VerifyPreview(preview, _count);
                GD.Print("OPENRTS_CONTENT:" + JsonSerializer.Serialize(_catalog.Summary));
                GD.Print($"OPENRTS_PREVIEW:{_count}");
                GetTree().Quit();
            }
            else
            {
                BuildBattleScene(_mapMatch?.Map.Catalog ?? _catalog);
                StartSession();
            }
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            if (_verifyCampaign || _managedPlaytest || checkBundles || _verifyMenu || _verifyNetwork || _networkSmokeOutput is not null || _verifyReplayPath is not null || verify || verifyDrive || _verifySimulation || _verifyControls || _verifySkirmish || _verifyActions || _verifyMatchSetup || _verifyRamps || _verifyBridges || _verifyUnderpass) GetTree().Quit(1);
            else AddOverlay(Loc.Text("menu.content-loading-error") + error.Message);
        }
    }

    private int[] _playerColors = [];

    private void BuildBattleScene(UnitCatalog catalog)
    {
        _playerColors = _configuredOptions?.ResolveColors() ?? [];
        switch (_manifest.Settings.Presentation.Renderer)
        {
            case GameRenderer.Godot3D:
                BuildGodot3DBattleScene(catalog);
                break;
            default:
                throw new InvalidOperationException($"Unsupported renderer: {_manifest.Settings.Presentation.Renderer}.");
        }
    }

    private void BuildGodot3DBattleScene(UnitCatalog catalog)
    {
        _catalog = catalog;
        if (_showcase)
        {
            _modelCatalog = _manifest.LoadModels();
            _sprites = new(catalog, _modelCatalog, TeamColor, groundShadows: true)
                { ObjectScales = _mapMatch?.ObjectScales, ShadowsEnabled = _showUnitShadows };
            var effects = EffectCatalog.Load(_manifest.Effects);
            _combatEffects = new(catalog, effects, _modelCatalog) { ObjectScales = _mapMatch?.ObjectScales };
            _sprites.Damage = _combatEffects.Damage;
            _sprites.Firing = _combatEffects;
            AddChild(_combatEffects.Node);
            if (DisplayServer.GetName() != "headless")
            {
                _combatAudio = new(catalog, _combatEffects.Style);
                AddChild(_combatAudio.Node);
            }
            var entry = InstantiateMapScene(_mapMatch?.Map);
            Texture2D TextureFor(string id) => entry is not null && entry.VisualTextures.TryGetValue(id, out var texture) && texture is not null
                ? texture : GD.Load<Texture2D>("res://resources/terrain/" + id + ".tres");
            var map = _mapMatch?.Map;
            if (map is not null && map.VisualIds.Any(CoastalWaterView.IsWater))
            {
                _coastalWater = new(map);
                _sprites.UseWaterline(map.Catalog.Locomotion!.TerrainIndex("water"), map.Grid, _coastalWater.Amphibious, map.WaterBridgeFloor);
                AddChild(_coastalWater.Node);
                AddChild(_coastalWater.Amphibious.Node);
            }
            var grid = _bridges ? _bridgeGrid : _rampScenario?.Grid ?? map?.Grid;
            if (PlayerFog) _fogView = new();
            BuildBridgeArtwork(_bridges ? LabBridges() : _mapMatch?.Bridges ?? [], grid);
            if (grid?.HasSurface == true || _bridges && _manifest.Settings.Presentation.Camera == GameCamera.Isometric)
                AddRampTerrain(_underpassFloor ?? grid!, map, TextureFor);
            var view = _rampTerrain is not null || entry?.DrawCompiledTerrain == false ? null : _bridges ? BuildBridgeTerrain(TextureFor) : map is not null
                ? new TerrainView(map.Grid.Width, map.Grid.Height, 1, _coastalWater?.GroundIds ?? map.VisualIds,
                    _coastalWater is { } coast ? coast.GroundAt : map.VisualAt, TextureFor)
                : _assetShowcase ? new TerrainView(AssetShowcaseScenario.Size, AssetShowcaseScenario.Size, AssetShowcaseScenario.TileSize,
                    ["grass"], (_, _) => "grass", TextureFor)
                : new TerrainView(_buildings ? BuildingScenario.Width : ShowcaseScenario.Width,
                    _buildings ? BuildingScenario.Height : ShowcaseScenario.Height, _buildings ? 1 : ShowcaseScenario.TileSize,
                    ShowcaseScenario.TerrainIds, _buildings ? BuildingScenario.TerrainAt : ShowcaseScenario.TerrainAt, TextureFor);
            if (view is not null) AddChild(view.Node);
            IReadOnlyList<ShaderMaterial> sceneryMaterials = [];
            if (map is { Decorations.Count: > 0 })
            {
                var decoration = new TerrainDecorationView(map.Decorations, _manifest.Settings.Presentation.Camera, PlayerFog, map.Grid);
                sceneryMaterials = decoration.Materials;
                AddChild(decoration.Node);
                if (_verifySimulation)
                {
                    decoration.VerifyLayout(map.Decorations);
                    GD.Print($"OPENRTS_MAP_DECORATIONS:{map.Decorations.Count}");
                    if (decoration.TreeVariantCount > 0) GD.Print($"OPENRTS_MAP_TREE_MESHES:{decoration.TreeVariantCount}");
                    if (decoration.MountainVariantCount > 0) GD.Print($"OPENRTS_MAP_MOUNTAIN_MESHES:{decoration.MountainVariantCount}");
                }
            }
            AddChild(_sprites.Node);
            if (_fogView is not null)
            {
                _fogView.SceneryMaterials = sceneryMaterials;
                if (_rampTerrain is not null) _fogView.UseTerrainSurface(_rampTerrain);
                if (_coastalWater is { } water)
                    _fogView.UseSurfaceFog(_rampTerrain is null ? water.Amphibious.Materials : [water.Material, .. water.Amphibious.Materials]);
                AddChild(_fogView.Node);
            }
            CreateSelectionRing();
            if (entry is not null) AddChild(entry);
        }
        else { _view = new WorldView(catalog.Units[0], _count); AddChild(_view.Node); }
        if (_navigation)
        {
            _obstacles = new ObstacleView();
            AddChild(_obstacles.Node);
        }
        BuildScene(_count, catalog);
    }

    private SimulationWorld CreateDefaultMapWorld(MapMatch map, int workers) =>
        map.CreateWorld(new GameplayMechanics
        {
            FogCellSize = _matchFogMode == OpenWarfareRTS.Core.Visibility.FogMode.Visible ? null : 1024,
            FogMode = _matchFogMode,
            FogVisibilityHoldTicks = _fogHoldTicks
        }, speedPerTick: _manifest.Settings.Simulation.SpeedPerTick, workers: workers,
            tickRate: _manifest.Settings.Simulation.TickRate);

    private static (string? Settings, string? Journal)? _afterMatch;
    private MatchResults? _results;
    private MatchProgress? _progress;
    private bool _localPlayback;

    private void ReturnToMenu() => GetTree().CallDeferred(SceneTree.MethodName.ReloadCurrentScene);

    private void Rematch()
    {
        if (_session?.Network is { } network)
        {
            _afterMatch = (network.IsHost ? network.LobbySettings : null, null);
            ReturnToMenu();
            return;
        }
        _paused = false;
        StartSession();
    }

    private void WatchJournal()
    {
        if (_session!.Network is { } network)
        {
            _afterMatch = (null, network.JournalPath);
            ReturnToMenu();
        }
        else
        {
            _paused = false;
            StartSession(_session.RecordCompletedMatch());
        }
    }

    private void Surrender(uint player)
    {
        try { _session!.Submit(WorldCommand.Surrender(), player); }
        catch (InvalidOperationException e) { _notice = e.Message; }
    }

    private LocalSaveControls? _saves;

    private void StartSession(SessionRecording<WorldCommand>? playback = null, LocalMatchSession? restored = null)
    {
        _localPlayback = playback != null;
        _results?.Reset();
        _progress = null;
        _session?.Dispose();
        _session = null;
        if (_networkMode == 0) { _eventLog?.Clear(); _mapPings?.Clear(); }
        if (_assetShowcase) _paused = true;
        _leftGoal = false; _networkEnded = false;
        if (_showcase) { _selection.Reset(); ResetQuickSelector(); _selected = _skirmish || _bridges || _assetShowcase ? default : new(1); _armedAction = null; _armedCustom = null; _armedGlobal = null; _productionPlacement = null; _placing = false; _panelRevision = -1; _panelTick = -1; _panelDirty = true; _pointerDown = false; }
        _notice = "";
        _focusStartingBase = _terminal is not null && !_naval;
        ResetPlacementRotation();
        _sitePlacement = null; _selectedProject = default; _visibleProjects = []; _visibleProjectsTick = -1; _constructionViewer = _networkMode != 0 ? _fogViewer : 1;
        var catalog = _mapMatch?.Map.Catalog ?? _catalog ?? throw new InvalidOperationException("Контент не загружен.");
        _combatEffects?.Clear(); _sprites?.ClearWrecks(); _coastalWater?.Amphibious.Reset(); ResetBridgeArtwork();
        _fogView?.ResetTimeline();
        _combatAudio?.Clear();
        _rtsOverlay?.RadarContacts.Clear();
        _reconLine = null;
        var map = _mapMatch;
        _opponent = null;
        if (_networkMode != 0) { StartNetworkSession(); return; }
        if (!_recordPlaytest && _localMatch is { } local)
        {
            if (playback != null)
            {
                _session = new SandboxSession(new SimulationSession(() => local.CreateWorld(_workers), playback: playback,
                    playbackSpeed: _playbackSpeed, maximumEventBacklog: Math.Max(65536, _count + 1024)));
                _notice = Loc.Text("menu.replay-is-view-only");
                return;
            }
            var session = restored ?? local.StartLocal(new(Workers: _workers, EndTick: _verifySimulation ? _ticks : null,
                Realtime: !_verifySimulation || _pacedVerification, MaximumEventBacklog: Math.Max(65536, _count + 1024),
                PlaybackSpeed: _verifySimulation ? 1 : _playbackSpeed, StartPaused: !_verifySimulation && (_paused || _matchSetup is not null)));
            if (!_verifySimulation)
                _saves ??= new(this, () => _session?.Local, loaded => StartSession(restored: loaded), Loc.English,
                    _verifyCampaign ? "res://.godot/verify-campaign" : _verifyMenu ? "user://verify-saves" : "user://saves");
            _opponent = session.Bots.FirstOrDefault();
            _session = new SandboxSession(session);
            return;
        }
        var recorder = _recordPlaytest ? CreateLocalRecorder() : null;
        _session = new SandboxSession(new SimulationSession(() => _assetShowcase ? AssetShowcaseScenario.Create(catalog)
            : _bridges ? CreateBridgeWorld(catalog) : _rampScenario is { } ramps ? ramps.CreateWorld(_workers) : _jammingScenario ? JammingScenario.Create(catalog) : _fogScenario && (!_sensorScenario || map is null) ? FogScenario.Create(catalog, _fogHoldTicks, _sensorScenario) : map is not null ? _recordPlaytest ? _localMatch!.CreateWorld(_workers) : CreateDefaultMapWorld(map, _workers) : _buildings ? BuildingScenario.Create(catalog, _workers) : _showcase ? ShowcaseScenario.Create(catalog) : _navigation ? NavigationScenario.Create(catalog, _count, _workers, _reverseJobs, globalRoutes: _navigationL2) : DiagnosticScenario.Create(catalog, _count),
            _verifySensors ? FogScenario.RadarCommands : _verifyFog ? FogScenario.Commands : _verifyAviation ? AviationScenario.Commands(catalog).Where(c => c.Tick <= _ticks).ToArray() :
                map?.Map.Id == InterceptionScenario.Id ? InterceptionScenario.Commands.Where(c => !_verifySimulation || c.Tick <= _ticks).ToArray() :
                _bridges || map is not null ? [] : _productionScenario ? ProductionScenario.Commands(catalog) : _buildings ? BuildingScenario.Commands(catalog) : _showcase ? (_verifyPresentation ? ShowcaseScenario.VerificationCommands(catalog) : []) : _navigation ? (_verifySimulation ? NavigationScenario.Commands(_count, _ticks) : [])
                : DiagnosticScenario.Commands(_count, _verifySimulation ? _ticks : long.MaxValue),
            _verifySimulation ? _ticks : null, realtime: !_verifySimulation || _pacedVerification,
            maximumEventBacklog: Math.Max(65536, _count + 1024),
            playbackSpeed: _verifySimulation ? 1 : _playbackSpeed, startPaused: !_verifySimulation && (_paused || _matchSetup is not null),
            validateTurn: recorder is null ? null : recorder.ValidateTurn, observeTick: recorder is null ? null : recorder.ObserveTick), recorder);
    }

    private int ConfiguredColor(uint owner) => owner != 0 && owner <= _playerColors.Length ? _playerColors[owner - 1] : 0;

    private string DisplayPlayerName(uint owner, string fallback) =>
        ConfiguredColor(owner) is int color and > 0 ? Loc.Format("menu.player-color", owner, PlayerPalette.Name(color)) : Loc.Text(fallback);

    private Color TeamColor(uint owner) => ConfiguredColor(owner) is int color and > 0 ? PlayerPalette.Paint(color) : TerminalStyle.TeamColor(owner);

    private Color TeamMarkerColor(uint owner) => ConfiguredColor(owner) is int color and > 0 ? PlayerPalette.Marker(color) : owner switch
    {
        1 => new("#70baff"),
        2 => new("#ff6651"),
        0 => PlayerPalette.NeutralMarker,
        _ => TeamColor(owner)
    };

    public override void _Process(double delta)
    {
        if (_networkSmokeOutput is null && _networkAdvertiser is not null && _lanRegistry is null && (_registryRetry -= delta) <= 0) ListenForGameLists();
        if (_playtestStop?.IsCompleted == true)
        {
            try
            {
                _playtestStop.GetAwaiter().GetResult();
                if (_playtestReady && _recordPlaytest) SaveLocalReplay();
                GetTree().Quit();
            }
            catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
            return;
        }
        if (_matchSetup is not null)
        {
            UpdateMatchSetup();
            return;
        }
        if (_verifyNetwork && (_networkVerifyElapsed += delta) > 40) { GD.PushError("Network verification timed out."); GetTree().Quit(1); return; }
        var pixel = GetViewport().GetMousePosition();
        if (_rtsOverlay is not null && DisplayServer.GetName() != "headless")
        {
            _pointer = pixel;
            UpdateRtsCursorVisibility();
        }
        if (!_verifySimulation && !_verifyRamps && _results?.Modal != true && _matchChat?.Editing != true) PanCamera(delta, pixel);
        if (_session is null || _view is null && _sprites is null || _verificationDone) return;
        try
        {
            if (_session.Network is { } network && _networkLabel is not null)
            {
                _networkLabel.Text = $"{(network.Player == 0 ? Loc.Text("lobby.spectator") : Loc.Player(network.Player, network.State.Slots[(int)network.Player - 1].Name))} · {NetworkStatusText(network)}" + (_publications.Count == 0 ? "" : " · " + _publications[0].Publication.Status);
                UpdateNetworkChat(network);
            }
            _mapPings?.Update();
            UpdateReplayControls();
            bool completed = _session.Completion.IsCompleted;
            if (_networkMode != 0 && completed && !_networkEnded) { _networkEnded = true; _panelDirty = true; }
            if (_session.Completion.IsFaulted) _session.Completion.GetAwaiter().GetResult();
            using var frame = _session.Frames.AcquireLatest(PlayerFog ? _fogViewer : 0);
            if (frame is null) return;
            if (_saves != null) { _saves.English = Loc.English; _saves.Update(frame.Tick); }
            _productionAccess = default;
            foreach (var owner in frame.Players)
                if (owner.Id == CommandOwner) { _productionAccess = owner.Production; break; }
            _progress = frame.Match;
            if (_progress != null && _startedFromSetup && (_progress.Outcome == null || completed || _session.Replay != null))
            {
                bool replay = _session.Replay != null;
                if (_campaign != null && CampaignRun.Won(_progress) && _campaign.Next is { } next)
                {
                    if (!_changingMission)
                    {
                        _changingMission = true;
                        // Release the frame and finish this scene callback before replacing the map.
                        Callable.From(() => LocalSaveControls.ReloadScene(this, scene => scene._campaign = next)).CallDeferred();
                    }
                    return;
                }
                _results ??= new(this, replay ? null : Surrender, replay ? null : Rematch,
                    replay || _campaign != null ? null : WatchJournal, ReturnToMenu, _networkMode != 0, Loc.English)
                    { CampaignSaves = _campaign == null ? null : _saves };
                _results.Update(_progress, replay || _localPlayback ? 0 : _networkMode != 0 ? _networkPlayer : CommandOwner,
                    frame.TickRate, _matchMenu?.Visible != true, Loc.English);
            }
            VerifyNetworkFrame(frame);
            float alpha = completed ? 1 : _session.GetInterpolationAlpha(frame.Tick);
            _view?.Apply(frame.Poses, alpha);
            _displayGrid = frame.Grid;
            _fogView?.Apply(frame, _fogStyle, delta);
            if (_showcase)
            {
                _displayAlpha = alpha;
                if (_availability.Viewer != frame.Viewer) _panelDirty = true;
                if (_panelTick != frame.Tick || _panelDirty) _availability.Update(frame);
                _sprites!.SetFlightSurface(frame.Grid, reliefProjection: _rampTerrain is not null);
                if (_displayPoses.Length < frame.Poses.Length) Array.Resize(ref _displayPoses, frame.Poses.Length);
                _displayCount = 0;
                _transport.Clear();
                foreach (var pose in frame.Poses)
                {
                    if (pose.Transit.Active) continue;
                    if (pose.Carrier.Value == 0) _displayPoses[_displayCount++] = pose;
                    else _transport.Add(pose, _catalog!.Units[pose.UnitType]);
                }
                if (_focusStartingBase && _selected.Value == 0)
                    for (int i = 0; i < _displayCount; i++)
                        if (_displayPoses[i].Presentation.Owner == (PlayerFog || _networkMode != 0 ? _fogViewer : 1))
                        {
                            _selected = _displayPoses[i].Id;
                            break;
                        }
                RefreshSelection(); UpdateBridgeArtwork(); UpdateRangeOverlays(frame); UpdateRadarContacts(frame); UpdateConstructionView(frame); UpdateCommandPanel(frame);
                UpdateSelection(alpha); UpdateRtsCursor(); UpdateOrderLines(frame); UpdateFootprintPreview();
            }
            _obstacles?.Apply(frame.Grid);
            if (_managedPlaytest && !_playtestReady && (!_recordPlaytest || frame.Tick > 0))
            {
                _playtestReady = true;
                GD.Print(PlaytestReadyLine);
            }
            if (_camera is { } camera) _combatAudio?.BeginFrame(camera, Playfield(), frame.Tick, frame.TickRate);
            while (_session.TryReadEvent(out var value))
            {
                if (_networkSmokeOutput is not null) ObserveNetworkSmoke(value);
                if (PlayerFog) { if (value.ForViewer(_fogViewer) is not { } filtered) continue; value = filtered; }
                _eventLog?.Accept(value, _fogViewer, _catalog!, frame.TickRate);
                _combatAudio?.Accept(value);
                _combatEffects?.Accept(value);
                if (!PlayerFog && _combatEffects?.Damage.Supports(value.UnitType) != true) _sprites?.Accept(value);
                _notice = value.Kind switch
                {
                    WorldEventKind.DestinationAdjusted => "events.target-adjusted-to-the-nearest-reachable",
                    WorldEventKind.ActionUnavailable => "events.action-unavailable-check-target-cooldown-queue",
                    WorldEventKind.ProductionBlocked => "events.production-complete-waiting-for-a-clear",
                    WorldEventKind.ProductionReady => "events.production-complete-waiting-for-deployment-or",
                    WorldEventKind.Produced when _selection.Contains(value.Entity) => "events.production-complete",
                    WorldEventKind.TaskAdded when _selection.Contains(value.Entity) => "events.order-queued",
                    WorldEventKind.TaskCancelled when _selection.Contains(value.Entity) => "events.task-canceled",
                    WorldEventKind.InvalidOrder => "events.selected-unit-cannot-perform-this-action",
                    WorldEventKind.ProjectileIntercepted when value.Owner == CommandOwner => "events.interception-notice",
                    WorldEventKind.BridgeCollapsed => "events.bridge-destroyed-an-engineer-can-repair",
                    WorldEventKind.BridgeRestored => "events.bridge-repaired-crossing-reopened",
                    WorldEventKind.CommandDenied when value.Owner == CommandOwner => "events.order-rejected-check-unit-ownership",
                    WorldEventKind.TransportFull => "events.transport-full",
                    WorldEventKind.UnloadBlocked => "events.no-space-to-unload-near-the",
                    WorldEventKind.ConstructionCancelled when value.Owner == _constructionViewer => "events.construction-canceled",
                    WorldEventKind.ConstructionCompleted when value.Owner == _constructionViewer => "events.built-notice",
                    WorldEventKind.QueueFull => "events.order-queue-full-32",
                    WorldEventKind.NoRoute => "events.route-or-destination-unavailable",
                    WorldEventKind.CellOccupied => "events.change-rejected-a-unit-overlaps-this",
                    WorldEventKind.CellBlocked => "events.cannot-spawn-on-impassable-terrain",
                    _ => _notice
                };
            }
            _eventLog?.Update(frame.Tick, frame.TickRate);
            _combatAudio?.FinishFrame(frame.Projectiles, frame.Poses, frame.Weapons);
            uint silhouetteOwner = _manifest.Settings.Presentation.Camera != GameCamera.Isometric ? 0 :
                PlayerFog || _networkMode != 0 ? _fogViewer : _session.Replay is null ? 1u : 0;
            _combatEffects?.Damage.Apply(frame, alpha, _camera?.Basis.Z ?? new Vector3(0, 0.7f, 0.7f));
            _sprites?.Apply(frame.Poses, alpha, frame.Tick, frame.TickRate, frame.Weapons, _visibleProjects,
                BuildingPreview() ?? UpgradePreview(), frame.Contacts, silhouetteOwner);
            _combatEffects?.Apply(frame.Projectiles, alpha, frame.Tick, _sprites?.FlightSurface ?? 0, PlayerFog ? frame : null,
                reliefProjection: _rampTerrain is not null, actors: frame.Poses, weapons: frame.Weapons, cameraBack: _camera?.Basis.Z,
                tickRate: frame.TickRate, ground: frame.Grid, traceGround: frame.BaseGrid);
            UpdateTerminal(frame, alpha);
            if (_jammingScenario && _verifySimulation && completed)
            {
                VerifyJammingVisuals(frame);
                return;
            }
            if (_verifySensors) { VerifySensors(frame); return; }
            if (_verifyFog) { VerifyFog(frame); return; }
            if (_verifyAiMatch) { VerifyAiMatch(frame); return; }
            if (_verifySceneMapMenu) { VerifySceneMapMenu(frame); return; }
            if (_verifyMatchSetup) { VerifyConfiguredMatch(frame); return; }
            if (_verifySkirmish) { VerifySkirmish(frame); return; }
            if (_verifyActions) { VerifyActions(frame); return; }
            if (_verifyControls) { if (_verifyRtsControls) VerifyRtsControls(frame.Tick); else VerifyControls(frame.Tick); return; }
            if (_showcase && DiagnosticsVisible && _label is not null)
            {
                _label.Text = ShowcaseLabel(frame.Tick);
                if (!_bridges && !_assetShowcase)
                    _label.Text += ConstructionStatus() + "\n" + string.Join("\n", frame.Players.ToArray().Where(p => p.Id != 0).Select(p => Loc.Format("hud.player-resources", Loc.Text(p.Name), p.Credits, p.EnergyProduced, p.EnergyConsumed, (p.LowPower ? " · LOWPOWER" : "")))) + (_skirmish ? Loc.Format("hud.status", Engine.GetFramesPerSecond()) : "");
            }
            if ((_assetShowcase || _naval) && _capturePath is { } showcaseCapture && DisplayServer.GetName() != "headless")
            {
                _capturePath = null;
                CaptureShowcase(showcaseCapture);
            }
            if (DiagnosticsVisible && _label is not null && _opponent is { } ai) _label.Text += Loc.Text("hud.ai") + ai.Diagnostics;
            else if (!_showcase && _label is not null)
                _label.Text = Loc.Format("hud.simulation", frame.TickRate, _playbackSpeed, (_paused ? Loc.Text("showcase.paused") : ""), frame.Poses.Length, frame.Tick, Engine.GetFramesPerSecond()) +
                    (_navigation ? Loc.Format("hud.navigation", _workers, frame.MovingCount, frame.NavigationWaitingCount, frame.NavigationQueueWaitingCount, frame.NavigationLocalSearches, frame.NavigationYields)
                        : Loc.Text("hud.movement")) + Loc.Text("hud.camera") + (_notice.Length == 0 ? "" : Loc.Text("hud.last-rejection") + NoticeText());
            if (_verifyRamps) { VerifyRamps(frame); return; }
            if (_verifyUnderpass) { VerifyUnderpass(frame); return; }
            if (_verifyBridges) { VerifyBridges(frame); return; }
            if (_verifyDroneSwitch) { VerifyDroneSwitch(frame); return; }
            if (_verifyUtilityDrones) { VerifyUtilityDrones(frame); return; }
            if (_productionScenario && completed)
            {
                var production = _session.Completion.GetAwaiter().GetResult();
                if (frame.Tick != production.Tick || frame.Poses.Length != production.EntityCount || frame.Tasks.Length != 3)
                    throw new InvalidOperationException("Final production snapshot was incomplete.");
                _verificationDone = true; GD.Print("OPENRTS_SIMULATION:" + JsonSerializer.Serialize(production)); GetTree().Quit(); return;
            }
            if (_verifyAviation && completed) { VerifyAviation(frame); return; }
            if (_verifyBuildings && completed) { VerifyBuildings(frame); return; }
            if (_verifyPresentation && completed)
            {
                VerifyPresentation(frame); return;
            }
            if (_verifySimulation && completed && (_mapMatch is not null || _assetShowcase))
            {
                var report = _session.Completion.GetAwaiter().GetResult();
                using var fullFrame = PlayerFog ? _session.Frames.AcquireLatest() : null;
                var published = fullFrame ?? frame;
                if (published.Tick != report.Tick || published.Poses.Length != report.EntityCount)
                    throw new InvalidOperationException("Не опубликован конечный кадр карты.");
                if (_verifyDrones) VerifyDroneControls(frame);
                _verificationDone = true;
                if (_recordPlaytest) SaveLocalReplay();
                GD.Print("OPENRTS_SIMULATION:" + JsonSerializer.Serialize(report));
                GetTree().Quit();
                return;
            }
            if (_verifySimulation && completed)
            {
                var view = _view ?? throw new InvalidOperationException("Missing diagnostic view.");
                var report = _session.Completion.GetAwaiter().GetResult();
                if (frame.Tick != report.Tick || frame.Poses.Length != report.EntityCount)
                    throw new InvalidOperationException("Не опубликован конечный кадр симуляции.");
                if (_navigation)
                {
                    var grid = frame.Grid ?? throw new InvalidOperationException("Кадр не содержит карту проходимости.");
                    int blocked = 0, lastBlocked = -1;
                    for (int i = 0; i < grid.CellCount; i++) if (grid.IsBlocked(i)) { blocked++; lastBlocked = i; }
                    if (_obstacles!.Node.Multimesh.InstanceCount != blocked)
                        throw new InvalidOperationException("Представление препятствий не соответствует карте.");
                    if (blocked > 0 && DisplayServer.GetName() != "headless")
                    {
                        var center = grid.Center(lastBlocked);
                        var point = _obstacles.Node.Multimesh.GetInstanceTransform(blocked - 1).Origin;
                        if (!point.IsEqualApprox(new Vector3(center.X / 1024f, 0.6f, center.Y / 1024f)))
                            throw new InvalidOperationException("Неверная позиция препятствия.");
                    }
                }
                int capacity = view.Node.Multimesh.InstanceCount;
                view.Apply(ReadOnlySpan<EntityPose>.Empty, 1);
                if (view.Node.Multimesh.VisibleInstanceCount != 0)
                    throw new InvalidOperationException("Пустое состояние не скрыло экземпляры.");
                view.Apply(frame.Poses, 0.5f);
                if (frame.Poses.Length > 0 && DisplayServer.GetName() != "headless")
                {
                    var last = view.Node.Multimesh.GetInstanceTransform(frame.Poses.Length - 1).Origin;
                    var pose = frame.Poses[^1];
                    var expected = new Vector3((pose.Previous.X + pose.Current.X) / 2048f,
                        (pose.Previous.Elevation + pose.Current.Elevation) / 2048f + 0.25f,
                        (pose.Previous.Y + pose.Current.Y) / 2048f);
                    if (!last.IsEqualApprox(expected)) throw new InvalidOperationException($"Неверная позиция представления: {last}, ожидалась {expected}.");
                }
                view.Apply(frame.Poses, 1);
                if (view.Node.Multimesh.InstanceCount != capacity || view.Node.Multimesh.VisibleInstanceCount != frame.Poses.Length)
                    throw new InvalidOperationException("Ёмкость MultiMesh не переиспользуется.");
                GD.Print("OPENRTS_CONTENT:" + JsonSerializer.Serialize(_catalog!.Summary));
                GD.Print("OPENRTS_SIMULATION:" + JsonSerializer.Serialize(report));
                _verificationDone = true;
                GetTree().Quit();
            }
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            bool replayFailed = _session.Replay is not null;
            if (_session.Network is { IsHost: false, ResumeCredential: { } credential }) _networkResume = credential;
            _session.Dispose();
            _session = null;
            bool verifyReconnect = _verifyNetwork && _networkVerifyReconnect && _networkVerifyRole == "join" && !_networkReconnectAttempted &&
                _networkResume is not null && error is System.IO.IOException;
            if (_verifyCampaign || _managedPlaytest || (_verifyNetwork && !verifyReconnect) || _verifyReplayPath is not null || _verifySimulation || _verifyControls || _verifySkirmish || _verifyActions || _verifyMatchSetup || _verifyRamps || _verifyBridges || _verifyUnderpass) GetTree().Quit(1);
            else if (replayFailed) ShowNetworkFailure(error.Message, Loc.Text("hud.replay-error"));
            else if (_networkMode != 0) ShowNetworkFailure(error.Message);
            else if (_label is not null)
            {
                if (_diagnostics is not null) _diagnostics.Show();
                _label.Text = Loc.Text("hud.simulation-error") + error.Message;
            }
        }
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if (_verifySimulation || _session is null || _matchSetup is not null || _matchChat?.Editing == true || _results?.Modal == true) return;
        try
        {
            if (input is InputEventKey { Pressed: true, Echo: false } key)
            {
                Key code = Hotkeys.Code(key);
                string action = Hotkeys.Resolve(key, code, _networkMode != 0, _session.Replay != null);
                if (MatchSettingsOpen)
                {
                    if (code == Key.Escape) ShowMatchSettings(false);
                    return;
                }
                if (HandleReplayKey(action)) return;
                var lab = _networkMode == 0 && _session.Replay == null ? Hotkeys.Lab(key, code) : "";
                if (PlayerFog && action == "switch-view" && !HasOpponent && _networkMode == 0) SwitchFogViewer();
                else if (PlayerFog && action == "fog-style") CycleFogStyle();
                else if (_terminal is not null && action == "hud-layout") ToggleTerminalLayout();
                else if (_terminal is not null && action == "fullscreen") SetTerminalFullscreen(!_exclusiveFullscreen);
                else if (_matchMenu?.Visible == true) { if (code == Key.Escape) ToggleMatchMenu(); }
                else if (action == "reset-camera") SetCameraAngle(_initialCameraRotation);
                else if (_diagnostics is not null && action == "diagnostics") _diagnostics.Visible = !_diagnostics.Visible;
                else if (_terminal is not null && code == Key.Escape && !HasTargetingMode()) ToggleMatchMenu();
                else if (_naval && lab == "lab-swim" && HandleNavalPoseKey()) { }
                else if (_showcase && HandleRtsKey(key, code)) { }
                else if (_networkMode != 0 || _terminal is not null && !DiagnosticsVisible) return;
                else if (code == Key.Escape) GetTree().Quit();
                else if (lab == "lab-reset") StartSession();
                else if (lab == "lab-pause") { _paused = !_paused; _session.SetPlayback(_playbackSpeed, _paused); }
                else if (lab == "lab-step") { if (!_paused) { _paused = true; _session.SetPlayback(_playbackSpeed, true); } _session.StepOnce(); }
                else if (lab is "lab-faster" or "lab-slower")
                {
                    bool slower = lab == "lab-slower";
                    _playbackSpeed = Math.Clamp(_playbackSpeed * (slower ? 0.5 : 2), 0.125, 8);
                    _session.SetPlayback(_playbackSpeed, _paused);
                }
                else if (_showcase && HandleShowcaseKey(lab)) { }
                else if (lab == "lab-target")
                {
                    if (_displayGrid is not null)
                    {
                        _leftGoal = !_leftGoal;
                        int cell = _displayGrid.Index(new(_leftGoal ? 4 : _displayGrid.Width - 8, _displayGrid.Height / 2));
                        _session.Submit(CommandKind.MoveGroup, _displayGrid.Center(cell));
                    }
                    else
                    {
                        int side = DiagnosticScenario.SideCells(_count) * WorldPosition.UnitsPerCell;
                        _session.Submit(CommandKind.Scatter, new(side, side));
                    }
                }
                else if (!_showcase && lab == "lab-place" && _displayGrid is not null && MousePoint(GetViewport().GetMousePosition()) is { } target)
                {
                    int cell = _displayGrid.CellAt(target);
                    _session.Submit(_displayGrid.IsBlocked(cell) ? CommandKind.UnblockCell : CommandKind.BlockCell, target);
                }
            }
            else if (_matchMenu?.Visible == true || _terminal is not null && OverRtsPanel(_pointer)) return;
            else if (input is InputEventMouseButton { Pressed: true } wheel && wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                ZoomCamera(wheel.Position, _cameraPreferences.ZoomFactor(wheel));
            }
            else if (input is InputEventMouseMotion motion && (motion.ButtonMask & MouseButtonMask.Middle) != 0 && _camera is not null)
            {
                if (motion.ShiftPressed) SetCameraAngle(_cameraPreferences.Orbit(_camera.RotationDegrees, motion.Relative));
                else PlanarCamera.Drag(_camera, motion.Position, motion.Relative, Playfield().GetCenter(), new(_mapWidth, _mapDepth),
                    RampPick(motion.Position - motion.Relative)?.Elevation / 1024f ?? 0);
                if (_showcase) { _pointer = motion.Position; UpdateRtsCursor(); }
            }
            else if (_showcase && input is InputEventMouseButton click && click.ButtonIndex is MouseButton.Left or MouseButton.Right)
            { HandleShowcaseClick(click); }
            else if (_showcase && input is InputEventMouseMotion pointer) { _pointer = pointer.Position; UpdateRtsCursor(); }
            else if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } mouse && _camera is not null)
            {
                if (MousePoint(mouse.Position) is { } target) _session.Submit(_navigation ? CommandKind.MoveGroup : CommandKind.MoveAll, target);
            }
        }
        catch (Exception error) { GD.PushError(error.Message); }
    }

    private Vector3? GroundPoint(Vector2 mouse)
    {
        if (_rampTerrain is not null)
            return RampPick(mouse) is { } p ? new Vector3(p.X, p.Elevation, p.Y) / WorldPosition.UnitsPerCell : null;
        return _camera is null ? null : PlanarCamera.GroundPoint(_camera, mouse);
    }

    private WorldPosition? MousePoint(Vector2 mouse)
    {
        if (_rampTerrain is not null) return RampPick(mouse);
        if (GroundPoint(mouse) is not { } point) return null;
        int width = _displayGrid is { } grid ? grid.Width * grid.CellSize : 4096 * 1024;
        int height = _displayGrid is { } map ? map.Height * map.CellSize : 4096 * 1024;
        return new((int)Math.Clamp(point.X * 1024, 0, width), (int)Math.Clamp(point.Z * 1024, 0, height));
    }

    private void SetCameraAngle(Vector3 rotation)
    {
        if (_camera is not { } camera) return;
        // The HUD can move the playfield center away from the viewport center.
        var pixel = Playfield().GetCenter();
        float elevation = RampPick(pixel)?.Elevation / 1024f ?? 0;
        if (PlanarCamera.GroundPoint(camera, pixel, elevation) is not { } focus) return;
        camera.RotationDegrees = rotation;
        camera.Position = focus + camera.Basis.Z * Math.Max(_mapWidth, _mapDepth);
        if (PlanarCamera.GroundPoint(camera, pixel, elevation) is { } projected)
            camera.Position += focus - projected;
        AlignCameraLayers(camera);
    }

    private void AlignCameraLayers(Camera3D camera)
    {
        bool isometric = _manifest.Settings.Presentation.Camera == GameCamera.Isometric;
        _sprites?.AlignDepthWithCamera(camera, sortDepth: isometric);
        if (isometric) _combatEffects?.AlignDepthWithCamera(camera);
        else if (_showcase)
        {
            // Keep the overlay lift on the view ray so height does not shift its screen position.
            var offset = (camera.Basis.Z / camera.Basis.Z.Y - Vector3.Up) * SpriteWorldView.OverlayHeight;
            _selectionRing!.Position = offset;
            _combatEffects!.Node.Position = offset;
        }
    }

    private void ZoomCamera(Vector2 mouse, float factor)
    {
        if (_camera is null) return;
        if (!_cameraPreferences.ZoomToCursor) mouse = Playfield().GetCenter();
        PlanarCamera.ZoomAt(_camera, mouse, factor, _baseCameraSize, Playfield().GetCenter(), new(_mapWidth, _mapDepth),
            RampPick(mouse)?.Elevation / 1024f ?? 0);
    }

    private Vector2I KeyboardPanDirection() => new(
        (!_showcase && Hotkeys.Held("lab-right") || Hotkeys.Held("camera-right") ? 1 : 0)
            - (!_showcase && Hotkeys.Held("lab-left") || Hotkeys.Held("camera-left") ? 1 : 0),
        (!_showcase && Hotkeys.Held("lab-down") || Hotkeys.Held("camera-down") ? 1 : 0)
            - (!_showcase && Hotkeys.Held("lab-work") || Hotkeys.Held("camera-up") ? 1 : 0));

    private Vector2I EdgePanDirection(Vector2 pixel) => _terminal is null || !_cameraPreferences.EdgeScroll || _pointerDown ||
        _placementDrag.HasValue || Input.IsMouseButtonPressed(MouseButton.Middle)
        ? Vector2I.Zero : PlanarCamera.EdgeDirection(pixel, Playfield(), _cameraPreferences.EdgeWidth);

    private Vector3 PanDirection(Vector2I direction)
    {
        var right = _camera!.Basis.X;
        return (right * direction.X + right.Cross(Vector3.Up) * direction.Y).Normalized();
    }

    private void PanCamera(double delta, Vector2 pixel)
    {
        var window = GetWindow();
        if (_camera is null || _matchMenu?.Visible == true || _terminal is not null && !window.HasFocus()) return;
        var direction = KeyboardPanDirection();
        float speed = _cameraPreferences.KeyboardSpeed;
        if (direction == Vector2I.Zero)
        {
            direction = EdgePanDirection(pixel);
            speed = _cameraPreferences.EdgeSpeed;
        }
        if (direction != Vector2I.Zero) MoveCamera(PanDirection(direction) * _camera.Size * (float)delta * speed);
    }

    private void MoveCamera(Vector3 offset)
    {
        if (_camera is not null)
            PlanarCamera.Pan(_camera, offset, Playfield().GetCenter(), new(_mapWidth, _mapDepth));
    }

    public override void _ExitTree()
    {
        StopDebugLanApi();
        StopMenuBattle();
        ClosePublications();
        System.Threading.Volatile.Write(ref _advertisement, null); _lanRegistry?.Dispose(); _lanRegistry = null;
        _networkAdvertiser?.Dispose(); _networkAdvertiser = null;
        if (_showcase) Input.MouseMode = Input.MouseModeEnum.Visible;
        _session?.Dispose();
        _session = null;
        _networkLobby = null;
    }

    private void BuildScene(int count, UnitCatalog catalog)
    {
        float side = DiagnosticScenario.SideCells(count);
        var center = new Vector3(side / 2, 0, side / 2);
        Vector2 groundSize = new(side, side);
        if (_navigation || _showcase)
        {
            var grid = _bridgeGrid ?? _rampScenario?.Grid ?? _mapMatch?.Map.Grid ??
                (_assetShowcase ? AssetShowcaseScenario.Grid(catalog.Locomotion!) : _buildings ? BuildingScenario.Grid(catalog.Locomotion!) :
                    _showcase ? ShowcaseScenario.Grid(catalog.Locomotion) : NavigationScenario.Grid(count));
            float sample = grid.CellSize / (float)WorldPosition.UnitsPerCell;
            side = Math.Max(grid.Width, grid.Height) * sample;
            center = new(grid.Width * sample / 2f, 0, grid.Height * sample / 2f);
            groundSize = new(grid.Width * sample, grid.Height * sample);
        }
        var ground = new MeshInstance3D
        {
            Position = center,
            Mesh = new PlaneMesh { Size = groundSize },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(0.055f, 0.09f, 0.12f),
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
            }
        };
        if (!_showcase) AddChild(ground);
        else ground.QueueFree();
        var camera = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Orthogonal,
            Size = _naval ? 25 : _assetShowcase ? 40 : _bridges ? 18 + (_bridgeSections - 4) * 0.8f : _rampTerrain is not null ? side * (26f / 32f) : _skirmish ? 24 : _mapMatch is not null ? side * 1.18f : _buildings ? 64 : _showcase ? 28 : side * 1.18f,
            Position = center + new Vector3(0, side, 0),
            Far = side * 4,
            Current = true
        };
        AddChild(camera);
        bool isometric = _manifest.Settings.Presentation.Camera == GameCamera.Isometric;
        if (isometric)
        {
            camera.RotationDegrees = new(-35.26439f, 45, 0);
            var focus = _naval ? new Vector3(NavalScenario.Focus.X / 1024f, 0, NavalScenario.Focus.Y / 1024f) : center;
            camera.Position = focus + camera.Basis.Z * side;
        }
        else if (_rampTerrain is not null)
        {
            camera.RotationDegrees = new(-53, -18, 0);
            camera.Position = center + new Vector3(0, 1, 4.1f) + camera.Basis.Z * side;
        }
        else camera.RotationDegrees = new(-90, 0, 0);
        AlignCameraLayers(camera);
        _camera = camera;
        _initialCameraRotation = camera.RotationDegrees;
        _baseCameraSize = camera.Size;
        _mapWidth = groundSize.X; _mapDepth = groundSize.Y;
        _label = AddOverlay(Loc.Text("hud.openwarfare-rts-starting-simulation"));
        if (_assetShowcase) AddFootprintView();
        else if (_skirmish || _fogScenario) AddTerminalHud();
        else if (_showcase) AddShowcaseFooter();
    }

    private Label AddOverlay(string text)
    {
        var layer = new CanvasLayer { Layer = _showcase ? 3 : 1 };
        AddChild(layer);
        var panel = new PanelContainer { Position = _assetShowcase ? new Vector2(16, 16) : new Vector2(24, 24) };
        layer.AddChild(panel);
        if (_showcase) _rtsPanels.Add(panel);
        if ((_skirmish || _fogScenario) && _diagnostics is null) { _diagnostics = panel; panel.Hide(); }
        var margin = new MarginContainer();
        foreach (string side in new[] { "left", "top", "right", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, _assetShowcase ? 12 : 18);
        panel.AddChild(margin);
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", _assetShowcase ? 16 : 18);
        margin.AddChild(label);
        return label;
    }

    private static void VerifyPreview(MultiMeshInstance3D preview, int count)
    {
        if (preview.Multimesh.InstanceCount != count || preview.GetChildCount() != 0)
            throw new InvalidOperationException("Ожидался один MultiMesh без узлов на каждый объект.");
        // The headless dummy renderer does not retain per-instance GPU transforms.
        if (DisplayServer.GetName() == "headless") return;
        int columns = (int)Math.Ceiling(Math.Sqrt(count));
        var last = preview.Multimesh.GetInstanceTransform(count - 1).Origin;
        if (last.X != (count - 1) % columns - (columns - 1) / 2f ||
            last.Z != (count - 1) / columns - (columns - 1) / 2f)
            throw new InvalidOperationException($"Последний маркер расположен неверно: {last}.");
    }
}
