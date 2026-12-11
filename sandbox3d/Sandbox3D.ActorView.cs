using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private sealed record ActorModel(PackedScene Scene, bool Infantry, bool ModularVehicle, bool Crane, float Radius,
        WeaponDefinition? Launcher, bool Rifle, Vector3? ShoulderMuzzle, (Vector3 Pivot, Vector3 Tip)? TurretMuzzle,
        string? Building, float? WaterDraft)
    {
        public string Idle => Launcher is null ? "MixIdle" : "RpgIdle";
        public string Run => Launcher is null ? "MixRunLowReady" : "RpgRun";
    }

    private static ActorModel LoadModel(UnitDefinition type, string name)
    {
        string? infantryScene = type.Id switch
        {
            "scout" or "rifleman" => "Infantry.tscn", "sniper" => "Sniper.tscn", "rocketeer" or "match-infantry" => "Rocketeer.tscn",
            "uav-operator" => "uav-operator.glb", _ => null
        };
        string? modularScene = type.Id switch
        {
            "tank" or "ridge-cannon" => "MediumTank", "ridge-howitzer" => "WheeledArtillery",
            "apc" => "TrackedAPC", "engineer" or "match-engineer" => "EngineeringTruck",
            "match-truck" => "SupplyTruckEmpty", _ => null
        };
        string? building = type.Id switch
        {
            "match-depot" => "supply-center/supply-center",
            "match-mine" => "infrastructure/mine",
            "match-barracks" => "production-buildings/barracks",
            _ => null
        };
        float? waterDraft = type.Id switch { "escort-corvette" => 0.32f, "faceted-destroyer" => 0.365f, _ => null };
        string file = infantryScene ?? type.Id + ".glb";
        string path = waterDraft.HasValue ? "res://assets/naval/" + file : building is not null ? $"res://assets/{building}.glb" : modularScene is null
            ? "res://assets/quaternius/" + file : $"res://assets/vehicles/{modularScene}.tscn";
        var scene = GD.Load<PackedScene>(path)
            ?? throw new InvalidOperationException($"Cannot load model {path}.");
        // Infantry anchors are sampled from the first shot pose at display scale.
        Vector3? shoulder = type.Id switch
        {
            "rifleman" => new(-0.04719f, 1.06304f, 0.46010f),
            "sniper" => new(-0.01858f, 1.10146f, 0.70348f),
            "rocketeer" or "match-infantry" => new(-0.20615f, 1.00997f, 0.22648f),
            _ => null
        };
        // TurretSocket and ProjectileOrigin from the modular scenes, with the hull facing +Z.
        (Vector3 Pivot, Vector3 Tip)? cannon = type.Id switch
        {
            "ridge-cannon" => (new(0, 0.576f, 0), new(0, 0.341f, 1.474f)),
            "ridge-howitzer" => (new(0, 0.758f, -0.52f), new(0, 0.643f, 2.313f)),
            _ => null
        };
        return new ActorModel(scene, infantryScene is not null, modularScene is not null, type.Id == "engineer",
            Math.Max(type.Body.HalfWidth, type.Body.HalfHeight) / (float)CellSize,
            type.Id is "rocketeer" or "match-infantry" ? type.Weapons[0].Weapon : null,
            type.Id is "rifleman" or "sniper", shoulder, cannon, building is null ? null : name, waterDraft);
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

    private sealed class ActorView
    {
        private readonly MeshInstance3D _ring;
        private readonly AnimationPlayer? _animation;
        private readonly Node3D? _turret;
        private readonly Node3D? _gun;
        private readonly Vector3 _gunMount;
        private readonly Node3D _visual;
        private readonly List<(MeshInstance3D Node, TriangleMesh Mesh)> _buildingMeshes = [];
        private readonly Label3D? _buildingLabel;
        private readonly float _labelHalfWidth;
        private Mesh? _marker;
        private readonly ActorModel _model;
        private bool? _moving;

        public Node3D Node { get; } = new();
        public int Type { get; }
        public EntityPose Pose { get; private set; }
        public uint Owner => Pose.Presentation.Owner;
        public bool IsBuilding => _buildingLabel is not null;
        public Vector3 LabelCenter => _buildingLabel!.GlobalPosition;
        public Vector3 PickCenter => Node.Position + Node.Basis.Y * (_model.Building is not null ? 0.55f : _model.Infantry ? 0.65f : 0.28f);

        public ActorView(ActorModel model, int type)
        {
            _model = model;
            Type = type;
            _visual = model.Scene.Instantiate<Node3D>();
            Node.AddChild(_visual);
            if (model.Building is { } building)
            {
                float roof = AddBuildingMeshes(_visual, _visual.Transform);
                _buildingLabel = new Label3D
                {
                    Text = building, Position = new(0, roof + 0.3f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                    PixelSize = 0.012f, FontSize = 32, OutlineSize = 8
                };
                Node.AddChild(_buildingLabel);
                _labelHalfWidth = (ThemeDB.FallbackFont.GetStringSize(building, fontSize: _buildingLabel.FontSize).X / 2 +
                    _buildingLabel.OutlineSize) * _buildingLabel.PixelSize;
            }
            else if (model.WaterDraft is { } draft)
            {
                const float scale = 0.42f;
                _visual.Scale = Vector3.One * scale;
                _visual.Position = Vector3.Down * draft * scale;
            }
            else if (model.ModularVehicle)
            {
                _visual.Rotation = new(0, Mathf.Pi, 0);
                _turret = _visual.FindChild("TurretSocket", recursive: true, owned: false) as Node3D
                    ?? throw new InvalidOperationException("The modular vehicle is missing its turret socket.");
                if (model.TurretMuzzle.HasValue)
                {
                    _gun = _turret.GetNode<Node3D>("Turret");
                    _gunMount = _gun.Position;
                }
            }
            else
            {
                _visual.Scale = Vector3.One * (model.Infantry ? 0.72f : 0.12f);
                if (!model.Infantry) _visual.RotationDegrees = new(0, 90, 0);
            }
            if (model.Building is null && !model.WaterDraft.HasValue)
                _animation = _visual.FindChild("AnimationPlayer", recursive: true, owned: false) as AnimationPlayer
                    ?? throw new InvalidOperationException("The unit model is missing its animation player.");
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

        private float AddBuildingMeshes(Node3D node, Transform3D toActor)
        {
            float roof = 0;
            if (node is MeshInstance3D { Mesh: { } mesh } instance && mesh.GenerateTriangleMesh() is { } triangles)
            {
                _buildingMeshes.Add((instance, triangles));
                roof = (toActor * mesh.GetAabb()).End.Y;
            }
            foreach (var child in node.GetChildren())
                if (child is Node3D spatial) roof = Math.Max(roof, AddBuildingMeshes(spatial, toActor * spatial.Transform));
            return roof;
        }

        public Vector3? HitBuilding(Vector3 origin, Vector3 direction)
        {
            Vector3? nearest = null;
            float distance = float.PositiveInfinity;
            foreach (var (node, mesh) in _buildingMeshes)
            {
                var world = node.GlobalTransform;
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

        public bool HitsBuildingLabel(Camera3D camera, Vector2 pixel)
        {
            var center = LabelCenter;
            if (camera.IsPositionBehind(center)) return false;
            var screen = camera.UnprojectPosition(center);
            var width = screen.DistanceTo(camera.UnprojectPosition(center + camera.GlobalBasis.X * _labelHalfWidth));
            var height = screen.DistanceTo(camera.UnprojectPosition(center + camera.GlobalBasis.Y * 0.27f));
            return new Rect2(screen - new Vector2(width, height), new Vector2(2 * width, 2 * height)).HasPoint(pixel);
        }

        public void SetMarker(Mesh? marker, bool selected)
        {
            if (_marker == marker) return;
            _marker = marker;
            if (marker is not null) _ring.Mesh = marker;
            _ring.Visible = marker is not null;
            if (_buildingLabel is not null) _buildingLabel.Modulate = selected ? new Color("#84efb9") : Colors.White;
        }

        public float PickRadius(Camera3D camera, Vector2 screenCenter)
        {
            float width = screenCenter.DistanceTo(camera.UnprojectPosition(PickCenter + camera.Basis.X * (_model.Radius + 0.12f)));
            float halfHeight = screenCenter.DistanceTo(camera.UnprojectPosition(Node.Position));
            return Math.Max(12, Math.Max(width, halfHeight));
        }

        public void Apply(EntityPose pose, float alpha, TerrainSurface terrain, long tick = 0, WeaponPose weapon = default, int tickRate = 25)
        {
            var oldConstruction = Pose.Construction;
            Pose = pose;
            Node.Position = Display(pose.Previous).Lerp(Display(pose.Current), alpha);
            if (_model.Building is not null)
            {
                if (_visual.Rotation.Y != pose.QuarterTurns * -Mathf.Pi / 2)
                    _visual.Rotation = new(0, pose.QuarterTurns * -Mathf.Pi / 2, 0);
                if (oldConstruction != pose.Construction)
                    _visual.Scale = new(1, pose.Construction.Active
                        ? 0.2f + 0.8f * pose.Construction.Work / pose.Construction.Required : 1, 1);
                return;
            }
            var before = pose.Presentation.PreviousBodyFacing;
            var after = pose.Presentation.BodyFacing;
            bool moving = pose.Previous != pose.Current;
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
            if ((rocketShot || rifleShot) && weapon.Facing != default)
                before = after = weapon.Facing;
            else if (rifleAim && weapon.Facing != default)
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
            if (_turret is not null)
            {
                var previousAim = pose.Presentation.PreviousWeaponFacing;
                var aim = pose.Presentation.WeaponFacing;
                if (previousAim == default) previousAim = before;
                if (aim == default) aim = after;
                float heading = Mathf.LerpAngle(Mathf.Atan2(previousAim.X, previousAim.Y), Mathf.Atan2(aim.X, aim.Y), alpha);
                var localAim = Node.Basis.Inverse() * AlongSlope(heading, normal);
                float localHeading = _model.Crane && pose.WeaponCount == 0 ? Mathf.Pi : Mathf.Atan2(localAim.X, localAim.Z);
                _turret.Rotation = new(0, localHeading, 0);
                if (_gun is not null)
                {
                    float age = (tick - weapon.Animation.StartTick + alpha) / tickRate;
                    float kick = firing
                        ? Math.Clamp(age / 0.025f, 0, 1) * Math.Clamp((0.16f - age) / 0.135f, 0, 1) : 0;
                    _gun.Position = _gunMount + Vector3.Back * (kick * 0.12f);
                }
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

    }

    private static Vector3 AlongSlope(float heading, Vector3 normal)
    {
        float x = Mathf.Sin(heading), z = Mathf.Cos(heading);
        return new Vector3(x, -(normal.X * x + normal.Z * z) / normal.Y, z).Normalized();
    }
}
