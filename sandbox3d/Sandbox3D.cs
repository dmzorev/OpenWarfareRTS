using System.Diagnostics;
using System.Text.Json;
using OpenWarfareRTS.Godot.Rendering;
using OpenWarfareRTS.Godot;
using Godot;
using OpenWarfareRTS.Godot.Audio;
using OpenWarfareRTS.Godot.Automation;
using OpenWarfareRTS.Godot.Authoring;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Samples;

public partial class Sandbox3D : Node3D
{
    private const int CellSize = TerrainScenario.CellSize;
    private readonly SelectionState _selection = new();
    private readonly Dictionary<EntityId, ActorView> _actors = new();
    private readonly HashSet<EntityId> _displayed = [];
    private readonly List<EntityId> _removed = [];
    private readonly List<WorldEvent> _baseNoticeEvents = [];
    private SimulationSession? _session;
    private LocalSaveControls? _saves;
    private (LocalMatchSession Session, BaseMatchScenario Scenario)? _restore;

    private void RestoreLocal(LocalMatchSession loaded) =>
        LocalSaveControls.ReloadScene(this, next => next._restore = (loaded, _baseMatch!));

    private TerrainScenario _scenario = null!;
    private TerrainSurface _terrain = null!;
    private TerrainClearings? _clearings;
    private TerrainFoundations? _foundations;
    private FogWorldView? _fogView;
    private ActorModel[] _models = [];
    private Camera3D _camera = null!;
    private CombatAudio? _combatAudio;
    private RtsOverlay _overlay = null!;
    private Label _status = null!;
    private Mesh _selectionMesh = null!;
    private readonly TeamPaint _paint = new();
    private readonly Node3D _animatedScene = new() { Name = "Actors" };

    private Vector3 _cameraFocus;
    private float _cameraDistance, _baseCameraDistance;
    private float _minimumCameraDistance = 9;
    private bool _verify, _ridgeCombat, _gunnerLab, _failed;
    private bool _verifyBase;
    private bool _verifyAi;
    private BotStatus? _opponent;
    private PreparedMatch? _preparedMatch;
    private bool HasOpponent => _baseMatch?.HasBot == true;
    private uint _player = 1;
    private uint ObservationViewer => _ridgeCombat || _baseMatch?.HasLocalFog == true ? _player : 0;
    private Vector2 _mapSize;
    private Rect2 ViewRect => GetViewport().GetVisibleRect();

