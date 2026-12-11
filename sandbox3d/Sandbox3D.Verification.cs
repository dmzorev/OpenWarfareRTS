using System.Diagnostics;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private const int VerificationInputDevice = 32767;
    private enum CheckStage { Input, Queue, Detour, Group, Arrive, Stop, Hold, Rocket }
    private static readonly WorldPosition FirstGoal = new(19 * CellSize + 384, 8 * CellSize + 512, TerrainScenario.PlateauElevation);
    private static readonly WorldPosition FinalGoal = new(10 * CellSize + 768, 11 * CellSize + 128, 960);
    private static readonly WorldPosition ValleyGoal = new(9 * CellSize + 384, 18 * CellSize + 640, -416);
    private CheckStage _checkStage;
    private long _checkTick;
    private EntityId _scout, _secondScout, _rocketeer, _target;
    private WorldPosition _secondStart, _groupFirstGoal, _groupSecondGoal;
    private bool _climbed, _descended, _reachedFirstGoal;
    private bool _rocketRan, _rocketAimed;

    private void VerifySmallArms(UnitCatalog catalog, string unitId, int burst)
    {
        int shooter = Array.FindIndex(catalog.Units.ToArray(), unit => unit.Id == unitId);
        int scout = Array.FindIndex(catalog.Units.ToArray(), unit => unit.Id == "scout");
        using var world = new SimulationWorld(catalog.Units, 12 * CellSize, 12 * CellSize);
        var source = world.AddInitialUnit(shooter, new(3 * CellSize, 5 * CellSize), 1);
        var target = world.AddInitialUnit(scout, new(6 * CellSize, 5 * CellSize), 2);
        var view = new ActorView(_models[shooter], shooter);
        AddChild(view.Node);
        try
        {
            var frames = new FrameExchange();
            var player = (AnimationPlayer)view.Node.FindChild("AnimationPlayer", recursive: true, owned: false);
            var flashes = _firingEffects.Node.GetNode<MultiMeshInstance3D>("MuzzleFlashes").Multimesh;
            var tracers = _firingEffects.Node.GetNode<MultiMeshInstance3D>("BulletTracers").Multimesh;
            var impacts = _firingEffects.Node.GetNode<MultiMeshInstance3D>("BulletImpacts").Multimesh;
            var shots = new List<long>();
            world.Step([new(1, 0, 1, CommandKind.AttackTarget, source, TargetEntity: target)]);
            while (world.Tick < 24)
            {
                bool fired = false;
                foreach (var e in world.Events)
                {
                    if (e.Kind != WorldEventKind.WeaponFired || e.Entity != source) continue;
                    shots.Add(e.Tick);
                    AcceptFiringEvent(e);
                    fired = true;
                }
                Check(frames.TryPublish(world), "Could not publish the rifle scenario.");
                using var frame = frames.AcquireLatest()!;
                var pose = ActorPose(frame.Poses, source);
                var mount = frame.Weapons[pose.WeaponOffset];
                view.Apply(pose, 0, _terrain, frame.Tick, mount, frame.TickRate);
                UpdateFiringEffects(frame, 0);
                if (fired)
                {
                    Check(player.AssignedAnimation == "MixFire" && player.CurrentAnimationPosition == 0 &&
                        flashes.VisibleInstanceCount == 1 && tracers.VisibleInstanceCount == 1,
                        "A bullet in the burst did not restart recoil and emit its own flash and tracer.");
                    Check(Vector3.Right.Dot(view.Node.Basis.Z) > 0.99f, "The muzzle did not face the target.");
                }
                world.Step();
            }
            Check(shots.Count == burst && shots.Zip(shots.Skip(1)).All(pair => pair.Second - pair.First == 3) &&
                flashes.VisibleInstanceCount == 0 && tracers.VisibleInstanceCount == 0 && impacts.VisibleInstanceCount == 0,
                $"{unitId} did not play {burst} shot effects with a finite lifetime.");
            GD.Print($"Sandbox3D {unitId}: {burst} shot events, aligned aim, recoil and finite effect lifetime.");
        }
        finally
        {
            view.Node.Free();
            _firingEvents.Clear();
            _firingEffects.BeginFrame();
            _firingEffects.Publish();
        }
    }

    private void VerifyRidgeCombat()
    {
        using var world = _scenario.CreateRidgeWorld();
        var frames = new FrameExchange();
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        var cannon = poses[0];
        var howitzer = poses[1].Id;
        var scout = poses[2].Id;
        var target = poses[3];
        var point = _scenario.RidgeTarget;
        Check(world.Fog!.At(1, point) == CellVisibility.Visible && !world.IsVisible(1, target.Id),
            "The target must be inside observation range yet hidden by the ridge.");
        CheckViewerFrame(visible: false);
        world.CaptureSnapshot();
        world.Step([Command(CommandKind.ForceFire, cannon.Id, point, 1),
            Command(CommandKind.ForceFire, howitzer, point, 2)]);
        world.CopyPoses(poses);
        Check(ActorPose(poses, cannon.Id).Order.Phase == OrderPhase.Waiting,
            "The direct weapon should wait when terrain blocks its line to the point.");

        var shot = new ProjectilePose[1];
        bool clearedCrest = false;
        WorldPosition? impact = null;
        int targetHealth = target.Health;
        while (world.Tick < 80 && targetHealth == target.Health)
        {
            Check(!Fired(cannon.Id), "The direct weapon fired across the ridge.");
            if (!clearedCrest && world.ProjectileCount > 0)
            {
                world.CopyProjectilePoses(shot);
                var p = shot[0].Current;
                clearedCrest = shot[0].Departure.Source == howitzer && p.X is >= 34 * CellSize and < 35 * CellSize &&
                    p.Elevation > _scenario.Grid.SurfaceElevationAt(p);
                if (clearedCrest)
                {
                    using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), _scenario.CreateRidgeWorld);
                    Check(world.Report() == restored.Report() && !restored.IsVisible(1, target.Id),
                        "Restoring the shell in flight changed the world or revealed the hidden target.");
                }
            }
            world.Step();
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.ProjectileImpact && e.Entity == howitzer) impact = e.Position;
            world.CopyPoses(poses);
            targetHealth = ActorPose(poses, target.Id).Health;
        }
        Check(clearedCrest && targetHealth < target.Health && !world.IsVisible(1, target.Id),
            $"Expected a shell over the crest and damage to the hidden target. " +
            $"Cleared crest: {clearedCrest}, impact: {impact}, health: {targetHealth}, visible: {world.IsVisible(1, target.Id)}.");

        var clearPoint = _scenario.RidgePondCenter;
        world.Step([Command(CommandKind.Stop, howitzer, default, 3), Command(CommandKind.ForceFire, cannon.Id, clearPoint, 4),
            Command(CommandKind.Move, scout, _scenario.RidgeOverlook, 5)]);
        long windupDeadline = world.Tick + 10;
        while (!Fired(cannon.Id) && world.Tick < windupDeadline) world.Step();
        Check(Fired(cannon.Id), "The direct weapon failed to fire on its own side of the ridge.");
        long deadline = world.Tick + 110;
        bool waterImpact = false;
        while ((!world.IsVisible(1, target.Id) || !waterImpact) && world.Tick < deadline)
        {
            world.Step();
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.ProjectileImpact && e.Entity == cannon.Id &&
                    e.ForViewer(1)?.Impact is { } contact)
                    waterImpact |= FiringEffectsView.SurfaceOf(_combatCatalog, contact) == ImpactSurface.Water;
        }
        Check(world.IsVisible(1, target.Id), "The scout did not reveal the target from the other side of the crest.");
        Check(waterImpact, "The cannon round did not publish an observable water impact.");
        CheckViewerFrame(visible: true);
        GD.Print("Sandbox3D ridge combat: hidden target, blocked direct fire, shell over crest and damage, scout reveals target.");

        WorldCommand Command(CommandKind kind, EntityId id, WorldPosition position, long sequence) =>
            new(world.Tick + 1, 1, sequence, kind, id, position);

        bool Fired(EntityId id)
        {
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.WeaponFired && e.Entity == id) return true;
            return false;
        }

        void CheckViewerFrame(bool visible)
        {
            Check(frames.TryPublish(world), "Could not publish the ridge scenario.");
            using var frame = frames.AcquireLatest(1)!;
            Check(frame.Poses.ToArray().Any(p => p.Id == target.Id) == visible,
                "The player frame disagrees with terrain visibility.");
        }
    }

    private void VerifyMixedRelief(UnitCatalog catalog)
    {
        var grid = _scenario.Grid;
        var scoutStart = OnGround(30 * CellSize, 24 * CellSize);
        var tankStart = OnGround(32 * CellSize, scoutStart.Y);
        var goal = OnGround(32 * CellSize, 15 * CellSize + CellSize / 2);
        int scoutType = TypeIndex("scout"), tankType = TypeIndex("tank");
        var scout = catalog.Units[scoutType];
        var tank = catalog.Units[tankType];
        Check(goal.Elevation > Math.Max(scoutStart.Elevation, tankStart.Elevation) &&
            TerrainGeometry.Clear(grid, scoutStart, goal, scout.Body, scout.Locomotor) &&
            !TerrainGeometry.Clear(grid, tankStart, goal, tank.Body, tank.Locomotor) &&
            TerrainGeometry.CanStop(grid, goal, tank.Body, tank.Locomotor),
            "The slopes must allow a direct infantry route, block a direct tank route and support the tank at the goal.");

        using var world = _scenario.CreateWorld();
        var scoutId = world.AddInitialUnit(scoutType, scoutStart, owner: 1);
        var tankId = world.AddInitialUnit(tankType, tankStart, owner: 1);
        world.Step([new WorldCommand(1, 1, 1, CommandKind.MoveSelected, scoutId, goal,
            Recipients: new EntitySet([scoutId, tankId]))]);

        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        var scoutGoal = ActorPose(poses, scoutId).Order.Destination;
        var tankGoal = ActorPose(poses, tankId).Order.Destination;
        Check(scoutGoal != tankGoal && NearGoal(scoutGoal) && NearGoal(tankGoal),
            $"The mixed order did not assign two positions near {goal}: {scoutGoal}, {tankGoal}.");
        bool infantryUsedSteep = false, tankTookDetour = false;
        for (; world.Tick <= 260; world.Step())
        {
            world.CopyPoses(poses);
            var infantry = ActorPose(poses, scoutId);
            var vehicle = ActorPose(poses, tankId);
            Check(infantry.Current == OnGround(infantry.Current.X, infantry.Current.Y) &&
                vehicle.Current == OnGround(vehicle.Current.X, vehicle.Current.Y),
                "A member of the mixed group lost its ground support.");
            Check(TerrainGeometry.Clear(grid, vehicle.Previous, vehicle.Current, tank.Body, tank.Locomotor),
                $"The tank crossed forbidden terrain at tick {world.Tick}: {vehicle.Current}.");
            infantryUsedSteep |= !grid.IsCliff(grid.CellAt(infantry.Current)) &&
                !tank.Locomotor.RuleAt(grid, infantry.Current).Traverse;
            tankTookDetour |= vehicle.Current.Y is >= 19 * CellSize and < 22 * CellSize &&
                (vehicle.Current.X < 25 * CellSize || vehicle.Current.X >= 33 * CellSize);
            if (infantry.Current != scoutGoal || vehicle.Current != tankGoal) continue;

            Check(infantryUsedSteep && tankTookDetour, "The two profiles did not take different routes around the steep ascent.");
            GD.Print($"Sandbox3D mixed relief: infantry crossed the steep slope, tank detoured, both arrived at tick {world.Tick}.");
            return;
        }
        throw new InvalidOperationException($"Mixed group did not arrive: infantry {ActorPose(poses, scoutId).Current} → {scoutGoal}; " +
            $"tank {ActorPose(poses, tankId).Current} → {tankGoal}.");

        WorldPosition OnGround(int x, int y)
        {
            var point = new WorldPosition(x, y);
            return point with { Elevation = grid.SurfaceElevationAt(point) };
        }
        bool NearGoal(WorldPosition point) => Math.Abs(point.X - goal.X) <= 2 * CellSize &&
            Math.Abs(point.Y - goal.Y) <= 2 * CellSize;
        int TypeIndex(string id) => Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);
    }

    private void VerifyControls(FrameExchange.FrameLease frame)
    {
        if (frame.Tick < _checkTick) return;
        var session = _session!;
        if (_checkStage == CheckStage.Input)
        {
            Check(frame.Poses.Length == TerrainScenario.UnitCount && frame.Grid is { HasSlopedSurface: true },
                "Initial frame is missing the test squad or the raised terrain.");
            _scout = frame.Poses[0].Id;
            _secondScout = frame.Poses[1].Id;
            _secondStart = frame.Poses[1].Current;
            VerifyInfantry(frame.Poses[0], "SWAT");
            VerifyInfantry(frame.Poses[^4], "UAV operator", operatorOnly: true);
            VerifyInfantry(frame.Poses[^3], "Sniper");
            _rocketeer = frame.Poses[^2].Id;
            _target = frame.Poses[^1].Id;
            VerifyRocketeerClips(frame.Poses[^2]);
            VerifyModularVehicles(frame);
            VerifySelectionAndCamera();
            VerifyReliefPicking();
            Press(Key.M);
            var firstPixel = Pixel(FirstGoal);
            UpdateCursorAt(firstPixel);
            Check(_overlay.Cursor == RtsCursor.Move && _groundCursor.Visible &&
                _groundCursor.Position.DistanceTo(Display(FirstGoal) + _terrain.NormalAt(FirstGoal) * 0.045f) < 0.004f,
                "The move cursor did not follow the exact raised point.");
            Click(MouseButton.Left, firstPixel);
            Click(MouseButton.Right, Pixel(FinalGoal), shift: true);
            Advance(frame.Tick, CheckStage.Queue);
            return;
        }

        var scout = ActorPose(frame.Poses, _scout);
        var second = ActorPose(frame.Poses, _secondScout);
        switch (_checkStage)
        {
            case CheckStage.Queue:
                var log = session.GetCommandLog();
                Check(log.Length == 2 && log[0].Kind == CommandKind.Move && log[0].Position == FirstGoal &&
                    !log[0].Queued && log[1].Kind == CommandKind.Move && log[1].Position == FinalGoal && log[1].Queued &&
                    log.All(command => command.Entity == _scout), "Pointer orders did not preserve the selected ID, exact targets or queue flag.");
                Check(scout.Order.QueuedCount == 1 && second.Current == _secondStart, "Move affected an unselected unit or lost the queued target.");
                Advance(frame.Tick, CheckStage.Detour);
                break;
            case CheckStage.Detour:
                Check(second.Current == _secondStart, "An unselected scout moved during the detour.");
                Check(scout.Current.Elevation == frame.Grid!.SurfaceElevationAt(scout.Current), "The scout lost contact with the terrain.");
                int heightChange = scout.Current.Elevation - scout.Previous.Elevation;
                Check(Math.Abs(heightChange) <= TerrainScenario.RampRise / 8, "The scout jumped across a height discontinuity.");
                _climbed |= heightChange > 0;
                _descended |= _reachedFirstGoal && heightChange < 0;
                if (!_reachedFirstGoal && scout.Previous.X < TerrainScenario.PlateauStartX * CellSize &&
                    scout.Current.X >= TerrainScenario.PlateauStartX * CellSize)
                    Check(scout.Current.Y >= TerrainScenario.RampStartY * CellSize && scout.Current.Y < TerrainScenario.ReliefEndY * CellSize,
                        "The scout entered the plateau through the cliff instead of the ramp.");
                _reachedFirstGoal |= scout.Current == FirstGoal;
                if (scout.Current == FinalGoal)
                {
                    Check(_climbed && _reachedFirstGoal && _descended, "The route did not climb to the exact plateau point and descend to the ramp point.");
                    VerifyRotatedGroup();
                    Advance(frame.Tick, CheckStage.Group);
                    break;
                }
                Check(frame.Tick < 350, "The scout did not reach the second waypoint.");
                Advance(frame.Tick, CheckStage.Detour);
                break;
            case CheckStage.Group:
                var group = session.GetCommandLog()[^1];
                Check(group.Kind == CommandKind.MoveSelected && group.Position == ValleyGoal &&
                    group.Recipients is { } recipients && recipients.Ids.SequenceEqual([_scout, _secondScout]),
                    "The rotated camera changed the group recipients or the exact slope target.");
                _groupFirstGoal = scout.Order.Destination;
                _groupSecondGoal = second.Order.Destination;
                Check(_groupFirstGoal != _groupSecondGoal && _groupFirstGoal.Elevation < 0 && _groupSecondGoal.Elevation < 0,
                    $"The group did not receive distinct valley destinations: {_groupFirstGoal}, {_groupSecondGoal}.");
                Advance(frame.Tick, CheckStage.Arrive);
                break;
            case CheckStage.Arrive:
                if (scout.Current != _groupFirstGoal || second.Current != _groupSecondGoal)
                {
                    Check(frame.Tick < 400, $"The group did not reach the slope at tick {frame.Tick}: " +
                        $"{scout.Current} → {_groupFirstGoal} ({scout.Order.Phase}), " +
                        $"{second.Current} → {_groupSecondGoal} ({second.Order.Phase}).");
                    Advance(frame.Tick, CheckStage.Arrive);
                    break;
                }
                Click(MouseButton.Right, Pixel(new WorldPosition(7 * CellSize, 11 * CellSize)), shift: true);
                Press(Key.S);
                Advance(frame.Tick, CheckStage.Stop);
                break;
            case CheckStage.Stop:
                Check(scout.Order.Phase == OrderPhase.Idle && second.Order.Phase == OrderPhase.Idle &&
                    scout.Order.QueuedCount == 0 && second.Order.QueuedCount == 0, "Stop did not clear the group orders.");
                Press(Key.H);
                Advance(frame.Tick, CheckStage.Hold);
                break;
            case CheckStage.Hold:
                Check(scout.Order.Phase == OrderPhase.Holding && second.Order.Phase == OrderPhase.Holding,
                    $"Hold at tick {frame.Tick}: {scout.Order.Phase}, {second.Order.Phase}, " +
                    $"selection {string.Join(", ", _selection.Snapshot())}, last command {session.GetCommandLog()[^1]}.");
                _cameraDistance = _baseCameraDistance;
                ChangeSelection([_rocketeer], SelectionChange.Replace);
                CenterOnSelection();
                var targetPixel = _camera.UnprojectPosition(_actors[_target].PickCenter);
                UpdateCursorAt(targetPixel);
                Check(_overlay.Cursor == RtsCursor.Attack && !_groundCursor.Visible,
                    "The visible combat target did not show the direct attack cursor.");
                Click(MouseButton.Right, targetPixel);
                Advance(frame.Tick, CheckStage.Rocket);
                break;
            case CheckStage.Rocket:
                Check(session.GetCommandLog()[^1] is { Kind: CommandKind.AttackTarget } attack && attack.TargetEntity == _target,
                    "The target click did not issue an attack for the rocketeer.");
                var actor = _actors[_rocketeer];
                var animation = (AnimationPlayer)actor.Node.FindChild("AnimationPlayer", recursive: true, owned: false);
                _rocketRan |= animation.CurrentAnimation == "RpgRun";
                var weapon = frame.Weapons[ActorPose(frame.Poses, _rocketeer).WeaponOffset];
                _rocketAimed |= weapon.WindupEndTick > frame.Tick && animation.CurrentAnimation == "RpgFire";
                if (frame.Projectiles.IsEmpty)
                {
                    Check(frame.Tick < 500, "The rocketeer did not fire at the test target.");
                    Advance(frame.Tick, CheckStage.Rocket);
                    break;
                }
                Check(_rocketRan && _rocketAimed && weapon.Animation.IsActive(frame.Tick) &&
                    animation.CurrentAnimation == "RpgFire" && _projectiles.Node.Multimesh.VisibleInstanceCount == 1,
                    $"Rocketeer at tick {frame.Tick}: run={_rocketRan}, windup={_rocketAimed}, " +
                    $"firing={weapon.Animation.IsActive(frame.Tick)}, animation={animation.CurrentAnimation}, " +
                    $"visible rockets={_projectiles.Node.Multimesh.VisibleInstanceCount}.");
                Check(_rocketSmoke.Node.Multimesh.VisibleInstanceCount > 0, "The flying shoulder rocket is missing its smoke trail.");
                VerifyReplay(frame);
                GD.Print($"Sandbox3D verified: camera orbit and exact group arrival on the valley slope, RTS controls, ramp detour, rocketeer attack, and replay parity at tick {frame.Tick}.");
                SetProcess(false);
                GetTree().Quit();
                break;
        }
    }

    private void VerifyRocketeerClips(EntityPose pose)
    {
        var actor = _actors[pose.Id];
        var player = (AnimationPlayer)actor.Node.FindChild("AnimationPlayer", recursive: true, owned: false);
        foreach (var clip in new[] { "RpgIdle", "RpgRun", "RpgFire" })
            Check(player.HasAnimation(clip) && player.GetAnimation(clip).GetTrackCount() > 0,
                $"The rocketeer is missing {clip}.");
        Check(player.CurrentAnimation == "RpgIdle", "The rocketeer did not start in its idle clip.");
    }

    private void VerifyInfantry(EntityPose scout, string name, bool operatorOnly = false)
    {
        var actor = _actors[scout.Id];
        var player = (AnimationPlayer)actor.Node.FindChild("AnimationPlayer", recursive: true, owned: false);
        string[] clips = operatorOnly ? ["MixIdle", "MixRunLowReady"]
            : ["MixIdle", "MixRunLowReady", "MixRunRaised", "MixWalk", "MixAim", "MixFire", "UALJog", "StockRun"];
        foreach (string clip in clips)
            Check(player.HasAnimation(clip) && player.GetAnimation(clip).GetTrackCount() > 0,
                $"The {name} model is missing animation {clip}.");
        Check(player.CurrentAnimation == "MixIdle", $"Stationary {name} did not start its idle animation.");
        actor.Apply(scout with { Previous = scout.Current with { X = scout.Current.X - 32 } }, 1, _terrain);
        Check(player.CurrentAnimation == "MixRunLowReady" &&
            player.GetAnimation("MixRunLowReady").LoopMode == Animation.LoopModeEnum.Linear,
            $"Moving {name} did not start the run loop.");
        actor.Apply(scout, 1, _terrain);
        Check(player.CurrentAnimation == "MixIdle", $"Stopping {name} did not restore idle.");
    }

    private void VerifyModularVehicles(FrameExchange.FrameLease frame)
    {
        int verified = 0;
        foreach (var vehicle in frame.Poses[..^1])
        {
            if (!_models[vehicle.UnitType].ModularVehicle) continue;
            var actor = _actors[vehicle.Id];
            var turret = (Node3D)actor.Node.FindChild("TurretSocket", recursive: true, owned: false);
            var animation = (AnimationPlayer)actor.Node.FindChild("AnimationPlayer", recursive: true, owned: false);
            var north = FacingDirection.North;
            var east = FacingDirection.FromQuarterTurns(1);
            if (_models[vehicle.UnitType].Crane)
                Check(Mathf.IsEqualApprox(turret.Rotation.Y, Mathf.Pi), "The idle builder did not park its boom over the rear deck.");
            var aiming = vehicle with { Previous = vehicle.Current with { Y = vehicle.Current.Y + 32 }, WeaponCount = 1,
                Presentation = vehicle.Presentation with { BodyFacing = north, PreviousBodyFacing = north,
                    WeaponFacing = east, PreviousWeaponFacing = east } };
            actor.Apply(aiming, 1, _terrain);
            Check(turret.GetChildCount() == 1 && (turret.GlobalBasis * Vector3.Forward).Dot(Vector3.Right) > 0.999f,
                "Vehicle turret did not point east independently of the north-facing hull.");
            Check(animation.CurrentAnimation == "Drive" && animation.GetAnimation("Drive").GetTrackCount() > 0,
                "Moving the vehicle did not start its running gear animation.");
            int entry = TerrainScenario.RampStartX * CellSize;
            int y = (TerrainScenario.RampStartY + 1) * CellSize + CellSize / 2;
            var ramp = aiming with { Previous = new(entry - 64, y), Current = new(entry + 64, y, TerrainScenario.RampRise / 16) };
            var slope = new Vector3(-TerrainScenario.RampRise, CellSize, 0).Normalized();
            for (int i = 0; i <= 4; i++)
            {
                var now = frame.Timestamp + i * Stopwatch.Frequency / (4 * frame.TickRate);
                float alpha = RenderAlpha(frame, now);
                float expected = i / 4f;
                actor.Apply(ramp, alpha, _terrain);
                Check(Math.Abs(alpha - expected) < 0.0001f &&
                    actor.Node.Position.IsEqualApprox(Display(ramp.Previous).Lerp(Display(ramp.Current), expected)),
                    $"A vehicle skipped the intermediate position at {expected:P0} of a tick.");
                var up = Vector3.Up.Lerp(slope, expected).Normalized();
                var barrel = turret.GlobalBasis * Vector3.Forward;
                Check(actor.Node.Basis.Y.Dot(up) > 0.99999f && Math.Abs(barrel.Dot(up)) < 0.0001f && barrel.X > 0.95f,
                    $"The vehicle or its independently aimed turret lost the slope at {expected:P0} of a tick.");
            }
            actor.Apply(ramp with { Presentation = ramp.Presentation with { BodyFacing = east } }, 1, _terrain);
            Check(actor.Node.Basis.Z.Y > 0.2f, "The vehicle nose did not pitch up when facing uphill.");
            actor.Apply(vehicle, 1, _terrain);
            verified++;
        }
        Check(verified == 3, "The 3D fixture must exercise the medium tank, tracked APC and builder truck.");
    }

    private void VerifySelectionAndCamera()
    {
        Vector2 ScoutPixel(EntityId id) => _camera.UnprojectPosition(_actors[id].PickCenter);
        var first = ScoutPixel(_scout);
        var second = ScoutPixel(_secondScout);
        Click(MouseButton.Left, first);
        Check(_selection.Count == 1 && _selection.Contains(_scout), "Single click missed the scout.");
        Click(MouseButton.Left, second, shift: true);
        Check(_selection.Count == 2 && _selection.Contains(_secondScout), "Shift-click did not add the second scout.");
        Click(MouseButton.Left, second, shift: true);
        Check(_selection.Count == 1 && _selection.Contains(_scout), "Shift-click did not remove the selected scout.");
        Click(MouseButton.Left, second, shift: true);
        Press(Key.Key1, control: true);
        Click(MouseButton.Left, first, doubleClick: true);
        Check(_selection.Count == 3, "Double-click did not select only the visible units of the same type.");
        var from = new Vector2(Math.Max(first.X, second.X) + 8, Math.Max(first.Y, second.Y) + 8);
        var to = new Vector2(Math.Min(first.X, second.X) - 8, Math.Min(first.Y, second.Y) - 8);
        Mouse(MouseButton.Left, from, true);
        Motion(to, to - from, MouseButtonMask.Left);
        Check(_overlay.Marquee is { } box && box.HasPoint(first) && box.HasPoint(second), "Dragging did not show the selection rectangle.");
        Mouse(MouseButton.Left, to, false);
        Check(_overlay.Marquee is null && _selection.Ids.SequenceEqual([_scout, _secondScout]),
            $"Marquee expected {_scout.Value}, {_secondScout.Value}, selected {string.Join(", ", _selection.Snapshot().Select(id => id.Value))}; rectangle {_overlay.Marquee}.");
        Press(Key.Escape);
        Check(_selection.Count == 0, "Escape did not clear the selection.");
        Press(Key.Key1);
        Check(_selection.Ids.SequenceEqual([_scout, _secondScout]), "Control group recall failed.");
        Press(Key.A, control: true);
        Check(_selection.Count == TerrainScenario.UnitCount - 1, "Select all missed a friendly unit or selected the target.");
        Click(MouseButton.Left, first);
        Press(Key.Space);
        var centerPixel = ViewRect.GetCenter();
        var centered = PlanarCamera.GroundPoint(_camera, centerPixel)!.Value;
        Check(centered.DistanceTo(_actors[_scout].Node.Position) < 0.004f, "Center camera did not focus on the selected scout.");
        Motion(centerPixel, new Vector2(-180, 12), MouseButtonMask.Middle);
        Check(PlanarCamera.GroundPoint(_camera, centerPixel)!.Value.X > centered.X + 1, "Middle-button panning did not move the camera.");
        var cursor = centerPixel + new Vector2(80, 40);
        var anchor = PlanarCamera.GroundPoint(_camera, cursor)!.Value;
        float distance = _cameraDistance;
        Mouse(MouseButton.WheelUp, cursor, true);
        Check(_cameraDistance < distance && PlanarCamera.GroundPoint(_camera, cursor)!.Value.DistanceTo(anchor) < 0.004f,
            "Zoom moved the point under the cursor.");
    }

    private void VerifyReliefPicking()
    {
        var cliff = new WorldPosition(19 * CellSize + 384, TerrainScenario.ReliefEndY * CellSize + CellSize / 2, TerrainScenario.PlateauElevation);
        Check(_terrain.Pick(_camera, Pixel(cliff)) is null, "The ray picked terrain behind a visible cliff face.");
        Click(MouseButton.Right, Pixel(cliff));
        var cursor = Pixel(FirstGoal);
        Check(_terrain.Pick(_camera, cursor) == FirstGoal, "The ray missed the exact raised target before zoom.");
        Mouse(MouseButton.WheelUp, cursor, true);
        Check(_terrain.Pick(_camera, cursor) == FirstGoal, "Zoom lost the raised point beneath the cursor.");
        Check(_terrain.Pick(_camera, Pixel(FinalGoal)) == FinalGoal, "The ramp ray did not recover the sub-cell target and its height.");
    }

    private void VerifyRotatedGroup()
    {
        var grid = _scenario.Grid;
        Check(grid.SurfaceAt(12 * grid.Width + 34).Elevation > 2 * CellSize &&
            grid.SurfaceAt(24 * grid.Width + 9).Elevation == -1536 && grid.SurfaceRiseAt(grid.CellAt(ValleyGoal)).Y != 0,
            "The map is missing its hill, valley floor or sloping target.");
        Press(Key.Key1);
        _cameraDistance = _baseCameraDistance;
        Press(Key.Space);
        Press(Key.Escape);
        var center = ViewRect.GetCenter();
        var rotation = _camera.RotationDegrees;
        var originalSide = _camera.Basis.Z with { Y = 0 };
        Motion(center, new(450, -45), MouseButtonMask.Middle, shift: true);
        var oppositeSide = _camera.Basis.Z with { Y = 0 };
        Check(originalSide.Normalized().Dot(oppositeSide.Normalized()) < -0.999f &&
            _camera.RotationDegrees.X < rotation.X - 10 &&
            _camera.UnprojectPosition(_cameraFocus).DistanceTo(center) < 0.01f,
            "Orbit did not rotate halfway around the focus and change its tilt.");

        Click(MouseButton.Left, _camera.UnprojectPosition(_actors[_scout].PickCenter));
        Click(MouseButton.Left, _camera.UnprojectPosition(_actors[_secondScout].PickCenter), shift: true);
        Check(_selection.Ids.SequenceEqual([_scout, _secondScout]), "The two scouts were not selectable after orbiting.");
        var target = Pixel(ValleyGoal);
        Check(ViewRect.HasPoint(target) && _terrain.Pick(_camera, target) == ValleyGoal,
            "The rotated camera missed the exact target on the valley slope.");
        Click(MouseButton.Right, target);
    }

    private void VerifyReplay(FrameExchange.FrameLease frame)
    {
        using var world = _scenario.CreateWorld();
        var commands = _session!.GetCommandLog();
        int start = 0;
        for (long tick = 1; tick <= frame.Tick; tick++)
        {
            int end = start;
            while (end < commands.Length && commands[end].Tick == tick) end++;
            world.Step(commands.AsSpan(start, end - start));
            start = end;
        }
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        Check(start == commands.Length && frame.Poses.SequenceEqual(poses), "The same journal produced different poses in the independent simulation.");
    }

    private void Advance(long tick, CheckStage stage)
    {
        _checkStage = stage;
        _checkTick = tick + 1;
        _session!.StepOnce();
    }

    private Vector2 Pixel(WorldPosition point) => _camera.UnprojectPosition(Display(point));

    private static EntityPose ActorPose(ReadOnlySpan<EntityPose> poses, EntityId id)
    {
        foreach (var pose in poses)
            if (pose.Id == id) return pose;
        throw new InvalidOperationException("Verified actor disappeared.");
    }

    private void Click(MouseButton button, Vector2 pixel, bool shift = false, bool doubleClick = false)
    {
        Mouse(button, pixel, true, shift, doubleClick);
        Mouse(button, pixel, false, shift);
    }

    private void Mouse(MouseButton button, Vector2 pixel, bool down, bool shift = false, bool doubleClick = false)
    {
        using var input = new InputEventMouseButton
        { Device = VerificationInputDevice, ButtonIndex = button, Position = pixel, Pressed = down,
            ShiftPressed = shift, DoubleClick = doubleClick };
        GetViewport().PushInput(input, inLocalCoords: true);
    }

    private void Motion(Vector2 pixel, Vector2 relative, MouseButtonMask buttons, bool shift = false)
    {
        using var input = new InputEventMouseMotion
        { Device = VerificationInputDevice, Position = pixel, Relative = relative, ButtonMask = buttons, ShiftPressed = shift };
        GetViewport().PushInput(input, inLocalCoords: true);
    }

    private void Press(Key key, bool control = false)
    {
        using var input = new InputEventKey
        { Device = VerificationInputDevice, PhysicalKeycode = key, Pressed = true, CtrlPressed = control };
        GetViewport().PushInput(input, inLocalCoords: true);
    }

    private static void Check(bool success, string error)
    {
        if (!success) throw new InvalidOperationException(error);
    }
}
