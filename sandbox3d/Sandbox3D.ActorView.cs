using OpenWarfareRTS.Godot.Controls;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private sealed record ActorModel(PackedScene Scene, bool Infantry, bool ModularVehicle, bool Crane, float Radius,
        WeaponDefinition? Launcher, bool Rifle, Vector3? ShoulderMuzzle,
        string? Building, float? WaterDraft)
    {
        public ActorModel? Garrison { get; init; }
        public ActorModel? Damaged { get; init; }
        public uint GarrisonMask { get; init; }
        public ActorModel ForPose(EntityPose pose, int maxHealth) =>
            Garrison is not null && (pose.Presentation.States & GarrisonMask) != 0 ? Garrison :
            Damaged is not null && pose.Health > 0 && pose.Health <= maxHealth / 2 ? Damaged : this;

        public PackedScene? LoadedScene { get; init; }
        public PackedScene? LoadedCargo { get; init; }
        public BarrelRig? Barrel { get; init; }
        public WeaponMountDefinition? TurretMount { get; init; }
        public RocketRack? Rack { get; init; }
        public RecoilStyle? Recoil { get; init; }
        public bool Aircraft { get; init; }
        public bool FixedWing { get; init; }
        public float Height { get; init; }
        public WeaponDefinition? Rigger { get; init; }
        public WeaponDefinition? Gunner { get; init; }
        public Vector3? CarryOffset { get; init; }
        public PackModel[]? Packs { get; init; }

        public WeaponPose ActiveChannel(EntityPose pose, ReadOnlySpan<WeaponPose> weapons)
        {
            if (pose.WeaponCount == 0) return default;
            if (Packs is null) return weapons[pose.WeaponOffset];
            foreach (var channel in weapons.Slice(pose.WeaponOffset, pose.WeaponCount))
                if (Packs[channel.Mount].Unit.MountEnabled(channel.Mount, pose.Upgrade)) return channel;
            throw new InvalidOperationException("No enabled backpack turret.");
        }
        public bool AttackDive { get; init; }
        public bool WingStores { get; init; }
        public NodePath? PayloadPath { get; init; }
        public Vector3 PayloadOffset { get; init; }
        public bool Rotorcraft { get; init; }
        public IReadOnlyDictionary<string, ModelBreakaway> BreakawayParts { get; init; } =
            System.Collections.ObjectModel.ReadOnlyDictionary<string, ModelBreakaway>.Empty;

        public Vector3 BuildingScale { get; init; } = Vector3.One;
        public TerrainFoundationSlab? Slab { get; init; }

        public Basis BuildingBasis(int turns, float progress = 1)
        {
            // Exact axes keep a rotated face on the cell boundary for placement and clearing.
            var x = turns switch { 1 => Vector3.Back, 2 => Vector3.Left, 3 => Vector3.Forward, _ => Vector3.Right };
            return new(x * BuildingScale.X, Vector3.Up * (BuildingScale.Y * progress), x.Cross(Vector3.Up) * BuildingScale.Z);
        }

        private ModelGeometry? _geometry;
        public ModelGeometry Geometry(Node3D visual) => _geometry ??= new(visual);

        public Rect2 GroundBounds(WorldEvent destroyed)
        {
            // A building lost outside the current view may never have had an ActorView.
            if (_geometry is null)
            {
                var visual = CreateVisual();
                try { _geometry = new(visual); }
                finally { visual.Free(); }
            }
            return _geometry.GroundBounds(new Transform3D(BuildingBasis(destroyed.QuarterTurns), Display(destroyed.Position)));
        }

        public Node3D CreateVisual()
        {
            var visual = Scene.Instantiate<Node3D>();
            if (Building is not null)
            {
                visual.Basis = BuildingBasis(0);
                return visual;
            }
            if (WaterDraft is { } draft)
                visual.Position = Vector3.Down * draft;
            else if (ModularVehicle || Aircraft)
                visual.Rotation = new(0, Mathf.Pi, 0);
            return visual;
        }

        public string Idle => Launcher is null ? "MixIdle" : "RpgIdle";
        public string Run => Launcher is null ? "MixRunLowReady" : "RpgRun";
    }

    private static ActorModel LoadModel(UnitDefinition type, UnitPresentationBinding presentation, EffectCatalog effects, ActorScenes scenes)
    {
        // Match variants and lab fixtures inherit the same rig through Presentation.Model.
        string id = presentation.Model ?? type.Id;
        // The bank anchor is rendered by the map as a complete span.
        if (id == "road-bridge") return new(new PackedScene(), false, false, false, 0, null, false, null, null, null);
        string? infantryScene = id switch
        {
            "scout" or "rifleman" => "quaternius/Infantry.tscn",
            "sniper" => "quaternius/Sniper.tscn",
            "rocketeer" => "quaternius/Rocketeer.tscn",
            "uav-operator" => "quaternius/uav-operator.glb",
            "power-armor" => "infantry/PowerArmor.tscn",
            "heavy-gunner" => "infantry/heavy-gunner.glb",
            "flamethrower" => "infantry/flamethrower.glb",
            "rigger" => "infantry/rigger.glb",
            "turret-operator" => "infantry/turret-operator.glb",
            _ => null
        };
        string? modularScene = id switch
        {
            "tank" or "ridge-cannon" => "MediumTank", "ridge-howitzer" => "WheeledArtillery",
            "apc" => "TrackedAPC", "radar-buggy" => "RadarBuggy", "tank-mixed" => "MixedTank", "engineer" => "EngineeringTruck",
            "supply-truck" => "SupplyTruckEmpty", "stealth-truck" => "StealthTruck",
            "mlrs" => "SalvoTruck", "tomahawk" => "CruiseTruck", "scud" => "ScudTruck",
            _ => null
        };
        bool civilian = id.StartsWith("civilian-", StringComparison.Ordinal);
        string? building = id switch
        {
            "supply-center" => "supply-center/supply-center",
            "bunker" => "infrastructure/bunker",
            _ when civilian => $"civilian/{id}-normal",
            "tunnel-entrance" => "infrastructure/tunnel-shallow",
            "mine" => "infrastructure/mine",
            "oil-derrick" => "infrastructure/oil-derrick",
            "barracks" => "production-buildings/barracks",
            "factory" => "production-buildings/factory",
            "headquarters" => "infrastructure/radar",
            "power-plant" => "infrastructure/power-plant",
            "stealth-generator" => "infrastructure/stealth-generator",
            _ => null
        };
        float? waterDraft = id switch { "escort-corvette" => 0.32f, "faceted-destroyer" => 0.365f, _ => null };
        bool aircraft = type.Flight is not null;
        bool rotorcraft = id is "tiltrotor" or "missile-tiltrotor";
        string file = id + ".glb";
        string aircraftFile = id switch
        {
            "tiltrotor" => "Tiltrotor.tscn",
            "fighter" => "Fighter.tscn",
            "quad-drone-grenade" => "QuadDroneGrenade.tscn",
            "bomber" => "Bomber.tscn",
            _ => file
        };
        string path = infantryScene is not null ? "res://assets/" + infantryScene
            : aircraft ? "res://assets/vehicles/" + aircraftFile
            : waterDraft.HasValue ? $"res://assets/naval/{id}.tscn" : building is not null ? $"res://assets/{building}.glb" : modularScene is null
            ? "res://assets/quaternius/" + file : $"res://assets/vehicles/{modularScene}.tscn";
        float units = 1;
        var scene = building is null ? scenes.Load(path, ActorDimensions.For(id), out units)
            : GD.Load<PackedScene>(path) ?? throw new InvalidOperationException($"Cannot load model {path}.");
        // Local anchors in the imported first shot pose, before conversion to cells.
        Vector3? shoulder = id switch
        {
            "rigger" => new(-0.119028f, 1.637639f, 1.171944f),
            "rifleman" => new(-0.065542f, 1.476444f, 0.639028f),
            "sniper" => new(-0.025806f, 1.529806f, 0.977056f),
            "rocketeer" => new(-0.286319f, 1.402736f, 0.314556f),
            _ => null
        };
        bool articulated = modularScene is "MediumTank" or "WheeledArtillery" or "TrackedAPC" or "RadarBuggy" or "MixedTank";
        var turret = modularScene is not null ? type.Weapons.FirstOrDefault() : null;
        var sample = scene.Instantiate<Node3D>();
        try
        {
            var payload = aircraft ? sample.FindChild("Payload", recursive: true, owned: false) as Node3D : null;
            var payloadTransform = Transform3D.Identity;
            for (var part = payload; part is not null && part != sample; part = part.GetParent<Node3D>())
                payloadTransform = part.Transform * payloadTransform;
            var bounds = ActorDimensions.Measure(sample);
            var scale = building is not null && type.Footprint is not null ? FitBuilding(bounds, type) : Vector3.One;
            float radius = building is not null ? Math.Max(type.Body.HalfWidth, type.Body.HalfHeight) / (float)CellSize :
                infantryScene is not null ? bounds.Size.Y * .25f : Math.Max(bounds.Size.X, bounds.Size.Z) * .5f;
            var model = new ActorModel(scene, infantryScene is not null, modularScene is not null, id == "engineer",
                radius,
                id is "rocketeer" ? type.Weapons[0].Weapon : null,
                id is "rifleman" or "sniper", shoulder * units, building is null ? null : presentation.Name, waterDraft * units)
            {
                BuildingScale = scale,
                Slab = id is "supply-center" or "barracks" && type.Footprint is { } footprint
                    ? TerrainFoundationSlab.Extract(sample, scale, footprint) : null,
                Height = bounds.Size.Y * scale.Y,
                Packs = id == "turret-operator" ? type.Weapons.Select(m => PackModel.Load(type, m, effects, scenes, units)).ToArray() : null,
                Rigger = id == "rigger" ? type.Weapons[0].Weapon : null,
                Gunner = id is "heavy-gunner" or "flamethrower" ? type.Weapons[0].Weapon : null,
                // power-armor-v007/heavy/events.json, Carry-local offset in GLB units.
                CarryOffset = id == "heavy-gunner" ? new Vector3(.86132085f, 0, .388782f) * units : null,
                LoadedScene = modularScene == "SupplyTruckEmpty" ? scenes.Load("res://assets/vehicles/SupplyTruckLoaded.tscn", units) : null,
                LoadedCargo = modularScene == "SupplyTruckEmpty" ? scenes.Load("res://assets/vehicles/military-truck-cargo-loaded.glb", units) : null,
                Barrel = articulated ? BarrelRig.Read(sample) : null,
                TurretMount = turret,
                Recoil = turret is null ? null : effects.Weapons.GetValueOrDefault(turret.Weapon.Id)?.Recoil,
                Rack = turret is not null && effects.Weapons.GetValueOrDefault(turret.Weapon.Id)?.MountedRocket is { } mounted
                    ? RocketRack.Read(sample, mounted) : null,
                Aircraft = aircraft,
                FixedWing = type.Flight?.Mode == FlightMode.ForwardFlight,
                AttackDive = type.Flight?.AttackAltitude.HasValue == true,
                WingStores = aircraft && type.Weapons.Any(m => effects.Weapons[m.Weapon.Id].AirLaunchDelayTicks.HasValue),
                PayloadPath = payload is null ? null : sample.GetPathTo(payload),
                PayloadOffset = payloadTransform.Origin,
                Rotorcraft = rotorcraft,
                BreakawayParts = ReadBreakawayParts(sample, path)
            };
            if (!civilian) return model;
            return model with
            {
                GarrisonMask = type.StateMask("garrisoned"),
                Garrison = model with { Scene = Variant("garrison") },
                Damaged = model with { Scene = Variant("damaged") }
            };

            PackedScene Variant(string state) => GD.Load<PackedScene>($"res://assets/civilian/{id}-{state}.glb")
                ?? throw new InvalidOperationException($"Missing {id} model for {state}.");
        }
        finally { sample.Free(); }
    }

    private sealed record RocketRack(Vector3 Socket, Vector3 Tail, Transform3D Rest, Transform3D ToParent,
        NodePath ReadyPath, MountedRocketStyle Style)
    {
        public Transform3D Pose(float phase)
        {
            var turn = new Basis(Vector3.Right, Mathf.DegToRad((float)Style.LaunchPitch) * phase);
            return new(turn * Rest.Basis, Tail + turn * (Rest.Origin - Tail));
        }

        public static RocketRack Read(Node3D model, MountedRocketStyle style)
        {
            var socket = model.GetNode<Node3D>("HullShell/TurretSocket");
            var missile = (Node3D)socket.FindChild("ReadyMissile", recursive: true, owned: false);
            var marker = (Node3D)socket.FindChild("ProjectileOrigin", recursive: true, owned: false);
            return new(socket.Position, InSocket(marker).Origin, InSocket(missile),
                InSocket(missile.GetParent<Node3D>()).AffineInverse(), model.GetPathTo(missile), style);

            Transform3D InSocket(Node3D node)
            {
                var pose = Transform3D.Identity;
                while (node != socket)
                {
                    pose = node.Transform * pose;
                    node = node.GetParent<Node3D>();
                }
                return pose;
            }
        }
    }

    private sealed record BarrelRig(Vector3 Socket, Vector3 Pivot, Vector3 Bore, Vector3[] Outlets)
    {
        public const string PivotPath = "Turret/TurretShell/BarrelPivot";
        public float RestPitch => Mathf.Atan2(Bore.Y, -Bore.Z);

        public static BarrelRig Read(Node3D model)
        {
            var socket = model.GetNode<Node3D>("HullShell/TurretSocket");
            var pivot = (Node3D)socket.FindChild("BarrelPivot", recursive: true, owned: false);
            var barrel = pivot.GetNode<Node3D>("Barrel");
            var muzzle = barrel.GetNode<Node3D>("ProjectileOrigin");
            var outlets = barrel.GetChildren().OfType<Node3D>().Where(node => node.Name.ToString().StartsWith("Outlet", StringComparison.Ordinal))
                .OrderBy(node => node.Name.ToString(), StringComparer.Ordinal).Select(node => node.Position).ToArray();
            return new(socket.Position, pivot.Position, muzzle.Position, outlets);
        }

        public static (Vector3 Forward, float Pitch) Aim(Vector3 direction, Vector3 normal, Vector3 fallback)
        {
            float rise = direction.Dot(normal);
            var tangent = direction - normal * rise;
            float length = tangent.Length();
            return (length > 0.0001f ? tangent / length : fallback, Mathf.Atan2(rise, length));
        }
    }

    private static TorusMesh RingMesh(Color color) => new()
    {
        InnerRadius = 0.88f,
        OuterRadius = 1,
        Rings = 32,
        RingSegments = 8,
        Material = new StandardMaterial3D { AlbedoColor = color, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded }
    };

    private static Vector3 Display(WorldPosition point) => new Vector3(point.X, point.Elevation, point.Y) / CellSize;

    private static Vector3 FitBuilding(Aabb bounds, UnitDefinition type)
    {
        var footprint = type.Footprint!;
        var extent = bounds.Position.Abs().Max(bounds.End.Abs());
        // Only shrink oversized axes. The geometric mean keeps the height proportional.
        float x = Mathf.Min(1, footprint.HalfWidth / (float)CellSize / extent.X);
        float z = Mathf.Min(1, footprint.HalfHeight / (float)CellSize / extent.Z);
        return new(x, Mathf.Sqrt(x * z), z);
    }

    // Buildings and contact silhouettes have a rigid mesh hierarchy. Cache its local
    // geometry per model, keeping position, rotation and construction scale per instance.
    private sealed class ModelGeometry
    {
        private readonly List<(Transform3D Local, TriangleMesh Mesh)> _meshes = [];
        private Aabb _bounds;
        public float Roof { get; }

        public Rect2 GroundBounds(Node3D visual) => GroundBounds(visual.GlobalTransform);

        public Rect2 GroundBounds(Transform3D transform)
        {
            var box = transform * _bounds;
            return new(box.Position.X, box.Position.Z, box.Size.X, box.Size.Z);
        }

        public ModelGeometry(Node3D visual)
        {
            AddMeshes(visual, Transform3D.Identity);
            Roof = (visual.Transform * _bounds).End.Y;
        }

        private void AddMeshes(Node3D node, Transform3D local)
        {
            if (node is MeshInstance3D { Mesh: { } mesh } && mesh.GenerateTriangleMesh() is { } triangles)
            {
                var bounds = local * mesh.GetAabb();
                _bounds = _meshes.Count == 0 ? bounds : _bounds.Merge(bounds);
                _meshes.Add((local, triangles));
            }
            foreach (var child in node.GetChildren())
                if (child is Node3D spatial) AddMeshes(spatial, local * spatial.Transform);
        }

        public Vector3? Hit(Transform3D transform, Vector3 origin, Vector3 direction)
        {
            if (!TerrainSurface.IntersectsRay(transform * _bounds, origin, direction)) return null;
            Vector3? nearest = null;
            float distance = float.PositiveInfinity;
            foreach (var (part, mesh) in _meshes)
            {
                var world = transform * part;
                var local = world.AffineInverse();
                using var hit = mesh.IntersectRay(local * origin, (local.Basis * direction).Normalized());
                if (hit.Count == 0) continue;
                var point = world * hit["position"].AsVector3();
                float candidate = origin.DistanceSquaredTo(point);
                if (candidate >= distance) continue;
                nearest = point;
                distance = candidate;
            }
            return nearest;
        }
    }

    private sealed class ActorView
    {
        private readonly MeshInstance3D _ring;
        private readonly AnimationPlayer? _animation;
        private long _motionStart;
        public RiggerView? Rigger { get; }
        public PackView? Pack { get; private set; }
        private readonly Skeleton3D? _gunnerRig;
        private readonly int _gunnerSocket;
        public Vector3? GunnerFlash { get; private set; }
        private readonly Node3D? _turret;
        private readonly Node3D? _emptyCargo, _loadedCargo;
        public bool CarryingSupply => _loadedCargo?.Visible == true;
        public Node3D? Payload { get; }
        private readonly Vector3 _payloadRest;
        private readonly Node3D? _gun;
        private readonly Node3D? _barrelPivot;
        private readonly Node3D? _readyMissile;
        private readonly Vector3 _gunMount;
        private readonly Node3D? _leftRotor, _rightRotor;
        private WorldEvent? _barrelShot;
        private double? _turretTime, _pitchTime;
        private AircraftBank _bank;
        private float _pitch;
        private readonly Node3D _visual;
        private readonly Vector3 _visualRestPosition, _visualRestRotation;
        private readonly Label3D? _buildingLabel;
        private readonly float _labelHalfWidth;
        public Node3D Visual => _visual;
        public bool Marked => _ring.Visible;
        private (uint Owner, bool Selected)? _marker;
        private readonly ActorModel _model;
        public ActorModel Model => _model;
        private bool? _moving;

        public Node3D Node { get; } = new();
        public int Type { get; }
        public EntityPose Pose { get; private set; }
        public uint Owner => Pose.Presentation.Owner;
        public bool IsBuilding => _buildingLabel is not null;
        public Vector3 LabelCenter => _buildingLabel!.GlobalPosition;
        public Vector3 PickCenter => Node.Position + Node.Basis.Y * (IsBuilding ? .55f : _model.Height * .5f);

        public Vector3 BarAnchor(Vector3 cameraUp) => IsBuilding
            ? LabelCenter + cameraUp * 0.30f
            : PickCenter + cameraUp * (Math.Max(_model.Height * .5f, _model.Radius) + .05f);

        public void ApplyHit(float pulse)
        {
            _visual.Position = _visualRestPosition + Vector3.Down * (0.045f * pulse);
            _visual.Rotation = _visualRestRotation + new Vector3(-0.044f * pulse, 0, 0);
        }

        public void CopyWreckPose(Node3D wreckVisual, string? detached)
        {
            foreach (var part in new[] { _turret, _barrelPivot, _gun, _leftRotor, _rightRotor })
                if (part is not null && wreckVisual.GetNodeOrNull<Node3D>(_visual.GetPathTo(part)) is { } copy)
                    copy.Transform = part.Transform;
            if (detached is null) return;
            var source = _visual.GetNode<Node3D>(detached);
            foreach (var node in source.FindChildren("*", "Node3D", recursive: true, owned: false).OfType<Node3D>())
                wreckVisual.GetNode<Node3D>(_visual.GetPathTo(node)).Transform = node.Transform;
            for (Node3D? node = source; node is not null && node != _visual; node = node.GetParent() as Node3D)
                wreckVisual.GetNode<Node3D>(_visual.GetPathTo(node)).Transform = node.Transform;
        }

        public ActorView(ActorModel model, int type)
        {
            _model = model;
            Type = type;
            _visual = model.CreateVisual();
            Node.AddChild(_visual);
            if (model.Gunner is not null)
            {
                _gunnerRig = _visual.GetNode<Skeleton3D>("Frame/Skeleton3D");
                _gunnerSocket = _gunnerRig.FindBone(model.CarryOffset.HasValue ? "Carry" : "Glow");
                if (_gunnerSocket < 0) throw new InvalidOperationException("Missing HeavyFire socket.");
            }
            if (model.Building is { } building)
            {
                float roof = model.Geometry(_visual).Roof;
                _buildingLabel = new Label3D
                {
                    Text = building, Position = new(0, roof + 0.3f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                    PixelSize = .012f * Mathf.Max(.8f, Mathf.Sqrt(model.BuildingScale.Y)), FontSize = 32, OutlineSize = 8
                };
                Node.AddChild(_buildingLabel);
                _labelHalfWidth = (ThemeDB.FallbackFont.GetStringSize(building, fontSize: _buildingLabel.FontSize).X / 2 +
                    _buildingLabel.OutlineSize) * _buildingLabel.PixelSize;
            }
            else if (model.ModularVehicle)
            {
                _turret = _visual.FindChild("TurretSocket", recursive: true, owned: false) as Node3D
                    ?? throw new InvalidOperationException("The modular vehicle is missing its turret socket.");
                if (model.LoadedCargo is { } cargo)
                {
                    _emptyCargo = _turret.GetNode<Node3D>("Cargo");
                    _loadedCargo = cargo.Instantiate<Node3D>();
                    _loadedCargo.Visible = false;
                    _turret.AddChild(_loadedCargo);
                }
                if (model.Rack is { } rack) _readyMissile = _visual.GetNode<Node3D>(rack.ReadyPath);
                if (model.Barrel is not null)
                {
                    _barrelPivot = (Node3D)_turret.FindChild("BarrelPivot", recursive: true, owned: false);
                    _gun = _barrelPivot.GetNode<Node3D>("Barrel");
                    _gunMount = _gun.Position;
                }
            }
            else if (model.Aircraft)
            {
                if (model.WingStores &&
                    _visual.FindChild("LandingGear", recursive: true, owned: false) is Node3D gear) gear.Visible = false;
                if (model.PayloadPath is { } payloadPath)
                {
                    Payload = _visual.GetNode<Node3D>(payloadPath);
                    _payloadRest = Payload.Position;
                }
                if (model.Rotorcraft)
                {
                    _leftRotor = (Node3D)_visual.FindChild("RotorLeft", recursive: true, owned: false);
                    _rightRotor = (Node3D)_visual.FindChild("RotorRight", recursive: true, owned: false);
                }
            }
            _visualRestPosition = _visual.Position;
            _visualRestRotation = _visual.Rotation;
            if (model.Building is null && !model.WaterDraft.HasValue && !model.Aircraft)
                _animation = _visual.FindChild("AnimationPlayer", recursive: true, owned: false) as AnimationPlayer
                    ?? throw new InvalidOperationException("The unit model is missing its animation player.");
            if (model.Rigger is { } carbine) Rigger = new(_visual, _animation!, carbine);
            if (model.ModularVehicle)
                _animation!.GetAnimation("Drive").LoopMode = Animation.LoopModeEnum.Linear;
            if (model.Infantry)
            {
                _animation!.GetAnimation(model.Idle).LoopMode = Animation.LoopModeEnum.Linear;
                _animation.GetAnimation(model.Run).LoopMode = Animation.LoopModeEnum.Linear;
                if (model.Rifle) _animation.GetAnimation("MixAim").LoopMode = Animation.LoopModeEnum.Linear;
            }

            _ring = new MeshInstance3D
            {
                Position = new(0, 0.04f, 0),
                Scale = new(model.Radius + 0.14f, 0.45f, model.Radius + 0.14f),
                Visible = false
            };
            Node.AddChild(_ring);
        }

        public Vector3? HitBuilding(Vector3 origin, Vector3 direction) =>
            _model.Geometry(_visual).Hit(_visual.GlobalTransform, origin, direction);

        public bool HitsBuildingLabel(Camera3D camera, Vector2 pixel)
        {
            var center = LabelCenter;
            if (camera.IsPositionBehind(center)) return false;
            var screen = camera.UnprojectPosition(center);
            var width = screen.DistanceTo(camera.UnprojectPosition(center + camera.GlobalBasis.X * _labelHalfWidth));
            var height = screen.DistanceTo(camera.UnprojectPosition(center + camera.GlobalBasis.Y * (_buildingLabel!.PixelSize * 22.5f)));
            return new Rect2(screen - new Vector2(width, height), new Vector2(2 * width, 2 * height)).HasPoint(pixel);
        }

        public void SetMarker(Mesh marker, bool selected)
        {
            if (_marker == (Owner, selected)) return;
            _marker = (Owner, selected);
            if (selected) _ring.Mesh = marker;
            _ring.Visible = selected;
            if (_buildingLabel is not null)
                _buildingLabel.Modulate = selected ? new Color("#84efb9") : TerminalStyle.TeamColor(Owner).Lightened(0.35f);
        }

        public float PickRadius(Camera3D camera, Vector2 screenCenter)
        {
            float width = screenCenter.DistanceTo(camera.UnprojectPosition(PickCenter + camera.Basis.X * (_model.Radius + 0.12f)));
            float halfHeight = screenCenter.DistanceTo(camera.UnprojectPosition(Node.Position));
            return Math.Max(12, Math.Max(width, halfHeight));
        }

        public void Apply(EntityPose pose, float alpha, TerrainSurface terrain, long tick = 0, WeaponPose weapon = default,
            int tickRate = 25, WorldEvent? barrelShot = null)
        {
            if (_loadedCargo is not null && CarryingSupply != (pose.Supply.Amount > 0))
            {
                _loadedCargo.Visible = pose.Supply.Amount > 0;
                _emptyCargo!.Visible = !_loadedCargo.Visible;
            }
            Pose = pose;
            Node.Position = Display(pose.Previous).Lerp(Display(pose.Current), alpha);
            if (_model.Building is not null)
            {
                var basis = _model.BuildingBasis(pose.QuarterTurns, pose.Construction.Active
                    ? 0.2f + 0.8f * pose.Construction.Work / pose.Construction.Required : 1);
                if (_visual.Basis != basis) _visual.Basis = basis;
                return;
            }
            var before = pose.Presentation.PreviousBodyFacing;
            var after = pose.Presentation.BodyFacing;
            bool moving = pose.Previous != pose.Current;
            if (_model.Aircraft)
            {
                if (Payload is { } payload)
                {
                    bool loaded = pose.Ammo.Count == 0 || pose.Ammo[0].Remaining > 0;
                    double remaining = weapon.ReadyTick - tick - alpha;
                    bool feeding = weapon.Reloading && remaining is >= 0 and < 3 && weapon.Animation.StartTick != tick;
                    payload.Visible = loaded && (!weapon.Reloading || feeding);
                    payload.Position = _payloadRest + Vector3.Up * (feeding ? 0.18f * Mathf.SmoothStep(0, 3, (float)remaining) : 0);
                }
                float yaw = Mathf.LerpAngle(Mathf.Atan2(before.X, before.Y), Mathf.Atan2(after.X, after.Y), alpha);
                Node.Basis = new Basis(Vector3.Up, yaw);
                if (_model.AttackDive)
                {
                    var travel = Display(pose.Current) - Display(pose.Previous);
                    float desired = Mathf.Clamp(Mathf.Atan2(-travel.Y, new Vector2(travel.X, travel.Z).Length()), -0.26f, 0.25f);
                    double now = tick + (double)alpha;
                    float elapsed = (float)Math.Max(0, now - (_pitchTime ?? now));
                    _pitchTime = now;
                    _pitch = Mathf.MoveToward(_pitch, desired, elapsed * 0.055f);
                    Node.Basis *= new Basis(Vector3.Right, _pitch);
                }
                if (_model.FixedWing)
                    Node.Basis *= new Basis(Vector3.Back, _bank.Update(pose, tick + (double)alpha, tickRate));
                float spin = (float)((tick + (double)alpha) % 500 / tickRate * 38);
                if (_leftRotor is { } left) left.Rotation = new(0, spin, 0);
                if (_rightRotor is { } right) right.Rotation = new(0, -spin, 0);
                return;
            }
            var normal = terrain.NormalAt(pose.Current);
            if (moving && alpha < 1)
                normal = terrain.NormalAt(pose.Previous).Lerp(normal, alpha).Normalized();
            bool rocketShot = _model.Launcher is not null && !moving &&
                pose.Order is not { Kind: UnitActionKind.Move or UnitActionKind.AttackMove,
                    Phase: OrderPhase.Moving or OrderPhase.Approaching or OrderPhase.Waiting or OrderPhase.Withdrawing } &&
                (weapon.WindupEndTick > tick || weapon.Animation is { DurationTicks: > 0 } && weapon.Animation.IsActive(tick));
            bool firing = weapon.Animation.DurationTicks > 0 && weapon.Animation.IsActive(tick);
            bool rifleShot = _model.Rifle && !moving && firing;
            bool rifleAim = _model.Rifle && !moving && (weapon.WindupEndTick > tick || weapon.Target != default);
            bool gunnerShot = (_model.Gunner is not null || Rigger is not null) && !moving && (weapon.WindupEndTick > tick || firing);
            if ((rocketShot || rifleShot || gunnerShot) && weapon.Facing != default)
                before = after = weapon.Facing;
            else if ((rifleAim || ((_model.Gunner is not null || Rigger is not null) && !moving && weapon.Target != default)) && weapon.Facing != default)
            {
                before = weapon.PreviousFacing == default ? weapon.Facing : weapon.PreviousFacing;
                after = weapon.Facing;
            }
            float bodyHeading = Mathf.LerpAngle(Mathf.Atan2(before.X, before.Y), Mathf.Atan2(after.X, after.Y), alpha);
            if (_model.Infantry)
                Node.Basis = new Basis(Vector3.Up, bodyHeading);
            else
            {
                var forward = AlongSlope(bodyHeading, normal);
                Node.Basis = new Basis(normal.Cross(forward).Normalized(), normal, forward);
            }
            _ring.Quaternion = new Quaternion(Vector3.Up, Node.Basis.Inverse() * normal);
            if (Rigger is not null) return; // Resolved after the target poses are current.
            if (_model.Packs is { } packs)
            {
                var kit = packs[weapon.Mount];
                if (Pack?.Model != kit)
                {
                    Pack?.Root.Free();
                    Pack = new PackView(_visual, kit);
                }
                Pack.Apply(_animation!, weapon, moving, firing, tick, alpha, tickRate, bodyHeading);
                return;
            }
            UpdateTurret(pose, weapon, normal, moving, firing, tick, alpha, tickRate, barrelShot);

            if (_model.Gunner is { } gunner)
            {
                UpdateGunner(gunner, weapon, tick, alpha, tickRate, moving, gunnerShot);
                return;
            }
            if (_animation is null) return;
            if (_model.Rifle)
            {
                string clip = rifleShot ? "MixFire" : moving ? _model.Run : rifleAim ? "MixAim" : _model.Idle;
                if (_animation.AssignedAnimation != clip || !_animation.IsPlaying())
                    _animation.Play(clip, rifleShot ? 0 : 0.1, rifleShot ? 0 : 1);
                if (rifleShot)
                {
                    // A frame can skip a whole shot. Sampling the published start tick avoids replaying its recoil late.
                    double age = (tick - weapon.Animation.StartTick + alpha) / tickRate;
                    _animation.Seek(Math.Min(age, _animation.CurrentAnimationLength), update: true);
                }
                return;
            }
            if (_model.Launcher is { } launcher)
            {
                string clip = rocketShot ? "RpgFire" : moving ? _model.Run : _model.Idle;
                if (_animation.AssignedAnimation != clip || !_animation.IsPlaying())
                    _animation.Play(clip, rocketShot ? 0 : 0.10, rocketShot ? 0 : 1);
                if (rocketShot)
                {
                    const double LaunchSeconds = 5.0 / 30;
                    double time = tick + alpha;
                    double poseTime = weapon.WindupEndTick > tick
                        ? LaunchSeconds * (1 - Math.Clamp((weapon.WindupEndTick - time) / launcher.WindupTicks, 0, 1))
                        : LaunchSeconds + (_animation.CurrentAnimationLength - LaunchSeconds) *
                            Math.Clamp((time - weapon.Animation.StartTick) / weapon.Animation.DurationTicks, 0, 1);
                    _animation.Seek(poseTime, update: true);
                }
                return;
            }
            if (_model.ModularVehicle && moving)
            {
                long alongBody = (long)(pose.Current.X - pose.Previous.X) * after.X + (long)(pose.Current.Y - pose.Previous.Y) * after.Y;
                _animation.SpeedScale = alongBody < 0 ? -1 : 1;
            }
            if (_moving == moving) return;
            _moving = moving;
            if (_model.Infantry)
                _animation.Play(moving ? _model.Run : _model.Idle, 0.12, moving ? 0.95f : 1f);
            else if (moving) _animation.Play(_model.ModularVehicle ? "Drive" : "TankArmature|Tank_Forward");
            else _animation.Stop(keepState: true);
        }


        // HeavyFire starts in MixIdle. The 11 sampled positions span frames 12..72 at 30 Hz.
        // PerBurst keeps a single start tick even if several shots arrive in one presentation frame.
        private void UpdateGunner(WeaponDefinition gunner, WeaponPose weapon, long tick, float alpha, int tickRate,
            bool moving, bool firing)
        {
            if (_moving != moving || firing || (!moving && weapon.Target != default))
                _motionStart = tick;
            _moving = moving;
            double time = tick + (double)alpha;
            string clip = moving ? _model.Run : _model.Idle;
            double elapsed = (time - _motionStart) / tickRate;
            double seconds = moving ? elapsed * 0.95 % 0.6 : elapsed % 3;
            if (firing)
            {
                clip = "HeavyFire";
                seconds = weapon.WindupEndTick > tick
                    ? 0.4 * Math.Clamp(1 - (weapon.WindupEndTick - time) / gunner.WindupTicks, 0, 1)
                    : 0.4 + 2.6 * Math.Clamp((time - weapon.Animation.StartTick) / weapon.Animation.DurationTicks, 0, 1);
            }
            else if (!moving && elapsed % 15 >= 12)
                clip = "HeavyRest";
            if (_animation!.AssignedAnimation != clip || !_animation.IsPlaying())
                _animation.Play(clip, 0, 0);
            _animation.Seek(seconds, update: true);
            // Sample after Seek, in the same scaled pose as the rendered mesh.
            GunnerFlash = firing && seconds >= 0.4
                ? _gunnerRig!.ToGlobal(_gunnerRig.GetBoneGlobalPose(_gunnerSocket) * (_model.CarryOffset ?? Vector3.Zero))
                : null;
        }

        private void UpdateTurret(EntityPose pose, WeaponPose weapon, Vector3 normal, bool moving, bool firing,
            long tick, float alpha, int tickRate, WorldEvent? barrelShot)
        {
            if (_turret is null) return;
            if (_model.TurretMount is not { } mount)
            {
                _turret.Rotation = new(0, _model.Crane && pose.WeaponCount == 0 ? Mathf.Pi : 0, 0);
                return;
            }

            double time = tick + (double)alpha;
            if (_model.Rack is { } rack && _readyMissile is { } missile)
            {
                float phase = weapon.WindupEndTick > 0 && mount.Weapon.WindupTicks > 0
                    ? Mathf.SmoothStep(0, 1, 1 - (float)((weapon.WindupEndTick - time) / mount.Weapon.WindupTicks)) : 0;
                missile.Visible = !weapon.Reloading;
                if (missile.Visible) missile.Transform = rack.ToParent * rack.Pose(phase);
            }
            if (barrelShot.HasValue) _barrelShot = barrelShot;
            bool travelling = moving || pose.Order.Phase is OrderPhase.Moving or OrderPhase.Approaching or OrderPhase.Withdrawing;
            bool canAim = _model.Rack is not { Style.FollowsBody: true } && (!travelling || mount.FireWhileMoving);
            bool followsMountFacing = mount.Weapon is { Projectile: ProjectileKind.Missile, TrackRadar: true } &&
                _model.Rack is not { Style.FollowsBody: true } && weapon.Facing != default;
            var direction = canAim && weapon.LaunchAim is { } tangent ? Display(tangent).Normalized() : Vector3.Zero;
            bool released = false;
            if ((canAim || followsMountFacing) && _barrelShot is { } shot && shot.Tick == tick)
            {
                var heading = shot.Departure.MountFacing;
                direction = mount.Weapon.Projectile == ProjectileKind.Missile && heading != default
                    ? AlongSlope(Mathf.Atan2(heading.X, heading.Y), normal)
                    : LaunchDirection(mount.Weapon, shot.SourcePosition, shot.Position);
                released = true;
            }

            var forward = Node.Basis.Z;
            float pitch = 0;
            if (direction != Vector3.Zero)
            {
                var aim = BarrelRig.Aim(direction, normal, Node.Basis.Z);
                forward = aim.Forward;
                pitch = aim.Pitch;
            }
            else if (followsMountFacing)
                forward = AlongSlope(Mathf.LerpAngle(Mathf.Atan2(weapon.PreviousFacing.X, weapon.PreviousFacing.Y),
                    Mathf.Atan2(weapon.Facing.X, weapon.Facing.Y), alpha), normal);
            else if (canAim && (weapon.Target != default || weapon.WindupEndTick > tick ||
                pose.Order is { Kind: UnitActionKind.ForceFire, Phase: OrderPhase.Engaging }))
                forward = AlongSlope(Mathf.Atan2(weapon.Facing.X, weapon.Facing.Y), normal);
            var local = Node.Basis.Inverse() * forward;
            float yaw = Mathf.Atan2(local.X, local.Z);

            float elapsed = (float)Math.Max(0, time - (_turretTime ?? time - 1));
            _turretTime = time;
            const int HeadingUnitsPerTurn = 1024;
            int turnRate = mount.TurnRate > 0 ? mount.TurnRate : 20;
            float step = elapsed * turnRate * Mathf.Tau / HeadingUnitsPerTurn;
            // Keep the muzzle aligned with the actual release sample, even when the renderer skips a frame.
            _turret.Rotation = new(0, released || followsMountFacing ? yaw : Mathf.RotateToward(_turret.Rotation.Y, yaw, step), 0);
            if (_model.Barrel is not { } barrel) return;
            if (direction != Vector3.Zero) pitch -= barrel.RestPitch;
            _barrelPivot!.Rotation = new(released ? pitch : Mathf.MoveToward(_barrelPivot.Rotation.X, pitch, step), 0, 0);

            float age = (tick - weapon.Animation.StartTick + alpha) / tickRate;
            float displacement;
            if (_model.Recoil is { } recoil)
            {
                long shotTick = _barrelShot?.Tick ?? long.MinValue;
                if (firing) shotTick = Math.Max(shotTick, weapon.Animation.StartTick);
                displacement = shotTick == long.MinValue ? 0 : recoil.Displacement((time - shotTick) / tickRate);
            }
            else
            {
                float kick = firing ? Math.Clamp(age / 0.025f, 0, 1) * Math.Clamp((0.16f - age) / 0.135f, 0, 1) : 0;
                displacement = kick * (mount.Weapon.Projectile == ProjectileKind.Hitscan ? 0.03f : 0.12f);
            }
            _gun!.Position = _gunMount - new Vector3(0, barrel.Bore.Y, barrel.Bore.Z).Normalized() * displacement;
        }
    }

    private static Vector3 AlongSlope(float heading, Vector3 normal)
    {
        float x = Mathf.Sin(heading), z = Mathf.Cos(heading);
        return new Vector3(x, -(normal.X * x + normal.Z * z) / normal.Y, z).Normalized();
    }
}