    public override void _Ready()
    {
        var window = GetWindow();
        window.FocusExited += CancelCameraInput;
        try
        {
            var args = OS.GetCmdlineUserArgs();
            string? automationSocket = WarfareMcpHost.SocketPath(args);
            string? mapPath = args.SingleOrDefault(arg => arg.StartsWith("--map=", StringComparison.Ordinal))?[6..];
            bool reportMap = args.Contains("--verify-map");
            FogMode? requestedFog = args.SingleOrDefault(a => a.StartsWith("--fog=", StringComparison.Ordinal)) switch
            {
                null => null,
                "--fog=hidden" => FogMode.Hidden,
                "--fog=explored" => FogMode.Explored,
                "--fog=visible" => FogMode.Visible,
                _ => throw new ArgumentException("Expected --fog=hidden, --fog=explored or --fog=visible.")
            };
            if (reportMap && mapPath is null) throw new ArgumentException("--verify-map requires --map=...scenemap.json.");
            bool verifyTurrets = args.Contains("--verify-turrets");
            bool verifyDrive = args.Contains("--verify-drive");
            bool driveLab = verifyDrive || args.Contains("--drive-lab");
            _verify = !driveLab && args.Contains("--verify");
            _verifyBase = !driveLab && !_verify && args.Contains("--verify-base");
            _verifyAi = args.Contains("--verify-ai");
            bool aiMatch = _verifyAi || args.Contains("--skirmish-ai");
            _ridgeCombat = !driveLab && !_verify && !_verifyBase && args.Contains("--ridge-combat");
            bool damageLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && args.Contains("--damage-lab");
            bool wreckLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && !damageLab && args.Contains("--wreck-lab");
            bool destructionLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && !damageLab && !wreckLab && args.Contains("--destruction-lab");
            bool firingLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && !damageLab && !wreckLab && !destructionLab &&
                args.Contains("--firing-lab");
            bool rocketLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && !damageLab && !wreckLab && !destructionLab &&
                !firingLab && (args.Contains("--rocket-lab") || args.Contains("--interception-lab") || args.Contains("--drop-lab") || args.Contains("--air-strike-lab"));
            bool interceptionLab = rocketLab && args.Contains("--interception-lab");
            bool dropLab = rocketLab && !interceptionLab && args.Contains("--drop-lab");
            bool airStrikeLab = rocketLab && !interceptionLab && !dropLab && args.Contains("--air-strike-lab");
            _gunnerLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && !damageLab && !wreckLab &&
                !destructionLab && !firingLab && !rocketLab && (args.Contains("--gunner-lab") || args.Contains("--turret-lab") || verifyTurrets);
            bool turretLab = _gunnerLab && (args.Contains("--turret-lab") || verifyTurrets);
            if (mapPath is not null && (driveLab || _verify || _verifyBase || _ridgeCombat || damageLab || wreckLab ||
                destructionLab || firingLab || rocketLab || _gunnerLab || args.Contains("--terrain-lab")))
                throw new ArgumentException("--map cannot be combined with a built-in scenario.");
            bool baseMatch = !driveLab && (_verifyBase || !_verify && !_ridgeCombat && !damageLab && !wreckLab && !destructionLab && !firingLab && !rocketLab &&
                !_gunnerLab && !args.Contains("--terrain-lab"));
            if (automationSocket is not null && (!baseMatch || reportMap || _verifyBase || _verifyAi))
                throw new ArgumentException("Warfare-MCP requires a playable local match.");
            _warfareEmbedded = automationSocket is not null && DisplayServer.GetName() == "embedded";
            if (aiMatch && (!baseMatch || reportMap || _verifyBase))
                throw new ArgumentException("Skirmish AI requires a base match.");
            var bundle = mapPath is null ? null : SceneMapBundle.Read(Sandbox3DMap.Read(mapPath));
            var manifest = baseMatch ? Sandbox3DMap.LoadManifest(bundle?.Mod ?? Sandbox3DMap.ManifestPath) : null;
            var game = manifest is null ? null : Sandbox3DMap.BuildGame(manifest);
            var projection = bundle?.LoadMap(mapPath!, Sandbox3DMap.Read, game!.Catalog);
            if (baseMatch && projection is null)
                _baseMatch = BaseMatchScenario.Watershed(game!, manifest!, aiMatch, _verifyBase);
            var catalog = _orderCatalog = projection?.Map.Catalog ?? _baseMatch?.Map.Catalog ?? LoadScenarioCatalog();
            var drive = driveLab ? new DriveScenario(catalog) : null;
            var wreckGrid = wreckLab || _verify ? new DriveScenario(catalog).Grid : null;
            var ground = GetNode<MeshInstance3D>("Ground");
            OpenRtsMap? mapScene = null;
            ShaderMaterial? grass = null;
            if (projection is not null)
            {
                var map = projection.Map;
                mapScene = Sandbox3DMap.Instantiate(bundle!, map);
                if (mapScene.FindChildren("*", "WorldEnvironment", owned: false).Count > 0)
                    GetNode<WorldEnvironment>("Environment").Environment = null;
                if (mapScene.FindChildren("*", "DirectionalLight3D", owned: false).Count > 0)
                    GetNode<DirectionalLight3D>("Sun").Visible = false;
                AddChild(mapScene);
                _baseMatch = Sandbox3DMap.LoadScenario(game!, projection, mapPath!, mapScene, aiMatch);
                if (mapScene is Sandbox3DMapRoot { Vegetation: not null }) _clearings = new();
                _terrain = Sandbox3DMap.CreateTerrain(map, mapScene, ground, out grass, out _perimeter, _clearings);
                // Map reports compare with the unfiltered headless simulation.
                if (reportMap || mapScene is not Sandbox3DMapRoot { ShowMatchSetup: true })
                    _baseMatch.Visibility = FogMode.Visible;
            }
            else if (!baseMatch && drive is null) _scenario = new(catalog);
            bool? downhill = args.SingleOrDefault(a => a.StartsWith("--fog-rules=", StringComparison.Ordinal)) switch
            {
                null => null,
                "--fog-rules=standard" => true,
                "--fog-rules=realistic" => false,
                _ => throw new ArgumentException("Expected --fog-rules=standard or --fog-rules=realistic.")
            };
            if (requestedFog.HasValue || downhill.HasValue)
            {
                if (_baseMatch is null || reportMap || _verifyBase || _verifyAi)
                    throw new ArgumentException("Fog options require a playable match.");
                _baseMatch.Visibility = requestedFog ?? FogMode.Hidden;
                _baseMatch.DownhillVision = downhill ?? true;
            }
            if (_restore is { } saved) _baseMatch = saved.Scenario;
            var grid = drive?.Grid ?? _baseMatch?.Grid ?? (wreckLab ? wreckGrid! : destructionLab ? _scenario.DestructionGrid :
                firingLab || _gunnerLab ? _scenario.FiringGrid : rocketLab ? _scenario.RocketGrid : _ridgeCombat ? _scenario.RidgeGrid : _scenario.Grid);
            _mapSize = new(grid.Width, grid.Height);
            _rangeGrid = grid;
            _ranges = new(pose => _actors[pose.Id].Node.Position);
            _ranges.LoadDefaults((manifest?.Settings ?? GameSettings.Load([ReadContent("res://content/map-settings.yaml")])).SensorRanges);
            if (mapScene is null) _terrain = new(grid);
            else ground.MaterialOverride = null;
            if (mapScene?.DrawCompiledTerrain != false) ground.Mesh = _terrain.Mesh;
            if (_perimeter.Length > 0)
                _boundaryMaterial = ground.GetActiveMaterial(0) as ShaderMaterial;
            if (_baseMatch?.HasLocalFog == true)
            {
                // Authored terrain shares its material across the ground, rock faces and scree.
                if (ground.Mesh is null) throw new InvalidOperationException("Match visibility requires compiled terrain.");
                _fogView = new(drawPlane: false, clipCircles: true);
                if (ground.GetActiveMaterial(0) is ShaderMaterial material)
                {
                    _fogView.UseSurfaceFog(material);
                    if (grass is not null) _fogView.UseSurfaceFog(grass);
                    material.SetShaderParameter("map_size", _mapSize);
                }
                else _fogView.UseTerrainSurface(_terrain);
                AddChild(_fogView.Node);
            }
            if (_baseMatch is not null)
            {
                _clearings ??= new();
                _foundations = new(grid, ground, _fogView);
            }
            if (driveLab || wreckLab) AddDriveWater();
            if (_ridgeCombat) AddWaterPlane(new(TerrainScenario.PondWidth, TerrainScenario.PondDepth), Display(_scenario.RidgePondCenter));
            var effects = EffectCatalog.Load(manifest?.Effects ?? [ReadContent("res://effects.yaml")]);
            var scenes = new ActorScenes();
            _models = catalog.Units.Select((type, index) => LoadModel(type, catalog.Presentations[index], effects, scenes)).ToArray();

            if (_verify || _verifyBase) VerifyActorDimensions(catalog);

            _camera = GetNode<Camera3D>("Camera");
            if ((_verify || _verifyBase || _verifyAi) && DisplayServer.GetName() == "headless")
                window.Size = new(ProjectSettings.GetSetting("display/window/size/viewport_width").AsInt32(),
                    ProjectSettings.GetSetting("display/window/size/viewport_height").AsInt32());
            _cameraFocus = PlanarCamera.GroundPoint(_camera, ViewRect.GetCenter())!.Value;
            _cameraDistance = _baseCameraDistance = _camera.Position.DistanceTo(_cameraFocus);
            if (driveLab)
            {
                _cameraFocus = new(DriveScenario.Width / 2f, 0, DriveScenario.Depth / 2f);
                PositionCamera();
            }
            if (_ridgeCombat)
            {
                _cameraFocus = new(34.5f, 2.25f, 10.5f);
                _cameraDistance *= 0.65f;
                PositionCamera();
            }
            if (damageLab)
            {
                _cameraFocus = new(8, 0.6f, 6);
                _cameraDistance *= 0.68f;
                PositionCamera();
            }
            if (wreckLab)
            {
                _cameraFocus = new(17, 0.6f, 12);
                _cameraDistance *= 0.78f;
                PositionCamera();
            }
            if (destructionLab)
            {
                _cameraFocus = new(12.5f, 0.9f, 9.5f);
                _cameraDistance *= 0.72f;
                PositionCamera();
            }
            if (_gunnerLab)
            {
                _cameraFocus = turretLab ? new(10, 0.85f, 10.1f) : new(9, 0.4f, 7.8f);
                _minimumCameraDistance = turretLab ? 3 : 4;
                _cameraDistance = turretLab ? 5.6f : 6;
                _camera.RotationDegrees = new(turretLab ? -24 : -36, turretLab ? 180 : 149, 0);
                PositionCamera();
            }
            if (firingLab)
            {
                _cameraFocus = new(8.7f, 0.6f, 8.0f);
                _cameraDistance *= 0.58f;
                PositionCamera();
            }
            if (rocketLab)
            {
                _cameraFocus = airStrikeLab ? new(13, 2.6f, 9) : dropLab ? new(13, 1.9f, 12) : new(12.5f, 1.4f, 9.5f);
                _cameraDistance *= airStrikeLab ? 0.58f : dropLab ? 0.40f : 0.84f;
                if (airStrikeLab) _camera.RotationDegrees = new(-31, 115, 0);
                if (dropLab) _camera.RotationDegrees = new(-35, 65, 0);
                PositionCamera();
            }
            _selectionMesh = RingMesh(new Color("#84efb9"));
            AddChild(_animatedScene);
            _riggerBeams = new(_animatedScene);
            CreateCombatEffects(catalog, effects);
            if (DisplayServer.GetName() != "headless")
            {
                _combatAudio = new(catalog, (unit, mount) => _weaponEffects[unit][mount].Style);
                _animatedScene.AddChild(_combatAudio.Node);
            }
            if (_ridgeCombat)
                AddChild(new MeshInstance3D
                {
                    Mesh = RingMesh(new Color("#ffe184")),
                    Position = Display(_scenario.RidgeTarget) + Vector3.Up * 0.06f,
                    Quaternion = new Quaternion(Vector3.Up, _terrain.NormalAt(_scenario.RidgeTarget)),
                    Scale = new(1, 0.4f, 1)
                });

            var layer = new CanvasLayer();
            AddChild(layer);
            _overlay = new RtsOverlay { Name = "CommandCursor", ShowCursor = false, TeamColor = TerminalStyle.TeamColor };
            if (_baseMatch?.HasLocalFog == true)
                _overlay.RadarAtlas = HudTiles.RadarAtlas();
            layer.AddChild(_overlay.WorldAnnotations);
            _overlay.WorldAnnotations.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            var cursorLayer = new CanvasLayer { Layer = 20 };
            AddChild(cursorLayer);
            cursorLayer.AddChild(_overlay);
            var hints = new Label
            {
                Position = new Vector2(16, 12),
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Text = "ЛКМ / рамка — выбор    ПКМ — движение или атака    Shift — очередь\n" +
                    "Стрелки / СКМ — обзор    Shift+СКМ — вращение и наклон    Колесо — масштаб    Пробел — к выбору\n" +
                    (_ridgeCombat ? "F + ЛКМ по жёлтой метке — огонь по точке    S — прекратить огонь" :
                        "M — цель движения    S / H — стоп / удерживать    Ctrl+1–9 — сохранить группу")
            };
            if (baseMatch)
                hints.Text = "СКМ — сдвиг    Shift+СКМ — вращение    Колесо — масштаб    Ctrl+1–9 — сохранить группу";
            if (wreckLab || destructionLab)
                hints.Text = "Техника уничтожается автоматически\nСКМ — сдвиг    Shift+СКМ — вращение    Колесо — масштаб";
            if (firingLab)
                hints.Text = "БТР, танк и САУ стреляют по очереди\nСКМ — сдвиг    Shift+СКМ — вращение    Колесо — масштаб";
            if (_gunnerLab)
                hints.Text = "Пулемётчик и огнемётчик    Бег и стрельба\n" +
                    "Shift+СКМ — вращение    F + ЛКМ — огонь по точке    S — стоп";
            if (turretLab)
                hints.Text = "Экзобойцы    Слева — «Пика», справа — улучшение до «Бастиона»\nF + ЛКМ — огонь по точке    S — стоп";
            if (rocketLab)
                hints.Text = (airStrikeLab ? "Подвески авиации и атака штурмовика A-10" : dropLab ? "Сброс бомб с самолёта и гранат с дрона" :
                    interceptionLab ? "ПВО перехватывает крылатую и баллистическую ракеты" :
                    "Ракетчик, РСЗО, крылатая и баллистическая ракеты стартуют по очереди") +
                    "\nСКМ — сдвиг    Shift+СКМ — вращение    Колесо — масштаб";
            hints.AddThemeConstantOverride("outline_size", 5);
            hints.AddThemeColorOverride("font_outline_color", new Color("#141c1d"));
            hints.Visible = !baseMatch;
            layer.AddChild(hints);
            _status = new Label { Position = new Vector2(16, baseMatch ? 37 : 80), MouseFilter = Control.MouseFilterEnum.Ignore };
            _status.AddThemeConstantOverride("outline_size", 5);
            _status.AddThemeColorOverride("font_outline_color", new Color("#141c1d"));
            _status.Visible = !baseMatch;
            layer.AddChild(_status);

            LoadSettings();
            CreateMatchMenu(layer);
            if (_baseMatch is not null)
            {
                CreateBaseHud(layer, catalog);
                FocusBase((mapScene as Sandbox3DMapRoot)?.OpeningFocus?.GlobalPosition);
            }
            if (_verifyBase)
            {
                VerifyMatchVisibility();
                // The HUD test approaches a lower lookout from behind the ridge.
                _baseMatch!.DownhillVision = false;
            }
            if (_verifyAi && mapScene is not null)
            {
                if (_baseMatch!.MapName != "stone-gates") throw new ArgumentException("No AI verification for this map.");
                VerifyMatchVisibility();
                VerifyStoneGates();
            }
            if (reportMap)
            {
                var prepared = PrepareMap();
                if (prepared.Recipe.MapId == "river-bend") VerifyRiverBend(prepared);
                using var world = prepared.CreateWorld();
                for (int tick = 0; tick < 8; tick++) world.Step();
                GD.Print("OPENRTS_SIMULATION:" + JsonSerializer.Serialize(world.Report()));
                GetTree().Quit();
                return;
            }
            if (verifyTurrets && turretLab)
            {
                VerifyTurretOperators();
                GetTree().Quit();
                return;
            }
            if (_verify)
            {
                VerifyTurretOperators();
                VerifyMixedRelief(catalog);
                VerifyQueuedTerrainGroup();
                VerifyRidgeCombat();
                VerifyMovingTurret(catalog, "tank", canFireWhileMoving: true);
                VerifyMovingTurret(catalog, "ridge-howitzer", canFireWhileMoving: false);
                VerifyBattleDamage();
                VerifyVehicleWrecks(wreckGrid!);
                VerifyDestruction();
                VerifyModelBreakaways(catalog, wreckGrid!);
                VerifySmallArms(catalog, "rifleman", 3);
                VerifySmallArms(catalog, "sniper", 1);
                VerifyGunners();
                VerifyFiringCharacters();
                VerifyRocketCharacters();
                VerifyInterceptions();
                VerifyDrops();
                VerifyAirStrike();
            }
            if (_verifyBase)
            {
                VerifySmallArms(catalog, "match-rifleman", 3);
                VerifySmallArms(catalog, "match-sniper", 1);
                RiggerVerification.Check(catalog, "match-rigger", "site-power-plant", _animatedScene, (poses, channels, tick, rate) =>
                {
                    UpdateActors(poses, channels, 0, tick, rate);
                    var visual = _riggers.Single().Visual;
                    return ((AnimationPlayer)visual.FindChild("AnimationPlayer", owned: false)).CurrentAnimation;
                });
                UpdateActors([], [], 0, 0, 25);
            }
            if (verifyDrive)
            {
                VerifyDrive(drive!);
                GetTree().Quit();
                return;
            }
            Func<SimulationWorld> ScenarioFactory() => drive is not null ? () => drive.CreateWorld() :
                _ridgeCombat ? _scenario.CreateRidgeWorld : damageLab ? _scenario.CreateDamageWorld :
                wreckLab ? () => _scenario.CreateWreckWorld(wreckGrid!) : destructionLab ? _scenario.CreateDestructionWorld :
                turretLab ? _scenario.CreateTurretWorld : _gunnerLab ? _scenario.CreateHeavyInfantryWorld : firingLab ? _scenario.CreateFiringWorld : interceptionLab ? _scenario.CreateInterceptionWorld :
                airStrikeLab ? _scenario.CreateAirStrikeWorld : dropLab ? _scenario.CreateDropWorld : rocketLab ? _scenario.CreateRocketWorld : _scenario.CreateWorld;
            var scripted = turretLab ? TerrainScenario.TurretCommands : _gunnerLab ? TerrainScenario.HeavyInfantryCommands : damageLab ? _scenario.DamagePatrol : wreckLab ? TerrainScenario.WreckCommands :
                destructionLab ? TerrainScenario.DestructionCommands : firingLab ? TerrainScenario.FiringCommands :
                airStrikeLab ? TerrainScenario.AirStrikeCommands :
                interceptionLab ? TerrainScenario.InterceptionCommands : dropLab ? TerrainScenario.DropCommands :
                rocketLab ? TerrainScenario.RocketCommands : null;
            if (_restore == null && _fogView is not null && requestedFog is null && downhill is null && !_verifyBase && !_verifyAi && automationSocket is null && DisplayServer.GetName() != "headless" &&
                !args.Contains("--colored-radar") && !args.Contains("--standard-radar"))
                ShowMatchSetup(_baseMatch!, StartSession);
            else
            {
                if (_restore == null && _baseMatch is not null) _baseMatch.ColoredRadar = args.Contains("--colored-radar");
                StartSession();
            }
            if (automationSocket is not null) _warfareMcp = new(automationSocket, RegisterWarfareTools());

            PreparedMatch PrepareMap()
            {
                var prepared = _restore?.Session.Match ?? _baseMatch!.Prepare();
                if (prepared.Placement.Bridges.Count > 0) BuildBridges(prepared.Placement);
                return prepared;
            }

            void StartSession()
            {
                bool aim = _models.Any(model => model.Barrel is not null);
                if (_baseMatch is not null)
                {
                    _preparedMatch = PrepareMap();
                    var local = _restore?.Session ?? _preparedMatch.StartLocal(new(StartPaused: _verifyBase || _verifyAi, ProjectLaunchAim: aim));
                    _session = local;
                    _restore = null;
                    _opponent = local.Bots.SingleOrDefault();
                    if (!_verifyBase && !_verifyAi)
                        _saves = new(this, () => _session as LocalMatchSession, RestoreLocal);
                }
                else
                    _session = new SimulationSession(ScenarioFactory(), scriptedCommands: scripted, startPaused: _verify,
                        projectLaunchAim: aim);
                UpdateStatus();
            }

            UnitCatalog LoadScenarioCatalog()
            {
                var terrain = LocomotionCatalog.Load([ReadContent("res://terrain.yaml")]);
                const string armorPath = "res://armor.yaml";
                var armor = Godot.FileAccess.FileExists(armorPath) ? ArmorCatalog.Load([ReadContent(armorPath)]) : null;
                var weapons = new List<ContentSource> { ReadContent("res://weapons.yaml") };
                var units = new List<ContentSource> { ReadContent("res://units.yaml") };
                if (destructionLab || _verify)
                {
                    weapons.Add(ReadContent("res://destruction-lab-weapons.yaml"));
                    units.Add(ReadContent("res://destruction-lab-units.yaml"));
                }
                if (rocketLab || _verify)
                {
                    weapons.Add(ReadContent("res://rocket-lab-weapons.yaml"));
                    units.Add(ReadContent("res://rocket-lab-units.yaml"));
                }
                if (driveLab || wreckLab || _verify) units.Add(ReadContent("res://drive-ships.yaml"));
                return UnitCatalog.Load(units, terrain, WeaponCatalog.Load(weapons, armor), armor);
            }
        }
        catch (Exception error) { Fail(error); }
    }

