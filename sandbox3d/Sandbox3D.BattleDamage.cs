using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private sealed class WreckModel(Node3D root, Node3D visual, MeshInstance3D[] meshes, Node3D? leftRotor, Node3D? rightRotor)
    {
        public Node3D Root { get; } = root;
        public Node3D Visual { get; } = visual;
        public MeshInstance3D[] Meshes { get; } = meshes;
        public Node3D? LeftRotor { get; } = leftRotor;
        public Node3D? RightRotor { get; } = rightRotor;
        public bool Charred { get; set; }
    }

    private BattleDamageView _battleDamage = null!;
    private readonly Dictionary<EntityId, WreckModel> _wreckModels = [];
    private readonly List<EntityId> _inactiveWrecks = [];
    private readonly StandardMaterial3D _charred = new()
    {
        AlbedoColor = new(0.135f, 0.108f, 0.091f), Roughness = 0.93f
    };

    private void UpdateWreckModels()
    {
        foreach (var wreck in _battleDamage.Wrecks.Values)
        {
            if (_actors.ContainsKey(wreck.Entity)) continue;
            if (!_wreckModels.TryGetValue(wreck.Entity, out var model))
            {
                var root = new Node3D { Name = "CombatWreck" + wreck.Entity.Value };
                var asset = _models[wreck.UnitType];
                var visual = asset.Scene.Instantiate<Node3D>();
                if (asset.WaterDraft is { } draft)
                {
                    const float scale = 0.42f;
                    visual.Scale = Vector3.One * scale;
                    visual.Position = Vector3.Down * draft * scale;
                }
                else visual.Rotation = new(0, Mathf.Pi, 0);
                var meshes = visual.FindChildren("*", "MeshInstance3D", recursive: true, owned: false).OfType<MeshInstance3D>().ToArray();
                root.AddChild(visual);
                AddChild(root);
                _wreckModels.Add(wreck.Entity, model = new(root, visual, meshes,
                    visual.FindChild("RotorLeft", recursive: true, owned: false) as Node3D,
                    visual.FindChild("RotorRight", recursive: true, owned: false) as Node3D));
            }
            float heading = Mathf.Atan2(wreck.Facing.X, wreck.Facing.Y);
            float groundClearance = !wreck.Falling && !wreck.InWater && _models[wreck.UnitType].Aircraft
                ? Math.Abs(wreck.Bank) * 0.53f + 0.12f : 0;
            model.Root.Position = Display(wreck.Position) + Vector3.Up * (groundClearance - wreck.SinkDepth);
            var tilt = new Basis(Vector3.Right, wreck.Nose) * new Basis(Vector3.Back, wreck.Bank);
            model.Root.Basis = new Basis(Vector3.Up, heading) * tilt;
            if (model.LeftRotor is { } left) left.Rotation = new(0, wreck.RotorAngle, 0);
            if (model.RightRotor is { } right) right.Rotation = new(0, -wreck.RotorAngle, 0);
            if (wreck.InWater)
                foreach (var mesh in model.Meshes) mesh.Transparency = 1 - wreck.Opacity;
            if (!wreck.Falling && !model.Charred)
            {
                foreach (var mesh in model.Meshes) mesh.MaterialOverride = _charred;
                model.Charred = true;
            }
        }

        _inactiveWrecks.Clear();
        foreach (var (id, model) in _wreckModels)
        {
            if (_battleDamage.Wrecks.ContainsKey(id)) continue;
            model.Root.QueueFree();
            _inactiveWrecks.Add(id);
        }
        foreach (var id in _inactiveWrecks) _wreckModels.Remove(id);
    }

    private void VerifyBattleDamage()
    {
        using var world = _scenario.CreateDamageWorld();
        var frames = new FrameExchange(projectLaunchAim: true);
        var shooter = new EntityId(4);
        var tank = new EntityId(5);
        var rotorcraft = new EntityId(6);
        long sequence = 0;
        int shooterType = -1;
        int stage = 0, flightDirection = 0;
        long nextPatrol = 0;
        var outlets = new List<int>();
        bool hitReaction = false, heavySmoke = false, falling = false, rotated = false, touchedDown = false, tankWreck = false;
        WorldEvent? airDeath = null;
        _battleDamage.Clear();
        world.Step([Attack(tank)]);
        while (world.Tick < 480 && !(tankWreck && touchedDown))
        {
            foreach (var e in world.Events)
            {
                _battleDamage.Accept(e);
                if (e.Entity == shooter && e.Kind == WorldEventKind.WeaponFired && outlets.Count < 4)
                {
                    shooterType = e.UnitType;
                    outlets.Add(e.Outlet);
                }
                if (e.Entity == rotorcraft && e.Kind == WorldEventKind.Destroyed) airDeath = e;
            }
            Check(frames.TryPublish(world), "Could not publish the battle-damage fixture.");
            var commands = new List<WorldCommand>();
            using (var frame = frames.AcquireLatest()!)
            {
                _battleDamage.Apply(frame, 0, _camera.Basis.Z);
                hitReaction |= _battleDamage.HitPulse(tank) > 0;
                if (stage == 0 && ActorPose(frame.Poses, tank).Health <= 100)
                {
                    heavySmoke = _battleDamage.Node.Multimesh.VisibleInstanceCount > 0;
                    commands.Add(Attack(rotorcraft));
                    stage = 1;
                    nextPatrol = frame.Tick;
                }
                if (stage == 1 && airDeath.HasValue)
                {
                    commands.Add(Attack(tank));
                    stage = 2;
                }
                if (stage == 1 && frame.Tick >= nextPatrol)
                {
                    commands.Add(new(frame.Tick + 1, 0, ++sequence, CommandKind.Move, rotorcraft,
                        new((flightDirection++ % 2 == 0 ? 11 : 8) * CellSize, 4 * CellSize)));
                    nextPatrol = frame.Tick + 19;
                }
                if (_battleDamage.Wrecks.TryGetValue(rotorcraft, out var aircraft) && airDeath is { } crash)
                {
                    falling |= aircraft.Falling && aircraft.Position.Elevation < crash.Position.Elevation &&
                        (aircraft.Position.X != crash.Position.X || aircraft.Position.Y != crash.Position.Y);
                    rotated |= aircraft.Falling && crash.Destruction is { } departure && aircraft.Facing != departure.Facing;
                    touchedDown |= !aircraft.Falling && aircraft.Position.Elevation == frame.Grid!.SurfaceElevationAt(aircraft.Position);
                }
                tankWreck |= _battleDamage.Wrecks.TryGetValue(tank, out var wreck) && !wreck.Falling;
            }
            world.Step(commands.ToArray());
        }
        Check(outlets.SequenceEqual(new[] { 0, 1, 2, 3 }) && _models[shooterType].Barrel!.Outlets.Length == 4,
            "The four gun outlets must fire in their authored sequence.");
        Check(hitReaction && heavySmoke && tankWreck && falling && rotated && touchedDown && airDeath?.Destruction is { Airborne: true },
            $"Expected tank hit, smoke and wreck, plus a spinning airborne fall to terrain. Hit={hitReaction}, smoke={heavySmoke}, tank={tankWreck}, fall={falling}, rotated={rotated}, landed={touchedDown}.");
        _battleDamage.Clear();
        GD.Print("Sandbox3D battle damage: four outlets, tank hit and wreck, moving rotorcraft fell and struck terrain.");

        WorldCommand Attack(EntityId target) => new(world.Tick + 1, 0, ++sequence, CommandKind.AttackTarget, shooter, TargetEntity: target);
    }

    private void VerifyVehicleWrecks(NavigationGrid grid)
    {
        using var world = _scenario.CreateWreckWorld(grid);
        var frames = new FrameExchange();
        var commands = TerrainScenario.WreckCommands.ToLookup(command => command.Tick);
        var plane = new EntityId(1);
        var ship = new EntityId(2);
        var wetCarrier = new EntityId(3);
        var dryCarrier = new EntityId(4);
        bool glided = false, banked = false, noseDown = false, planeLanded = false;
        bool shipSank = false, wetCarrierSank = false, dryCarrierStayed = false;
        WorldEvent? loss = null;
        _battleDamage.Clear();
        for (int tick = 1; tick <= 280; tick++)
        {
            world.Step(commands[tick].ToArray());
            foreach (var e in world.Events)
            {
                _battleDamage.Accept(e);
                if (e.Kind == WorldEventKind.Destroyed && e.Entity == plane) loss = e;
            }
            Check(frames.TryPublish(world), "Could not publish the coastal wreck scenario.");
            using var frame = frames.AcquireLatest()!;
            _battleDamage.Apply(frame, 0, _camera.Basis.Z);
            UpdateWreckModels();
            var wrecks = _battleDamage.Wrecks;
            if (loss is { } ejected && wrecks.TryGetValue(plane, out var aircraft))
            {
                glided |= aircraft.Falling && aircraft.Position.Y < ejected.Position.Y - 500 && aircraft.Position.Elevation < ejected.Position.Elevation;
                banked |= aircraft.Falling && Math.Abs(aircraft.Bank) > 0.1f;
                noseDown |= aircraft.Falling && _wreckModels[plane].Root.Basis.Z.Y < -0.05f;
                planeLanded |= !aircraft.Falling;
            }
            shipSank |= wrecks.TryGetValue(ship, out var vessel) && vessel is { InWater: true, SinkDepth: > 0.3f };
            wetCarrierSank |= wrecks.TryGetValue(wetCarrier, out var wet) && wet is { InWater: true, SinkDepth: > 0.2f };
            dryCarrierStayed |= wrecks.TryGetValue(dryCarrier, out var dry) && dry is { InWater: false, SinkDepth: 0 };
            if (tick == 280)
                Check(!wrecks.ContainsKey(ship) && !wrecks.ContainsKey(wetCarrier) && wrecks.ContainsKey(dryCarrier),
                    "Only the dry carrier should still have its wreck at the shoreline.");
        }
        Check(glided && banked && noseDown && planeLanded && shipSank && wetCarrierSank && dryCarrierStayed,
            $"Expected aircraft glide and distinct shoreline wrecks. Glide={glided}, bank={banked}, nose down={noseDown}, landed={planeLanded}, ship={shipSank}, amphibian={wetCarrierSank}, dry={dryCarrierStayed}.");
        _battleDamage.Clear();
        UpdateWreckModels();
        GD.Print("Sandbox3D coastal wrecks: banked aircraft glide, sinking ship and swimming amphibian, grounded shore wreck.");
    }
}
