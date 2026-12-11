using System.Diagnostics;
using OpenWarfareRTS.Godot.Rendering;
using Godot;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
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
    private TerrainScenario _scenario = null!;
    private TerrainSurface _terrain = null!;
    private ActorModel[] _models = [];
    private Camera3D _camera = null!;
    private RtsOverlay _overlay = null!;
    private Label _status = null!;
    private Mesh _selectionMesh = null!, _targetMesh = null!, _blueMesh = null!;
    private Vector3 _cameraFocus;
    private float _cameraDistance, _baseCameraDistance;
    private bool _verify, _ridgeCombat, _failed;
    private bool _verifyBase;
    private uint _player = 1;
    private Vector2 _mapSize;
    private Rect2 ViewRect => GetViewport().GetVisibleRect();

    public override void _Ready()
    {
        var window = GetWindow();
        window.FocusExited += CancelCameraInput;
        try
        {
            var args = OS.GetCmdlineUserArgs();
            bool verifyDrive = args.Contains("--verify-drive");
            bool driveLab = verifyDrive || args.Contains("--drive-lab");
            _verify = !driveLab && args.Contains("--verify");
            _verifyBase = !driveLab && !_verify && args.Contains("--verify-base");
            _ridgeCombat = !driveLab && !_verify && !_verifyBase && args.Contains("--ridge-combat");
            bool damageLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && args.Contains("--damage-lab");
            bool wreckLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && !damageLab && args.Contains("--wreck-lab");
            bool destructionLab = !driveLab && !_verify && !_verifyBase && !_ridgeCombat && !damageLab && !wreckLab && args.Contains("--destruction-lab");
            var terrain = LocomotionCatalog.Load([ReadContent("res://terrain.yaml")]);
            const string armorPath = "res://armor.yaml";
            var armor = Godot.FileAccess.FileExists(armorPath) ? ArmorCatalog.Load([ReadContent(armorPath)]) : null;
            var weaponSources = new List<ContentSource> { ReadContent("res://weapons.yaml") };
            if (destructionLab || _verify) weaponSources.Add(ReadContent("res://destruction-lab-weapons.yaml"));
            var weapons = WeaponCatalog.Load(weaponSources, armor);
            bool baseMatch = !driveLab && (_verifyBase || !_verify && !_ridgeCombat && !damageLab && !wreckLab && !destructionLab &&
                !args.Contains("--terrain-lab"));
            var unitSources = new List<ContentSource> { ReadContent("res://units.yaml") };
            if (destructionLab || _verify) unitSources.Add(ReadContent("res://destruction-lab-units.yaml"));
            if (baseMatch) unitSources.Add(ReadContent("res://base-match-units.yaml"));
            if (driveLab || wreckLab || _verify) unitSources.Add(ReadContent("res://drive-ships.yaml"));
            var catalog = _orderCatalog = UnitCatalog.Load(unitSources, terrain, weapons, armor);
            var drive = driveLab ? new DriveScenario(catalog) : null;
            var wreckGrid = wreckLab || _verify ? new DriveScenario(catalog).Grid : null;
            if (baseMatch) _baseMatch = new(catalog);
            else if (drive is null) _scenario = new(catalog);
            var grid = drive?.Grid ?? _baseMatch?.Grid ?? (wreckLab ? wreckGrid! : destructionLab ? _scenario.DestructionGrid :
                _ridgeCombat ? _scenario.RidgeGrid : _scenario.Grid);
            _mapSize = new(grid.Width, grid.Height);
            _terrain = new(grid);
            GetNode<MeshInstance3D>("Ground").Mesh = _terrain.Mesh;
            if (driveLab || wreckLab) AddDriveWater();
            if (_ridgeCombat) AddWaterPlane(new(TerrainScenario.PondWidth, TerrainScenario.PondDepth), Display(_scenario.RidgePondCenter));
            _models = catalog.Units.Select((type, index) => LoadModel(type, catalog.Presentations[index].Name)).ToArray();

            _camera = GetNode<Camera3D>("Camera");
            if ((_verify || _verifyBase) && DisplayServer.GetName() == "headless")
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
            _selectionMesh = RingMesh(new Color("#84efb9"));
            _targetMesh = RingMesh(new Color("#f28b77"));
            _blueMesh = RingMesh(new Color("#80bbff"));
            CreateCombatEffects(catalog, EffectCatalog.Load([ReadContent("res://effects.yaml")]));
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
            _overlay = new RtsOverlay { Name = "CommandCursor", ShowCursor = false };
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
            hints.AddThemeConstantOverride("outline_size", 5);
            hints.AddThemeColorOverride("font_outline_color", new Color("#141c1d"));
            layer.AddChild(hints);
            _status = new Label { Position = new Vector2(16, baseMatch ? 37 : 80), MouseFilter = Control.MouseFilterEnum.Ignore };
            _status.AddThemeConstantOverride("outline_size", 5);
            _status.AddThemeColorOverride("font_outline_color", new Color("#141c1d"));
            layer.AddChild(_status);

            if (_baseMatch is not null)
            {
                CreateBaseHud(layer, catalog);
                FocusBase();
            }
            CreateOrderLineSettings(layer);
            if (_verify)
            {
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
            }
            if (verifyDrive)
            {
                VerifyDrive(drive!);
                GetTree().Quit();
                return;
            }
            Func<SimulationWorld> createWorld = drive is not null ? () => drive.CreateWorld() : _baseMatch is not null ? _baseMatch.CreateWorld :
                _ridgeCombat ? _scenario.CreateRidgeWorld : damageLab ? _scenario.CreateDamageWorld :
                wreckLab ? () => _scenario.CreateWreckWorld(wreckGrid!) : destructionLab ? _scenario.CreateDestructionWorld : _scenario.CreateWorld;
            var scripted = damageLab ? _scenario.DamagePatrol : wreckLab ? TerrainScenario.WreckCommands :
                destructionLab ? TerrainScenario.DestructionCommands : null;
            _session = new SimulationSession(createWorld, scriptedCommands: scripted, startPaused: _verify || _verifyBase,
                projectLaunchAim: _models.Any(model => model.Barrel is not null));
            UpdateStatus();
        }
        catch (Exception error) { Fail(error); }
    }

    private static ContentSource ReadContent(string path)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        if (file is null) throw new IOException($"Cannot open {path}: {Godot.FileAccess.GetOpenError()}");
        return new(path, file.GetAsText());
    }

    public override void _Process(double delta)
    {
        if (_session is null) return;
        try
        {
            if (_session.Completion.IsCompleted) _session.Completion.GetAwaiter().GetResult();
            if (!_verify && !_verifyBase) PanCamera(delta);
            using var frame = _session.Frames.AcquireLatest(_ridgeCombat ? 1u : 0u);
            if (frame is null) return;

            float alpha = _verify || _verifyBase ? 1 : RenderAlpha(frame, Stopwatch.GetTimestamp());
            while (_session.TryReadEvent(out var e))
            {
                if (frame.Viewer != 0)
                {
                    if (e.ForViewer(frame.Viewer) is not { } filtered) continue;
                    e = filtered;
                }
                AcceptFiringEvent(e);
                _battleDamage.Accept(e);
                if (_baseMatch is not null) _baseNoticeEvents.Add(e);
            }
            _battleDamage.Apply(frame, alpha, _camera.Basis.Z);
            UpdateActors(frame.Poses, frame.Weapons, alpha, frame.Tick, frame.TickRate);
            UpdateWreckModels();
            foreach (var e in _baseNoticeEvents) UpdateBaseNotice(e);
            _baseNoticeEvents.Clear();
            UpdateFiringEffects(frame, alpha);
            if (_baseMatch is not null) UpdateBaseHud(frame);
            UpdateOrderLines(frame);
            if (!_verify && !_verifyBase) UpdateCommandCursor(delta);
            if (_verify) VerifyControls(frame);
            if (_verifyBase) VerifyBaseMatch(frame);
        }
        catch (Exception error) { Fail(error); }
    }

    private static float RenderAlpha(FrameExchange.FrameLease frame, long now) =>
        (float)Math.Clamp(Stopwatch.GetElapsedTime(frame.Timestamp, now).TotalSeconds * frame.TickRate, 0, 1);

    private void UpdateActors(ReadOnlySpan<EntityPose> poses, ReadOnlySpan<WeaponPose> weapons, float alpha, long tick, int tickRate)
    {
        _displayed.Clear();
        foreach (var pose in poses)
        {
            if (pose.Carrier.Value != 0) continue;
            _displayed.Add(pose.Id);
            _actors.TryGetValue(pose.Id, out var actor);
            uint? previousOwner = actor?.Owner;
            if (actor is null)
            {
                actor = new ActorView(_models[pose.UnitType], pose.UnitType);
                AddChild(actor.Node);
                _actors.Add(pose.Id, actor);
            }
            var weapon = pose.WeaponCount == 0 ? default : weapons[pose.WeaponOffset];
            WorldEvent? barrelShot = _models[pose.UnitType].Barrel is not null && _barrelShots.TryGetValue(pose.Id, out var shot) ? shot : null;
            actor.Apply(pose, alpha, _terrain, tick, weapon, tickRate, barrelShot);
            if (_battleDamage.Supports(pose.UnitType)) actor.ApplyHit(_battleDamage.HitPulse(pose.Id));
            if (previousOwner != actor.Owner) UpdateMarker(pose.Id, actor);
        }
        _barrelShots.Clear();
        _removed.Clear();
        foreach (var (id, actor) in _actors)
            if (!_displayed.Contains(id))
            {
                if (_battleDamage.Wrecks.TryGetValue(id, out var wreck) && !_wreckModels.ContainsKey(id))
                    CreateWreckModel(wreck, actor);
                actor.Node.QueueFree();
                _removed.Add(id);
            }
        if (_removed.Count == 0) return;
        foreach (var id in _removed) _actors.Remove(id);
        _selection.Prune(_actors.ContainsKey);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _cursorRefresh = 0;
        foreach (var (id, view) in _actors) UpdateMarker(id, view);
        _status.Text = _groundAction switch
        {
            _ when _placingBarracks => "ЛКМ — площадка для казарм    ПКМ / Esc — отмена",
            UnitActionKind.Move => RallyProducer is null ? "Укажите цель движения (ЛКМ)" : "Укажите точку сбора (ЛКМ)",
            UnitActionKind.AttackMove => "ЛКМ по врагу — атаковать, по земле — движение с боем",
            UnitActionKind.Patrol => "Укажите точку патруля (ЛКМ, Shift — очередь)",
            UnitActionKind.ForceFire => "Укажите точку обстрела (ЛКМ)",
            _ => _baseMatch is null ? $"Выбрано: {_selection.Count}" : ""
        };
    }

    private void UpdateMarker(EntityId id, ActorView view)
    {
        bool selected = _selection.Contains(id);
        var marker = _baseMatch is null
            ? view.Owner != _player ? _targetMesh : selected ? _selectionMesh : null
            : selected ? _selectionMesh : view.Owner == 1 ? _blueMesh : view.Owner == 2 ? _targetMesh : null;
        view.SetMarker(marker, selected);
    }

    public override void _ExitTree()
    {
        GetWindow().FocusExited -= CancelCameraInput;
        if (_overlay is { ShowCursor: true }) Input.MouseMode = Input.MouseModeEnum.Visible;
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