    private static ContentSource ReadContent(string path) => Sandbox3DMap.Read(path);

    public override void _Process(double delta)
    {
        if (_session is null) return;
        try
        {
            if (_session.Completion.IsCompleted) _session.Completion.GetAwaiter().GetResult();
            if (_warfarePresentedTick >= 0) _warfareMcp?.Process();
            if (MenuOpen) return;
            bool verifying = _verify || _verifyBase || _verifyAi;
            if (!verifying && !_warfareEmbedded) PanCamera(delta);
            using var frame = _session.Frames.AcquireLatest(ObservationViewer);
            if (frame is null) return;
            _saves?.Update(frame.Tick);

            float alpha = verifying ? 1 : RenderAlpha(frame, Stopwatch.GetTimestamp());
            _combatAudio?.BeginFrame(_camera, ViewRect, frame.Tick, frame.TickRate);
            while (_session.TryReadEvent(out var e))
            {
                if (_foundations is not null && e.Kind == WorldEventKind.Destroyed &&
                    (uint)e.UnitType < _models.Length && _models[e.UnitType].Building is not null)
                    _foundations.Destroy(e, _orderCatalog.Units[e.UnitType], _models[e.UnitType].GroundBounds(e), _models[e.UnitType].Slab);
                if (frame.Viewer != 0)
                {
                    if (e.ForViewer(frame.Viewer) is not { } filtered) continue;
                    e = filtered;
                }
                _combatAudio?.Accept(e);
                AcceptFiringEvent(e);
                _battleDamage.Accept(e);
                if (_baseMatch is not null) _baseNoticeEvents.Add(e);
            }
            _combatAudio?.FinishFrame(frame.Projectiles, frame.Poses, frame.Weapons);
            PresentObservation(frame, alpha, delta);
            if (_warfareMcp is not null) _warfarePresentedTick = frame.Tick;
            if (!verifying && !_warfareEmbedded)
            {
                UpdateCommandCursor(delta);
                if (_overlay.ShowCursor) AddTargetArea();
            }
            if (_verify) VerifyControls(frame);
            if (_verifyBase) VerifyBaseMatch(frame);
            if (_verifyAi && _preparedMatch?.Recipe.MapId == "stone-gates") VerifyStoneSession(frame, _preparedMatch);
            else if (_verifyAi) VerifyAiMatch(frame);
        }
        catch (Exception error) { Fail(error); }
    }

