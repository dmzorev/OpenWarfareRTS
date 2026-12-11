using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

internal sealed class MenuBattle : IDisposable
{
    private const float ShotSeconds = 7f;
    private const float DriftPerSecond = 0.28f;
    private readonly UnitCatalog _catalog;
    private readonly SpriteWorldView _sprites;
    private readonly CombatEffectsView _effects;
    private readonly SimulationSession _session;
    private readonly Camera3D _camera;
    private readonly float _cameraDistance;
    private bool _active = true;
    private long _shot;
    private Vector3 _from = Ground(MenuBattleScenario.Point(18, 24));
    private Vector3 _focus = Ground(MenuBattleScenario.Point(18, 24));
    private WorldEvent _lastShot;

    internal Node3D Node { get; } = new() { Name = "MenuBattle" };
    internal long DisplayTick { get; private set; } = -1;
    internal int SpriteCount => _sprites.SpriteCount;
    internal bool ShadowsEnabled { set => _sprites.ShadowsEnabled = value; }

    internal MenuBattle(Node parent, GameManifest manifest, MenuBattleScenario scenario, Func<uint, Color> teamColor)
    {
        var map = scenario.Map;
        _catalog = map.Catalog;
        var models = manifest.LoadModels();
        _sprites = new(map.Catalog, models, teamColor, groundShadows: true);
        _effects = new(map.Catalog, EffectCatalog.Load(manifest.Effects), models);
        var terrain = new TerrainView(map.Grid.Width, map.Grid.Height, 1, map.VisualIds, map.VisualAt,
            tile => GD.Load<Texture2D>("res://resources/terrain/" + tile + ".tres"));
        var scenery = new TerrainDecorationView(map.Decorations, GameCamera.Isometric, fog: false, grid: map.Grid);
        _cameraDistance = Math.Max(map.Grid.Width, map.Grid.Height);
        _camera = new()
        {
            Name = "MenuBattleCamera",
            Current = true,
            Projection = Camera3D.ProjectionType.Orthogonal,
            Size = 20,
            Far = _cameraDistance * 4,
            RotationDegrees = new(-35.26439f, 45, 0)
        };
        Node.AddChild(terrain.Node);
        Node.AddChild(scenery.Node);
        Node.AddChild(_sprites.Node);
        Node.AddChild(_effects.Node);
        Node.AddChild(_camera);
        parent.AddChild(Node);
        _sprites.AlignDepthWithCamera(_camera);
        _effects.AlignDepthWithCamera(_camera);
        var director = new MenuBattleScenario.Director(map);
        _session = new(scenario.CreateWorld, collectCommands: director.Plan);
    }

    internal void Update(bool active)
    {
        if (_active != active)
        {
            _active = active;
            _session.SetPlayback(1, paused: !active);
        }
        if (!active) return;

        if (_session.Completion.IsFaulted) _session.Completion.GetAwaiter().GetResult();
        using var frame = _session.Frames.AcquireLatest();
        if (frame is null) return;
        float alpha = _session.GetInterpolationAlpha(frame.Tick);
        while (_session.TryReadEvent(out var e))
        {
            _effects.Accept(e);
            if (e.Kind == WorldEventKind.WeaponFired && e.UnitType >= 0 &&
                e.TargetEntity != default && _catalog.Units[e.UnitType].Weapons[e.Mount].Weapon.Damage > 0)
                _lastShot = e;
        }

        _sprites.SetFlightSurface(frame.Grid);
        _sprites.Apply(frame.Poses, alpha, frame.Tick, frame.TickRate, frame.Weapons);
        _effects.Apply(frame.Projectiles, alpha, frame.Tick, _sprites.FlightSurface,
            actors: frame.Poses, weapons: frame.Weapons, cameraBack: _camera.Basis.Z, tickRate: frame.TickRate);
        UpdateCamera(frame.Tick, frame.TickRate, alpha);
        DisplayTick = frame.Tick;
    }

    private void UpdateCamera(long tick, int tickRate, float alpha)
    {
        float elapsed = (tick + alpha) / tickRate;
        long shot = (long)(elapsed / ShotSeconds);
        if (shot != _shot)
        {
            _shot = shot;
            _from = _focus + _camera.Basis.X * (DriftPerSecond * ShotSeconds);
            _focus = Ground((shot % 4) switch
            {
                0 => MenuBattleScenario.Point(18, 24),
                2 => MenuBattleScenario.Point(53, 24),
                _ => _lastShot.Tick > 0 && tick - _lastShot.Tick <= tickRate * 4
                    ? _lastShot.Position
                    : MenuBattleScenario.Point(36, MenuBattleScenario.Lane((long)(elapsed / MenuBattleScenario.WaveSeconds)))
            });
        }
        float time = elapsed % ShotSeconds;
        float blend = Mathf.SmoothStep(0, 3.2f, time);
        var focus = _from.Lerp(_focus, blend) + _camera.Basis.X * (DriftPerSecond * time);
        var viewport = _camera.GetViewport().GetVisibleRect().Size;
        float horizontalOffset = Math.Min(7, _camera.Size * viewport.Aspect() * 0.16f);
        _camera.Position = focus - _camera.Basis.X * horizontalOffset + _camera.Basis.Z * _cameraDistance;
    }

    private static Vector3 Ground(WorldPosition p) =>
        new(p.X / (float)WorldPosition.UnitsPerCell, 0, p.Y / (float)WorldPosition.UnitsPerCell);

    public void Dispose()
    {
        _session.Dispose();
        Node.QueueFree();
    }
}
