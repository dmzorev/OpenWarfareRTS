using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private sealed class WreckModel(Node3D root, MeshInstance3D[] meshes, Node3D? leftRotor, Node3D? rightRotor)
    {
        public Node3D Root { get; } = root;
        public MeshInstance3D[] Meshes { get; } = meshes;
        public Node3D? LeftRotor { get; } = leftRotor;
        public Node3D? RightRotor { get; } = rightRotor;
        public bool Charred { get; set; }
        public Node3D? Detached { get; init; }
        public Transform3D DetachedAt { get; init; }
        public MeshInstance3D[] DetachedMeshes { get; init; } = [];
    }

    private BattleDamageView _battleDamage = null!;
    private readonly Dictionary<EntityId, WreckModel> _wreckModels = [];
    private readonly List<EntityId> _inactiveWrecks = [];
    private readonly StandardMaterial3D _charred = new()
    {
        AlbedoColor = new(0.135f, 0.108f, 0.091f), Roughness = 0.93f
    };

    private static IReadOnlyDictionary<string, ModelBreakaway> ReadBreakawayParts(Node3D model, string asset)
    {
        const string metadata = "breakaway_parts";
        if (!model.HasMeta(metadata)) return System.Collections.ObjectModel.ReadOnlyDictionary<string, ModelBreakaway>.Empty;
        var value = model.GetMeta(metadata);
        if (value.VariantType != Variant.Type.Dictionary)
            throw new InvalidOperationException($"{asset}: {metadata} must be a dictionary of node paths.");
        var parts = new Dictionary<string, ModelBreakaway>(StringComparer.Ordinal);
        var defaults = new ModelBreakaway();
        foreach (var (key, entry) in value.AsGodotDictionary())
        {
            string path = key.AsString();
            var part = string.IsNullOrWhiteSpace(path) ? null : model.GetNodeOrNull<Node3D>(path);
            if (part is null || !model.IsAncestorOf(part) ||
                part is not MeshInstance3D && part.FindChildren("*", "MeshInstance3D", recursive: true, owned: false).Count == 0)
                throw new InvalidOperationException($"{asset}: breakaway part '{path}' must point to a descendant with geometry.");
            if (entry.VariantType != Variant.Type.Dictionary)
                throw new InvalidOperationException($"{asset}: '{path}' must have a breakaway settings dictionary.");
            var fields = entry.AsGodotDictionary();
            int read = 0;
            var settings = defaults with
            {
                MinimumStrength = Number(nameof(ModelBreakaway.MinimumStrength), defaults.MinimumStrength),
                Speed = Number(nameof(ModelBreakaway.Speed), defaults.Speed),
                Lift = Number(nameof(ModelBreakaway.Lift), defaults.Lift),
                Spin = Number(nameof(ModelBreakaway.Spin), defaults.Spin),
                Lifetime = Number(nameof(ModelBreakaway.Lifetime), defaults.Lifetime),
                Height = Number(nameof(ModelBreakaway.Height), defaults.Height),
                Bank = Number(nameof(ModelBreakaway.Bank), defaults.Bank),
                Side = checked((int)Read(nameof(ModelBreakaway.Side), defaults.Side, Variant.Type.Int).AsInt64()),
                AirborneOnly = Read(nameof(ModelBreakaway.AirborneOnly), defaults.AirborneOnly, Variant.Type.Bool).AsBool()
            };
            if (read != fields.Count || !settings.IsValid())
                throw new InvalidOperationException($"{asset}: invalid breakaway settings for '{path}'.");
            parts.Add(model.GetPathTo(part).ToString(), settings);

            double Number(string name, double fallback) => Read(name, fallback, Variant.Type.Float).AsDouble();

            Variant Read(string name, Variant fallback, Variant.Type type)
            {
                if (!fields.TryGetValue(name, out var field)) return fallback;
                read++;
                if (field.VariantType != type && !(type == Variant.Type.Float && field.VariantType == Variant.Type.Int))
                    throw new InvalidOperationException($"{asset}: invalid type for '{path}.{name}'.");
                return field;
            }
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, ModelBreakaway>(parts);
    }

    private WreckModel CreateWreckModel(BattleDamageView.Wreck wreck, ActorView? actor = null)
    {
        var root = new Node3D
        {
            Name = "CombatWreck" + wreck.Entity.Value,
            Position = Display(wreck.Origin),
            Rotation = new(0, Mathf.Atan2(wreck.InitialFacing.X, wreck.InitialFacing.Y), 0)
        };
        var asset = _models[wreck.UnitType];
        var visual = asset.Scene.Instantiate<Node3D>();
        if (asset.WaterDraft is { } draft)
        {
            const float scale = 0.42f;
            visual.Scale = Vector3.One * scale;
            visual.Position = Vector3.Down * draft * scale;
        }
        else visual.Rotation = new(0, Mathf.Pi, 0);
        root.AddChild(visual);
        AddChild(root);
        var left = visual.FindChild("RotorLeft", recursive: true, owned: false) as Node3D;
        var right = visual.FindChild("RotorRight", recursive: true, owned: false) as Node3D;
        if (actor is not null) actor.CopyWreckPose(visual, wreck.Part);
        else if (asset.ModularVehicle && visual.FindChild("TurretSocket", recursive: true, owned: false) is Node3D socket)
            socket.RotateY(Mathf.AngleDifference(root.Rotation.Y, Mathf.Atan2(wreck.WeaponFacing.X, wreck.WeaponFacing.Y)));
        var detached = wreck.Part is { } path ? visual.GetNode<Node3D>(path) : null;
        Transform3D detachedAt = default;
        MeshInstance3D[] looseMeshes = [];
        if (detached is not null)
        {
            detachedAt = detached.GlobalTransform;
            detached.Reparent(root);
            detached.TopLevel = true;
            detached.Name = "DetachedPart";
            looseMeshes = Meshes(detached);
            foreach (var mesh in looseMeshes) mesh.MaterialOverride = _charred;
        }
        var model = new WreckModel(root, Meshes(visual), left == detached ? null : left, right == detached ? null : right)
        { Detached = detached, DetachedAt = detachedAt, DetachedMeshes = looseMeshes };
        _wreckModels.Add(wreck.Entity, model);
        return model;

        static MeshInstance3D[] Meshes(Node3D node)
        {
            var children = node.FindChildren("*", "MeshInstance3D", recursive: true, owned: false).OfType<MeshInstance3D>();
            return (node is MeshInstance3D mesh ? children.Prepend(mesh) : children).ToArray();
        }
    }

    private void UpdateWreckModels()
    {
        foreach (var wreck in _battleDamage.Wrecks.Values)
        {
            if (_actors.ContainsKey(wreck.Entity)) continue;
            if (!_wreckModels.TryGetValue(wreck.Entity, out var model)) model = CreateWreckModel(wreck);
            float heading = Mathf.Atan2(wreck.Facing.X, wreck.Facing.Y);
            float groundClearance = !wreck.Falling && !wreck.InWater && _models[wreck.UnitType].Aircraft
                ? Math.Abs(wreck.Bank) * 0.53f + 0.12f : 0;
            model.Root.Position = Display(wreck.Position) + Vector3.Up * (groundClearance - wreck.SinkDepth);
            var tilt = new Basis(Vector3.Right, wreck.Nose) * new Basis(Vector3.Back, wreck.Bank);
            model.Root.Basis = new Basis(Vector3.Up, heading) * tilt;
            if (model.LeftRotor is { } left) left.Rotation = new(0, wreck.RotorAngle, 0);
            if (model.RightRotor is { } right) right.Rotation = new(0, -wreck.RotorAngle, 0);
            if (model.Detached is { } detached)
            {
                detached.Visible = wreck.Detached.Opacity > 0;
                var tumble = new Basis(new Vector3(1, 0.4f, 0.6f).Normalized(), wreck.Detached.Spin);
                detached.GlobalTransform = new(tumble * model.DetachedAt.Basis, model.DetachedAt.Origin + wreck.Detached.Offset);
                foreach (var mesh in model.DetachedMeshes) mesh.Transparency = 1 - wreck.Detached.Opacity;
            }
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

    private void VerifyDestruction()
    {
        using var world = _scenario.CreateDestructionWorld();
        var frames = new FrameExchange();
        var commands = TerrainScenario.DestructionCommands.ToLookup(command => command.Tick);
        var observed = new Dictionary<EntityId, BattleDamageView.DestructionEffect>();
        var tank = new EntityId(2);
        var rotorcraft = new EntityId(3);
        bool airborneRotor = false, turretMoved = false, rotorMoved = false, carrierTurretMoved = false, shards = false;
        var apc = new EntityId(9);
        var debris = _battleDamage.Node.GetNode<MultiMeshInstance3D>("WreckShards").Multimesh;
        for (int tick = 1; tick <= 285; tick++)
        {
            world.Step(commands[tick].ToArray());
            foreach (var e in world.Events) _battleDamage.Accept(e);
            Check(frames.TryPublish(world), "Could not publish the destruction scenario.");
            using var frame = frames.AcquireLatest()!;
            _battleDamage.Apply(frame, 0, _camera.Basis.Z);
            UpdateWreckModels();
            shards |= debris.VisibleInstanceCount >= 9;
            foreach (var wreck in _battleDamage.Wrecks.Values) observed[wreck.Entity] = wreck.Effect;
            if (_battleDamage.Wrecks.TryGetValue(rotorcraft, out var aircraft))
                airborneRotor |= aircraft.Falling && aircraft.Part is "Airframe/NacelleLeft/RotorLeft" or "Airframe/NacelleRight/RotorRight";
            turretMoved |= DetachedMoved(tank);
            rotorMoved |= DetachedMoved(rotorcraft);
            carrierTurretMoved |= DetachedMoved(apc);
        }
        Check(observed.GetValueOrDefault(new(1)) == BattleDamageView.DestructionEffect.Burn &&
            observed.GetValueOrDefault(tank) == BattleDamageView.DestructionEffect.DirectBlast &&
            observed.GetValueOrDefault(rotorcraft) == BattleDamageView.DestructionEffect.DirectBlast &&
            observed.GetValueOrDefault(new(4)) == BattleDamageView.DestructionEffect.Splash,
            $"Expected burn, cannon blast, missile blast, splash in ID order. Observed: {string.Join(", ", observed.Select(x => x.ToString()))}.");
        Check(_wreckModels[new(1)].Detached is null && shards && airborneRotor && turretMoved && rotorMoved && carrierTurretMoved,
            $"Expected distinct destruction and loose meshes. Shards={shards}, rotor fell={airborneRotor}, turret moved={turretMoved}, rotor moved={rotorMoved}, carrier turret moved={carrierTurretMoved}.");
        _battleDamage.Clear();
        UpdateWreckModels();
        GD.Print("Sandbox3D destruction: rifle burn, cannon blast and loose turret, missile and detached rotor, splash debris.");

        bool DetachedMoved(EntityId id) => _wreckModels.TryGetValue(id, out var model) &&
            model.Detached is { Visible: true } part && part.GetParent() == model.Root &&
            part.GlobalPosition.DistanceTo(model.DetachedAt.Origin) > 0.35f;
    }

    private void VerifyModelBreakaways(UnitCatalog catalog, NavigationGrid coastalGrid)
    {
        using var world = new SimulationWorld(catalog.Units, coastalGrid.Width * CellSize, coastalGrid.Height * CellSize,
            navigationGrid: coastalGrid);
        var frames = new FrameExchange();
        int ship = Type("escort-corvette"), fighter = Type("fighter"), artillery = Type("ridge-howitzer"), engineer = Type("engineer");
        var vessel = new EntityId(101);
        var plane = new EntityId(102);
        var gun = new EntityId(103);
        var crane = new EntityId(104);
        var shipPosition = new WorldPosition(11 * CellSize, 13 * CellSize);
        var sky = new WorldPosition(17 * CellSize, 8 * CellSize, 3400);
        Accept(vessel, ship, shipPosition, water: coastalGrid.TerrainAt(shipPosition));
        Accept(plane, fighter, sky, airborne: true);
        Accept(gun, artillery, new(14 * CellSize, 6 * CellSize));
        Accept(crane, engineer, new(16 * CellSize, 6 * CellSize));
        for (int i = 0; i < 10; i++) world.Step();
        Check(frames.TryPublish(world), "Could not publish the breakaway model fixture.");
        using (var frame = frames.AcquireLatest()!)
        {
            _battleDamage.Apply(frame, 0, _camera.Basis.Z);
            UpdateWreckModels();
        }
        Check(_battleDamage.Wrecks[vessel] is { InWater: true, SinkDepth: > 0, Part: "EscortCorvette/TurretSocket/Turret" } &&
            _battleDamage.Wrecks[plane] is { Falling: true, Part: "Airframe/LandingGear" } &&
            _battleDamage.Wrecks[gun].Part is not null && _battleDamage.Wrecks[crane].Part is not null,
            "The scene-defined parts did not detach from the sinking ship, falling fighter, howitzer, or crane.");
        Check(new[] { vessel, plane, gun, crane }.All(id => _wreckModels[id].Detached is { Visible: true } &&
            _wreckModels[id].DetachedMeshes.Length > 0), "Detached scene nodes should carry their own visible mesh.");
        _battleDamage.Clear();
        UpdateWreckModels();
        GD.Print("Sandbox3D breakaway models: separate ship turret, fighter gear, howitzer, and crane.");

        int Type(string id) => Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);

        void Accept(EntityId id, int type, WorldPosition point, byte? water = null, bool airborne = false)
        {
            _battleDamage.Accept(new(1, WorldEventKind.Destroyed, id, point, type, Owner: 1)
            {
                Destruction = new(point, FacingDirection.North, airborne, water)
                {
                    Hit = new(catalog.Units[type].MaxHealth, ProjectileKind.Cannon, true, FacingDirection.North, point)
                }
            });
        }
    }
}