    private void PresentObservation(FrameExchange.FrameLease frame, float alpha, double delta = 0)
    {
        _fogView?.Apply(frame, _fogStyle, delta);
        _battleDamage.Apply(frame, alpha, _camera.Basis.Z);
        if (_bridgeViews.Count > 0) _bridgeGrid = frame.Grid;
        UpdateActors(frame.Poses, frame.Weapons, alpha, frame.Tick, frame.TickRate);
        UpdateWreckModels();
        foreach (var e in _baseNoticeEvents) UpdateBaseNotice(e);
        _baseNoticeEvents.Clear();
        UpdateFiringEffects(frame, alpha);
        if (_baseMatch is not null) UpdateBaseHud(frame);
        if (_clearings is { } clearings)
        {
            // Only confirmed local projects and models presented to this observer.
            foreach (var project in _projects)
                clearings.Include(_orderCatalog.Units[project.UnitType], project.Position, project.QuarterTurns);
            foreach (var contact in _identifiedInView)
                if (contact.Knowledge is { Class: ContactClass.Building, UnitType: int type } known &&
                    _radarModels.TryGetValue(KeyFor(known, type), out var visual))
                    clearings.Include(_orderCatalog.Units[type], known.Position, contact.QuarterTurns,
                        _models[type].Geometry(visual).GroundBounds(visual));
            _foundations?.Observe(frame);
            clearings.Apply(_foundations);
        }
        UpdateOrderLines(frame);
        UpdateWorldAnnotations(frame);
    }

