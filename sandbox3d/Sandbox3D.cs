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

public partial class Sandbox3D : Node3D
{
    private const int CellSize = TerrainScenario.CellSize;
    private static readonly Vector2 MapSize = new(TerrainScenario.Width, TerrainScenario.Depth);

    private readonly SelectionState _selection = new();
    private readonly Dictionary<EntityId, ActorView> _actors = new();
    private readonly HashSet<EntityId> _displayed = [];
    private readonly List<EntityId> _removed = [];
    private SimulationSession? _session;
    private TerrainScenario _scenario = null!;
    private TerrainSurface _terrain = null!;
    private ActorModel[] _models = [];
    private Camera3D _camera = null!;
    private RtsOverlay _overlay = null!;
    private Label _status = null!;
    private MeshInstance3D _goal = null!;
    private Mesh _selectionMesh = null!, _targetMesh = null!;
    private Vector3 _cameraFocus;
    private float _cameraDistance, _baseCameraDistance, _goalTime;
    private bool _verify, _ridgeCombat, _failed;
    private Rect2 ViewRect => GetViewport().GetVisibleRect();

    public override void _Ready()
    {
        var window = GetWindow();
        window.FocusExited += CancelDrag;
        try
        {
            var args = OS.GetCmdlineUserArgs();
            _verify = args.Contains("--verify");
            _ridgeCombat = !_verify && args.Contains("--ridge-combat");
            var terrain = LocomotionCatalog.Load([ReadContent("res://terrain.yaml")]);
            const string armorPath = "res://armor.yaml";
            var armor = Godot.FileAccess.FileExists(armorPath) ? ArmorCatalog.Load([ReadContent(armorPath)]) : null;
            var weapons = WeaponCatalog.Load([ReadContent("res://weapons.yaml")], armor);
            var catalog = UnitCatalog.Load([ReadContent("res://units.yaml")], terrain, weapons, armor);
            _scenario = new(catalog);
            _terrain = new(_scenario.Grid);
            GetNode<MeshInstance3D>("Ground").Mesh = _terrain.Mesh;
            _models = catalog.Units.Select(LoadModel).ToArray();

            _camera = GetNode<Camera3D>("Camera");
            if (_verify && DisplayServer.GetName() == "headless")
                window.Size = new(ProjectSettings.GetSetting("display/window/size/viewport_width").AsInt32(),
                    ProjectSettings.GetSetting("display/window/size/viewport_height").AsInt32());
            _cameraFocus = PlanarCamera.GroundPoint(_camera, ViewRect.GetCenter())!.Value;
            _cameraDistance = _baseCameraDistance = _camera.Position.DistanceTo(_cameraFocus);
            if (_ridgeCombat)
            {
                _cameraFocus = new(34.5f, 2.25f, 10.5f);
                _cameraDistance *= 0.65f;
                PositionCamera();
            }
            _selectionMesh = RingMesh(new Color("#84efb9"));
            _targetMesh = RingMesh(new Color("#f28b77"));
            _goal = new MeshInstance3D { Mesh = RingMesh(new Color("#ffe184")), Visible = false };
            AddChild(_goal);
            CreateProjectileBatch();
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
            _overlay = new RtsOverlay { ShowCursor = false };
            layer.AddChild(_overlay);
            var hints = new Label
            {
                Position = new Vector2(16, 12),
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Text = "ЛКМ / рамка — выбор    ПКМ — движение или атака    Shift — очередь\n" +
                    "Стрелки / СКМ — обзор    Shift+СКМ — вращение и наклон    Колесо — масштаб    Пробел — к выбору\n" +
                    (_ridgeCombat ? "F + ЛКМ по жёлтой метке — огонь по точке    S — прекратить огонь" :
                        "M — цель движения    S / H — стоп / удерживать    Ctrl+1–9 — сохранить группу")
            };
            hints.AddThemeConstantOverride("outline_size", 5);
            hints.AddThemeColorOverride("font_outline_color", new Color("#141c1d"));
            layer.AddChild(hints);
            _status = new Label { Position = new Vector2(16, 80), MouseFilter = Control.MouseFilterEnum.Ignore };
            _status.AddThemeConstantOverride("outline_size", 5);
            _status.AddThemeColorOverride("font_outline_color", new Color("#141c1d"));
            layer.AddChild(_status);

            if (_verify)
            {
                VerifyMixedRelief(catalog);
                VerifyRidgeCombat();
            }
            _session = new SimulationSession(_ridgeCombat ? _scenario.CreateRidgeWorld : _scenario.CreateWorld, startPaused: _verify);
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
            if (!_verify) PanCamera(delta);
            if (_goal.Visible && (_goalTime -= (float)delta) <= 0) _goal.Visible = false;
            using var frame = _session.Frames.AcquireLatest(_ridgeCombat ? 1u : 0u);
            if (frame is null) return;

            float alpha = _verify ? 1 : RenderAlpha(frame, Stopwatch.GetTimestamp());
            UpdateActors(frame.Poses, frame.Weapons, alpha, frame.Tick);
            UpdateProjectiles(frame.Projectiles, alpha);
            while (_session.TryReadEvent(out _)) { }
            if (_verify) VerifyControls(frame);
        }
        catch (Exception error) { Fail(error); }
    }

    private static float RenderAlpha(FrameExchange.FrameLease frame, long now) =>
        (float)Math.Clamp(Stopwatch.GetElapsedTime(frame.Timestamp, now).TotalSeconds * frame.TickRate, 0, 1);

    private void UpdateActors(ReadOnlySpan<EntityPose> poses, ReadOnlySpan<WeaponPose> weapons, float alpha, long tick)
    {
        _displayed.Clear();
        foreach (var pose in poses)
        {
            if (pose.Carrier.Value != 0) continue;
            _displayed.Add(pose.Id);
            if (!_actors.TryGetValue(pose.Id, out var actor))
            {
                var marker = pose.Presentation.Owner == 1 ? _selectionMesh : _targetMesh;
                actor = new ActorView(_models[pose.UnitType], marker, pose.UnitType);
                AddChild(actor.Node);
                _actors.Add(pose.Id, actor);
            }
            var weapon = pose.WeaponCount == 0 ? default : weapons[pose.WeaponOffset];
            actor.Apply(pose, alpha, _terrain, tick, weapon);
        }
        _removed.Clear();
        foreach (var (id, actor) in _actors)
            if (!_displayed.Contains(id))
            {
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
        foreach (var (id, view) in _actors) view.SetSelected(_selection.Contains(id));
        _status.Text = _groundAction switch
        {
            UnitActionKind.Move => "Укажите цель движения (ЛКМ)",
            UnitActionKind.ForceFire => "Укажите точку обстрела (ЛКМ)",
            _ => $"Выбрано: {_selection.Count}"
        };
    }

    public override void _ExitTree()
    {
        GetWindow().FocusExited -= CancelDrag;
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