    private static float RenderAlpha(FrameExchange.FrameLease frame, long now) =>
        (float)Math.Clamp(Stopwatch.GetElapsedTime(frame.Timestamp, now).TotalSeconds * frame.TickRate, 0, 1);

    private void SubmitCommand(WorldCommand command) => _session!.SubmitForPlayer(_player, command);

    private void SubmitCommand(CommandKind kind, WorldPosition position = default, EntityId entity = default, uint owner = 0,
        EntityId targetEntity = default, EntitySet? recipients = null, bool queued = false, string? action = null,
        int amount = 1, bool repeat = false, bool enabled = false, long taskId = 0, int quarterTurns = 0) =>
        SubmitCommand(new WorldCommand(0, 0, 0, kind, entity, position, Owner: owner, TargetEntity: targetEntity,
            Recipients: recipients, Queued: queued, Action: action, Amount: amount, Repeat: repeat, Enabled: enabled, TaskId: taskId)
            { QuarterTurns = quarterTurns });

    // Only the mine uses orange trim in place of a dedicated team surface.
    private void PaintModel(Node3D model, Color color)
    {
        _paint.Apply(model, color, model.SceneFilePath == "res://assets/infrastructure/mine.glb" ? "Recovery orange" : null);
    }

    private void UpdateActors(ReadOnlySpan<EntityPose> poses, ReadOnlySpan<WeaponPose> weapons, float alpha, long tick, int tickRate)
    {
        _displayed.Clear();
        _riggers.Clear();
        _transport.Clear();
        bool selectionChanged = false;
        foreach (var pose in poses)
        {
            if (pose.Transit.Active) continue;
            if (_bridgeViews.TryGetValue(pose.Id, out var span))
            {
                // Fog may hide the anchor's health. The live deck determines passability.
                bool closed = _bridgeGrid is { } grid && grid.IsBlocked(grid.Index(new(span.Deck.X, span.Deck.Y)));
                bool damaged = pose.Health > 0 && pose.Health <= _orderCatalog.Units[pose.UnitType].MaxHealth / 2;
                span.Show(closed ? 2 : damaged ? 1 : 0);
                continue;
            }
            if (pose.Carrier != default)
            {
                _transport.Add(pose, _orderCatalog.Units[pose.UnitType]);
                continue;
            }
            _displayed.Add(pose.Id);
            if (pose.Presentation.Owner != _player && _selection.Contains(pose.Id)) selectionChanged = true;
            var model = _models[pose.UnitType].ForPose(pose, _orderCatalog.Units[pose.UnitType].MaxHealth);
            _actors.TryGetValue(pose.Id, out var actor);
            if (actor is not null && !ReferenceEquals(actor.Model, model))
            {
                actor.Node.Hide();
                actor.Node.QueueFree();
                _actors.Remove(pose.Id);
                actor = null;
            }
            uint? previousOwner = actor?.Owner;
            if (actor is null)
            {
                actor = new ActorView(model, pose.UnitType);
                _animatedScene.AddChild(actor.Node);
                _actors.Add(pose.Id, actor);
            }
            var weapon = model.ActiveChannel(pose, weapons);
            bool packChanged = model.Packs is not null && actor.Pose.Upgrade.Completed != pose.Upgrade.Completed;
            bool usesReleasePose = model.Barrel is not null || model.TurretMount?.Weapon is { Projectile: ProjectileKind.Missile, TrackRadar: true };
            WorldEvent? barrelShot = usesReleasePose && _barrelShots.TryGetValue(pose.Id, out var shot) ? shot : null;
            actor.Apply(pose, alpha, _terrain, tick, weapon, tickRate, barrelShot);
            if (actor.Rigger is not null) _riggers.Add(actor);
            if (_clearings != null && actor.IsBuilding)
                _clearings.Include(_orderCatalog.Units[pose.UnitType], pose.Current, pose.QuarterTurns,
                    model.Geometry(actor.Visual).GroundBounds(actor.Visual), completed: !pose.Construction.Active);
            if (_battleDamage.Supports(pose.UnitType)) actor.ApplyHit(_battleDamage.HitPulse(pose.Id));
            if (previousOwner != actor.Owner || packChanged)
            {
                PaintModel(actor.Visual, TerminalStyle.TeamColor(actor.Owner));
                UpdateMarker(pose.Id, actor);
            }
        }
        UpdateRiggers(weapons, tick, alpha, tickRate);
        _barrelShots.Clear();
        _removed.Clear();
        foreach (var (id, actor) in _actors)
            if (!_displayed.Contains(id))
            {
                if (_battleDamage.Wrecks.TryGetValue(id, out var wreck) && !_wreckModels.ContainsKey(id))
                    CreateWreckModel(wreck, actor);
                actor.Node.Hide();
                actor.Node.QueueFree();
                _removed.Add(id);
            }
        foreach (var id in _removed) _actors.Remove(id);
        var revision = _selection.Revision;
        if (_removed.Count > 0 || selectionChanged) _selection.Prune(OwnsActor);
        if (_groundAction is UnitActionKind.UnloadAt or UnitActionKind.Enter && !CanIssueOrder(_groundAction.Value))
        {
            _groundAction = null;
            UpdateStatus();
        }
        else if (revision != _selection.Revision) UpdateStatus();
    }

    private void UpdateStatus()
    {
        _cursorRefresh = 0;
        foreach (var (id, view) in _actors) UpdateMarker(id, view);
        _status.Text = _groundAction switch
        {
            _ when _placement is { } site => $"{_baseCatalog.Presentations[site.UnitType].Name} · ЛКМ — разместить · тяните ЛКМ или [ / ] — поворот",
            _ when _armedAbility is { } ability => $"{ActionHint(ability)} · ЛКМ · Esc отмена",
            UnitActionKind.Enter => "ЛКМ по БТР или зданию — занять свободные места",
            UnitActionKind.UnloadAt => "ЛКМ — указать точку высадки · Shift — в очередь",
            UnitActionKind.Attack => "Укажите цель атаки (ЛКМ)",
            UnitActionKind.Move => HasRallyProducer() ? "Укажите точку сбора (ЛКМ)" : "Укажите цель движения (ЛКМ)",
            UnitActionKind.AttackMove => "ЛКМ по врагу — атаковать, по земле — движение с боем",
            UnitActionKind.Patrol => "Укажите точку патруля (ЛКМ, Shift — очередь)",
            UnitActionKind.Defend => "Укажите точку или объект для охраны (ЛКМ, Shift — очередь)",
            UnitActionKind.ForceFire => "Укажите точку обстрела (ЛКМ)",
            _ => _baseMatch is null ? $"Выбрано: {_selection.Count}" : ""
        };
    }

    private void UpdateMarker(EntityId id, ActorView view)
    {
        view.SetMarker(_selectionMesh, _selection.Contains(id));
    }

    public override void _ExitTree()
    {
        _warfareMcp?.Dispose();
        GetWindow().FocusExited -= CancelCameraInput;
        if (_overlay is { ShowCursor: true }) Input.MouseMode = Input.MouseModeEnum.Visible;
        _restore?.Session.Dispose();
        _session?.Dispose();
        _session = null;
    }

    private void Fail(Exception error)
    {
        GD.PushError(error.ToString());
        _failed = true;
        SetProcess(false);
        GetTree().Quit(1);
    }
}
