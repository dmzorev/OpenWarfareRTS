using System.Diagnostics;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Audio;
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

    private void VerifyActorDimensions(UnitCatalog catalog)
    {
        for (int i = 0; i < _models.Length; i++)
        {
            var model = _models[i];
            if (model.Building is not null) continue;
            var id = catalog.Presentations[i].Model ?? catalog.Units[i].Id;
            var target = ActorDimensions.For(id);
            var visual = model.CreateVisual();
            try
            {
                var size = ActorDimensions.Measure(visual).Size;
                Check(visual.Scale.IsEqualApprox(Vector3.One) && Mathf.Abs(size[(int)target.Axis] - target.Cells) < .001f,
                    $"{id}: expected {target}, got {size} at {visual.Scale}.");
                if (model.ModularVehicle)
                {
                    int radius = Mathf.RoundToInt(size.X * CellSize * .5f);
                    Check(catalog.Units[i].Body == BodyShape.Circle(radius),
                        $"{catalog.Units[i].Id}: chassis width {size.X} requires radius {radius}, got {catalog.Units[i].Body}.");
                }
                if (model.LoadedScene is not { } loaded) continue;
                var truck = loaded.Instantiate<Node3D>();
                try
                {
                    var full = ActorDimensions.Measure(truck).Size;
                    Check(Mathf.Abs(full.X - size.X) < .001f && Mathf.Abs(full.Z - size.Z) < .001f,
                        $"Truck dimensions changed with cargo: {size} to {full}.");
                }
                finally { truck.Free(); }
            }
            finally { visual.Free(); }
        }
    }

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

    private void VerifyTurretOperators()
    {
        using var world = _scenario.CreateTurretWorld();
        var commands = TerrainScenario.TurretCommands.ToLookup(c => c.Tick);
        var frames = new FrameExchange();
        var views = new Dictionary<EntityId, ActorView>();
        var fired = new HashSet<string>();
        var running = new HashSet<EntityId>();
        var audio = new CombatAudio(_orderCatalog, (unit, mount) => _weaponEffects[unit][mount].Style);
        AddChild(audio.Node);
        var voices = audio.Node.GetChildren().OfType<AudioStreamPlayer2D>().ToArray();
        var trails = _firingEffects.Node.GetNode<MultiMeshInstance3D>("PlasmaTrails").Multimesh;
        var bursts = _firingEffects.Node.GetNode<MultiMeshInstance3D>("PlasmaImpacts").Multimesh;
        bool sawTrail = false, sawImpact = false;
        try
        {
            for (int tick = 1; tick <= 158; tick++)
            {
                world.Step(commands[tick].ToArray());
                Check(frames.TryPublish(world), "Could not publish operator frame.");
                using var frame = frames.AcquireLatest()!;
                foreach (var pose in frame.Poses)
                {
                    var model = _models[pose.UnitType];
                    if (!views.TryGetValue(pose.Id, out var view))
                    {
                        views.Add(pose.Id, view = new ActorView(model, pose.UnitType));
                        AddChild(view.Node);
                    }
                    var channel = model.ActiveChannel(pose, frame.Weapons);
                    view.Apply(pose, 0, _terrain, tick, channel, frame.TickRate);
                    var pack = view.Pack!;
                    string expected = pose.Id.Value == 2 && tick >= 60 ? "exo-plasma" : "exo-lance";
                    Check(pack.Model.Mount.Weapon.Id == expected, $"Unexpected pack at tick {tick}.");
                    var player = view.Visual.GetNode<AnimationPlayer>("AnimationPlayer");
                    if (player.AssignedAnimation == model.Run) running.Add(pose.Id);
                    foreach (var e in world.Events)
                    {
                        if (e.Entity != pose.Id || e.Kind != WorldEventKind.WeaponFired) continue;
                        Check(e.Mount == channel.Mount && pack.ReleaseTick == tick &&
                            player.AssignedAnimation == "ConsoleFire" && Math.Abs(player.CurrentAnimationPosition - 0.6) < 0.001,
                            "Release and console tap must agree.");
                        var tip = (Node3D)pack.Root.FindChild("Flash", true, false);
                        Check((tip.GlobalPosition - view.Node.GlobalPosition).DistanceTo(pack.ReleaseOffset) < 0.002f &&
                            Math.Abs(view.Node.Basis.Z.Dot(tip.GlobalBasis.Z.Normalized())) < 0.99f,
                            "Muzzle must track the independently turned pack.");
                        fired.Add(expected);
                    }
                }
                audio.BeginFrame(_camera, ViewRect, tick, frame.TickRate);
                bool hit = false;
                foreach (var e in world.Events)
                {
                    AcceptFiringEvent(e);
                    audio.Accept(e);
                    hit |= e.Kind == WorldEventKind.ProjectileImpact && e.Entity.Value == 2;
                }
                audio.FinishFrame(frame.Projectiles);
                UpdateFiringEffects(frame, 0.5f);
                if (frame.Projectiles.Length == 2)
                {
                    Check(trails.VisibleInstanceCount == 1, "Only the plasma shot should glow.");
                    sawTrail = true;
                }
                if (hit)
                {
                    Check(bursts.VisibleInstanceCount == 1 && trails.VisibleInstanceCount == 0 &&
                        voices.Count(v => v.Playing && v.Stream.ResourceName == "PlasmaImpact") == 1 &&
                        !voices.Any(v => v.Playing && v.Stream.ResourceName == "Blast"), "Unexpected plasma impact or sound.");
                    sawImpact = true;
                }
            }
            Check(sawTrail && sawImpact && bursts.VisibleInstanceCount == 0 && trails.VisibleInstanceCount == 0,
                "The plasma trail and impact must both play and expire.");
            Check(fired.Count == 2 && running.Count == 2, "Expected two running operators and both turret variants.");
            GD.Print("Sandbox3D turrets: PASS upgrade, aim, run, tap, launch, plasma trail, impact and audio.");
        }
        finally
        {
            audio.Node.Free();
            _firingEvents.Clear();
            _battleTraces.Clear();
            foreach (var view in views.Values) view.Node.Free();
        }
    }

    private void VerifyGunners()
    {
        VerifyHeavyFire("heavy-gunner", TerrainScenario.GunnerCommands);
        VerifyHeavyFire("flamethrower", [
            TerrainScenario.GunnerCommands[0],
            new(65, 0, 2, CommandKind.ForceFire, new(1), new(10 * CellSize, 6 * CellSize))
        ]);
        VerifyGunnerAudio();
        GD.Print("Sandbox3D heavy infantry: both GLBs, scaled sockets, run, idle/rest, burst, canceled windup and target loss.");
    }

    private void VerifyHeavyFire(string model, WorldCommand[] orders)
    {
        using var world = _scenario.CreateGunnerWorld(model);
        var commands = orders.ToLookup(c => c.Tick);
        var frames = new FrameExchange();
        var impacts = new HashSet<WorldPosition>();
        int shots = 0;
        bool ran = false;
        ActorView? actor = null;
        try
        {
            for (int tick = 1; tick <= 140; tick++)
            {
                world.Step(commands[tick].ToArray());
                Check(frames.TryPublish(world), "Could not publish the gunner frame.");
                using var frame = frames.AcquireLatest()!;
                var pose = frame.Poses[0];
                var weapon = frame.Weapons[pose.WeaponOffset];
                if (actor is null)
                {
                    actor = new ActorView(_models[pose.UnitType], pose.UnitType);
                    AddChild(actor.Node);
                }
                actor.Apply(pose, 0, _terrain, tick, weapon, frame.TickRate);
                var player = (AnimationPlayer)actor.Visual.FindChild("AnimationPlayer", true, false);
                ran |= player.AssignedAnimation == "MixRunLowReady";
                foreach (var e in world.Events)
                {
                    if (e.Kind != WorldEventKind.WeaponFired) continue;
                    var expected = new Basis(Vector3.Up, Mathf.Atan2(weapon.Facing.X, weapon.Facing.Y));
                    Check(actor.Node.Basis.IsEqualApprox(expected), "Extra body turn during HeavyFire.");
                    Check(player.AssignedAnimation == "HeavyFire" && actor.GunnerFlash.HasValue &&
                        Math.Abs(player.CurrentAnimationPosition - (0.4 + shots * 0.08)) < 0.001,
                        $"Gunner cue {shots} at tick {tick} disagrees with {player.CurrentAnimationPosition}.");
                    // Independent reference from the first GLB firing pose, in fractions of actor height.
                    var local = actor.Node.ToLocal(actor.GunnerFlash!.Value) / actor.Model.Height;
                    var first = model == "heavy-gunner" ? new Vector3(-.329f, .563f, .610f) : new Vector3(-.326f, .549f, .521f);
                    Check(local.DistanceTo(first) < (shots == 0 ? .035f : .16f),
                        $"{model}: socket outside scaled pose at shot {shots}: {local}.");
                    shots++;
                    impacts.Add(e.Position);
                }
                if (tick != 140) continue;
                foreach (int seconds in new[] { 1, 13, 16 })
                {
                    actor.Apply(pose, 0, _terrain, tick + seconds * frame.TickRate, default, frame.TickRate);
                    Check(player.AssignedAnimation == (seconds == 13 ? "HeavyRest" : "MixIdle"),
                        $"Idle variant mismatch at {seconds}s.");
                }
            }
            Check(ran && shots == 26 && (model == "heavy-gunner" ? impacts.Count > 10 : impacts.Count == 1),
                $"{model}: unexpected run or burst ({shots} shots, {impacts.Count} endpoints).");
        }
        finally
        {
            actor?.Node.Free();
        }
    }

    private void VerifyGunnerAudio()
    {
        var audio = new CombatAudio(_orderCatalog, (unit, mount) => _weaponEffects[unit][mount].Style);
        AddChild(audio.Node);
        var voices = audio.Node.GetChildren().OfType<AudioStreamPlayer2D>().ToArray();
        try
        {
            Run(26);
            Run(25, skipFrames: true);
            Run(0, stop: 70);
            Run(5, stop: 84);
            Run(null, target: true);
        }
        finally { audio.Node.Free(); }

        void Run(int? expectedShots, int stop = 0, bool target = false, bool skipFrames = false)
        {
            audio.Clear();
            using var world = _scenario.CreateGunnerWorld();
            var commands = TerrainScenario.GunnerCommands.ToList();
            if (stop > 0) commands.Add(new(stop, 0, 3, CommandKind.Stop, new(1)));
            if (target)
            {
                int type = Enumerable.Range(0, _orderCatalog.Units.Count).First(i => _orderCatalog.Units[i].Id == "target-tank");
                var id = world.AddInitialMapUnit(type, new(10 * CellSize, 5 * CellSize), 2, false, initialHealth: 1);
                commands[^1] = new(65, 0, 2, CommandKind.AttackTarget, new(1), TargetEntity: id);
            }
            var frames = new FrameExchange();
            var variants = new HashSet<AudioStream>();
            var delayed = new List<WorldEvent>();
            int shots = 0, tails = 0, lastShot = -1;
            bool destroyed = false;
            for (int tick = 1; tick <= 140; tick++)
            {
                world.Step(commands.Where(c => c.Tick == tick).ToArray());
                if (skipFrames && tick is >= 76 and <= 78)
                {
                    foreach (var e in world.Events) delayed.Add(e);
                    continue;
                }
                Check(frames.TryPublish(world), "Could not publish gunner audio frame.");
                using var frame = frames.AcquireLatest()!;
                audio.BeginFrame(_camera, ViewRect, tick, frame.TickRate);
                foreach (var e in delayed) audio.Accept(e);
                delayed.Clear();
                foreach (var e in world.Events)
                {
                    audio.Accept(e);
                    if (e.Kind == WorldEventKind.Destroyed) destroyed = true;
                    if (e.Kind != WorldEventKind.WeaponFired) continue;
                    lastShot = tick;
                    shots++;
                }
                audio.FinishFrame(frame.Projectiles, frame.Poses, frame.Weapons);
                int Active(string name) => voices.Count(v => v.Playing && v.Stream.ResourceName == name);
                Check(Active("GunnerSpin") == (frame.Weapons[0].WindupEndTick > tick ? 1 : 0) &&
                    Active("GunnerShot") == (lastShot == tick ? 1 : 0), $"Unexpected gunner sound at tick {tick}.");
                if (Active("GunnerTail") > 0)
                {
                    Check(tick == lastShot + 2 && Active("GunnerTail") == 1, $"Unexpected release at tick {tick}.");
                    tails++;
                }
                // The synchronous verification loop advances no real audio time.
                foreach (var voice in voices)
                {
                    if (!voice.Playing || voice.Stream.ResourceName == "GunnerSpin") continue;
                    if (voice.Stream.ResourceName == "GunnerShot") variants.Add(voice.Stream);
                    voice.Stop();
                }
            }
            Check(target ? destroyed && shots is > 0 and < 26 : shots == expectedShots,
                $"Unexpected shot count {shots} for stop={stop}, target={target}, destroyed={destroyed}.");
            Check(tails == (shots > 0 ? 1 : 0) && variants.Count == Math.Min(5, shots), "Invalid release or shot variants.");
        }
    }

    private void VerifyFiringCharacters()
    {
        using var world = _scenario.CreateFiringWorld();
        var frames = new FrameExchange(projectLaunchAim: true);
        var commands = TerrainScenario.FiringCommands.ToLookup(command => command.Tick);
        var measured = new Dictionary<EntityId, (float Peak, float Tail)>();
        var burst = new List<(long Tick, bool Tracer)>();
        var flashes = _firingEffects.Node.GetNode<MultiMeshInstance3D>("MuzzleFlashes").Multimesh;
        var tracers = _firingEffects.Node.GetNode<MultiMeshInstance3D>("BulletTracers").Multimesh;
        WorldEvent? artilleryImpact = null;
        for (int tick = 1; tick <= 175; tick++)
        {
            world.Step(commands[tick].ToArray());
            foreach (var shot in world.Events)
            {
                if (shot.Kind == WorldEventKind.ProjectileImpact && shot.Entity.Value == 3)
                    artilleryImpact = shot;
                if (shot.Kind != WorldEventKind.WeaponFired || shot.Entity.Value > 3) continue;
                Check(frames.TryPublish(world), "Could not publish the firing lab.");
                using var frame = frames.AcquireLatest()!;
                _firingEvents.Clear();
                AcceptFiringEvent(shot);
                UpdateFiringEffects(frame, 0);
                Check(flashes.VisibleInstanceCount == 1, "Every configured gunshot must flash at release.");
                if (shot.Entity.Value == 1)
                    burst.Add((shot.Tick, tracers.VisibleInstanceCount == 1));
                if (measured.ContainsKey(shot.Entity)) continue;
                var model = _models[shot.UnitType];
                var recoil = model.Recoil ?? throw new InvalidOperationException("The firing lab gun requires an authored profile.");
                var view = new ActorView(model, shot.UnitType);
                AddChild(view.Node);
                try
                {
                    var pose = ActorPose(frame.Poses, shot.Entity);
                    var mount = frame.Weapons[pose.WeaponOffset];
                    var barrel = (Node3D)view.Node.FindChild("Barrel", recursive: true, owned: false);
                    view.Apply(pose, 0, _terrain, shot.Tick, mount, frame.TickRate, shot);
                    var rest = barrel.Position;
                    view.Apply(pose, (float)(recoil.KickSeconds * frame.TickRate), _terrain, shot.Tick, mount, frame.TickRate);
                    float peak = barrel.Position.DistanceTo(rest);
                    long sampleTick = (long)(0.32 * frame.TickRate);
                    view.Apply(pose, 0, _terrain, shot.Tick + sampleTick, mount with { Animation = AnimationPlayback.None }, frame.TickRate);
                    float tail = barrel.Position.DistanceTo(rest);
                    Check(Mathf.IsEqualApprox(peak, (float)recoil.Travel), "The recoil profile did not reach its authored travel.");
                    measured.Add(shot.Entity, (peak, tail));
                }
                finally { view.Node.Free(); }
            }
        }
        var light = measured.GetValueOrDefault(new(1));
        var tank = measured.GetValueOrDefault(new(2));
        var howitzer = measured.GetValueOrDefault(new(3));
        Check(burst.Count == 3 && burst.Zip(burst.Skip(1)).All(pair => pair.Second.Tick - pair.First.Tick == 3 &&
            pair.First.Tracer != pair.Second.Tracer),
            $"Expected three light-gun flashes and alternating tracers. Read {string.Join(", ", burst)}.");
        Check(light.Peak > 0 && light.Peak < tank.Peak && tank.Peak < howitzer.Peak &&
            light.Tail < 0.001f && tank.Tail < 0.001f && howitzer.Tail > 0.08f,
            "The light turret, tank and howitzer must have distinct recoil and the howitzer must continue recoiling after its clip.");
        _barrelShots.Clear();
        _firingEvents.Clear();
        _battleTraces.Clear();
        AcceptFiringEvent(artilleryImpact ?? throw new InvalidOperationException("The artillery shell did not land on the firing range."));
        for (int i = 0; i < world.TickRate; i++) world.Step();
        Check(frames.TryPublish(world), "Could not publish the blast aftermath.");
        using (var frame = frames.AcquireLatest()!) UpdateFiringEffects(frame, 0);
        var marks = _battleTraces.Node.GetNode<MultiMeshInstance3D>("ScorchMarks").Multimesh;
        var dust = _battleTraces.Node.GetNode<MultiMeshInstance3D>("SettlingDust").Multimesh;
        Check(_firingEvents.Count == 0 && marks.VisibleInstanceCount == 1 && dust.VisibleInstanceCount > 0,
            "A heavy shell should leave scorch and dust after the impact flash expires.");
        _battleTraces.Clear();
        _firingEffects.BeginFrame();
        _firingEffects.Publish();
        GD.Print("Sandbox3D firing profiles: light turret cadence, tank recoil, long howitzer return.");
    }

    private void VerifyRocketCharacters()
    {
        using var world = _scenario.CreateRocketWorld();
        var frames = new FrameExchange(projectLaunchAim: true);
        var commands = TerrainScenario.RocketCommands.ToLookup(command => command.Tick);
        var salvo = new List<WorldEvent>();
        var started = new HashSet<string>();
        var transitioned = new HashSet<string>();
        var racks = new HashSet<string>();
        bool fanned = false;
        bool coasted = false;
        var ready = new Dictionary<EntityId, Node3D>();
        var views = new Dictionary<EntityId, ActorView>();
        try
        {
            for (int tick = 1; tick <= 300; tick++)
            {
                world.Step(commands[tick].ToArray());
                var shots = world.Events.ToArray();
                foreach (var e in shots)
                {
                    AcceptFiringEvent(e);
                    if (e.Kind == WorldEventKind.WeaponFired && e.Entity.Value == 2) salvo.Add(e);
                }
                Check(frames.TryPublish(world), "Could not publish rocket lab frames.");
                using var frame = frames.AcquireLatest()!;
                foreach (var pose in frame.Poses)
                {
                    if (_models[pose.UnitType].Rack is not { } rack) continue;
                    if (!views.TryGetValue(pose.Id, out var view))
                    {
                        view = new ActorView(_models[pose.UnitType], pose.UnitType);
                        views.Add(pose.Id, view);
                        AddChild(view.Node);
                        ready.Add(pose.Id, view.Node.GetChild<Node3D>(0).GetNode<Node3D>(rack.ReadyPath));
                    }
                    var mount = frame.Weapons[pose.WeaponOffset];
                    var rocket = ready[pose.Id];
                    var fired = _barrelShots.TryGetValue(pose.Id, out var e) && e.Tick == frame.Tick ? e : (WorldEvent?)null;
                    if (fired is { } departure)
                    {
                        var launch = RackLaunch(pose.UnitType, departure.Departure)!.Value;
                        var before = rocket.GlobalPosition;
                        view.Apply(pose, 0, _terrain, frame.Tick, mount, frame.TickRate, departure);
                        Check(!rocket.Visible && before.DistanceTo(launch.Center) < 0.12f,
                            $"Mounted rocket should hand off to flight at the raised rack. Ready={before}, launch={launch.Center}.");
                        racks.Add(_weaponEffects[pose.UnitType][0].Weapon.Id);
                    }
                    else view.Apply(pose, 1, _terrain, frame.Tick, mount, frame.TickRate);
                }
                _barrelShots.Clear();
                UpdateFiringEffects(frame, 1);
                foreach (var shot in frame.Projectiles)
                {
                    var (weapon, style) = _weaponEffects[shot.UnitType][shot.Mount];
                    long age = frame.Tick - shot.Departure.Tick;
                    var motor = RocketSmokeView.Motor.At(style, weapon, shot, frame.Tick + 1, frame.TickRate);
                    if (age == 0 && motor.SmokeSize > 0 && motor.Exhaust > 0) started.Add(weapon.Id);
                    if (age >= frame.TickRate && (weapon.Id == "ballistic-missile"
                        ? Mathf.IsEqualApprox(motor.Exhaust, (float)style.RocketMotor!.Sustain.ExhaustLength) && motor.SmokeOpacity > 0.1f
                        : motor.Exhaust > 0 && motor.Exhaust < style.RocketMotor!.Boost.ExhaustLength))
                        transitioned.Add(weapon.Id);
                    if (weapon.Id == "ballistic-missile" && shot.LaunchProjection is { } flight &&
                        flight.ProfileProgress >= style.RocketMotor!.CoastAt && shot.Current.Elevation < shot.Previous.Elevation)
                        coasted = transitioned.Contains(weapon.Id) && motor == default;
                    if (shot.Departure.Source.Value == 2 && age is >= 2 and <= 10)
                        fanned |= Math.Abs(shot.Current.Y - shot.Departure.Origin.Y) > 400;
                }
            }
            Check(salvo.Count == 6 && salvo.Zip(salvo.Skip(1)).All(pair => pair.Second.Tick - pair.First.Tick == 2 &&
                pair.First.Outlet != pair.Second.Outlet) && fanned, "The MLRS must show six separate releases and fan out.");
            Check(started.SetEquals(["rocketeer-missile", "salvo-rocket", "cruise-missile", "ballistic-missile"]) &&
                transitioned.IsSupersetOf(["cruise-missile", "ballistic-missile"]) &&
                racks.SetEquals(["cruise-missile", "ballistic-missile"]) && coasted,
                "The rocket lab must show ignition, cruise exhaust, ballistic residual exhaust and a clean coast.");
            GD.Print("Sandbox3D rocket profiles: local backblast, six fanned releases, cruise sustain, ballistic residual exhaust and coast.");
        }
        finally
        {
            foreach (var view in views.Values) view.Node.Free();
            _barrelShots.Clear();
            _firingEvents.Clear();
            _rocketSmoke.Clear();
        }
    }

    private void VerifyAirStrike()
    {
        using var world = _scenario.CreateAirStrikeWorld();
        var frames = new FrameExchange();
        var launches = new HashSet<string>();
        bool descended = false, climbed = false, ignited = false;
        int lowest = int.MaxValue;
        float bank = 0;
        int rounds = 0, groundHits = 0;
        try
        {
            for (int tick = 1; tick <= 250; tick++)
            {
                world.Step(tick == 1 ? TerrainScenario.AirStrikeCommands : []);
                Check(frames.TryPublish(world), "Could not publish air strike.");
                using var frame = frames.AcquireLatest()!;
                UpdateActors(frame.Poses, frame.Weapons, 1, tick, frame.TickRate);
                UpdateProjectiles(frame, 1, tick + 1);
                var plane = ActorPose(frame.Poses, new(3));
                lowest = Math.Min(lowest, plane.Current.Elevation);
                var basis = _actors[plane.Id].Node.Basis;
                float rise = basis.Z.Y;
                if (descended) bank = Math.Max(bank, Math.Abs(basis.X.Y));
                descended |= rise < -0.15f;
                climbed |= descended && rise > 0.15f;
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.WeaponFired)
                    {
                        var id = _weaponEffects[e.UnitType][e.Mount].Weapon.Id;
                        if (id == "attack-aircraft-autocannon")
                        {
                            rounds++;
                            if (FiringEffectsView.SurfaceOf(_combatCatalog, e.Impact) == ImpactSurface.Dust) groundHits++;
                        }
                        launches.Add(id);
                    }
                foreach (var shot in frame.Projectiles)
                {
                    var (weapon, style) = _weaponEffects[shot.UnitType][shot.Mount];
                    int age = (int)(tick - shot.Departure.Tick);
                    int delay = style.AirLaunchDelayTicks!.Value;
                    var motor = RocketSmokeView.Motor.At(style, weapon, shot, tick + 1, frame.TickRate);
                    if (age < delay) Check(motor.Exhaust == 0 && motor.SmokeSize == 0, "Exhaust before separation.");
                    if (age == delay)
                    {
                        Check(motor.Exhaust > 0, "Missing air launch exhaust.");
                        ignited |= delay > 0;
                    }
                    if (age == 0)
                    {
                        var socket = Display(shot.LaunchProjection!.Value.Origin!.Value);
                        Check(socket.DistanceTo(Display(shot.Departure.Origin)) > 0.35f &&
                            _missileModels[style.ProjectileModel!].Batch.Node.Multimesh.VisibleInstanceCount > 0,
                            "Missing model or air launch from the aircraft center.");
                    }
                }
            }
            GD.Print($"Sandbox3D air strike: {string.Join(", ", launches)}, minimum height {lowest}, pull-up {climbed}, bank {bank:F2}, rounds {rounds}, dust {groundHits}.");
            Check(launches.Count == 5 && ignited && climbed && lowest == 3584 && bank > 0.45f && rounds > 12 && groundHits > 3, "Incomplete air strike.");
        }
        finally
        {
            foreach (var actor in _actors.Values) actor.Node.Free();
            _actors.Clear();
            _rocketSmoke.Clear();
        }
    }

    private void VerifyDrops()
    {
        using var world = _scenario.CreateDropWorld();
        var frames = new FrameExchange();
        var commands = TerrainScenario.DropCommands.ToLookup(command => command.Tick);
        var lastHeight = new Dictionary<long, float>();
        int bombs = 0, grenades = 0, impacts = 0;
        try
        {
            for (int tick = 1; tick <= 150; tick++)
            {
                world.Step(commands[tick].ToArray());
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.ProjectileImpact) impacts++;
                Check(frames.TryPublish(world), "Could not publish air drops.");
                using var frame = frames.AcquireLatest()!;
                UpdateActors(frame.Poses, frame.Weapons, 1, tick, frame.TickRate);
                UpdateProjectiles(frame, 1, tick + 1);
                foreach (var shot in frame.Projectiles)
                {
                    var (weapon, style) = _weaponEffects[shot.UnitType][shot.Mount];
                    var mesh = _missileModels[style.ProjectileModel!];
                    bool grenade = weapon.Projectile == ProjectileKind.Grenade;
                    var origin = Display(shot.LaunchProjection!.Value.Origin!.Value);
                    var drop = DropPose(shot, origin, Display(shot.Previous), Display(shot.Current), 1, tick + 1, grenade);
                    Check(drop.IsFinite() && mesh.Batch.Node.Multimesh.VisibleInstanceCount > 0, "Air drop model missing.");
                    if (shot.Departure.Tick == tick)
                    {
                        var payload = _actors[shot.Departure.Source].Payload!;
                        Check(!payload.Visible && payload.GlobalPosition.DistanceTo(drop.Origin) < 0.001f &&
                            Math.Abs(payload.GlobalBasis.Scale.X * mesh.HalfLength - style.Size) < 0.001f,
                            "Air drop changed position or size at the release socket.");
                        if (grenade) grenades++; else bombs++;
                    }
                    else Check(drop.Origin.Y < lastHeight[shot.Id], "A released payload rose above its previous position.");
                    lastHeight[shot.Id] = drop.Origin.Y;
                }
            }
            Check(bombs == 2 && grenades == 2 && impacts == bombs + grenades,
                $"Air drops did not finish. Bombs {bombs}, grenades {grenades}, impacts {impacts}.");
            GD.Print($"Sandbox3D drops: {bombs} bombs and {grenades} grenades released at their sockets and fell to impact.");
        }
        finally
        {
            foreach (var actor in _actors.Values) actor.Node.Free();
            _actors.Clear();
        }
    }

    private void VerifyInterceptions()
    {
        using var world = _scenario.CreateInterceptionWorld();
        var frames = new FrameExchange();
        var commands = TerrainScenario.InterceptionCommands.ToLookup(command => command.Tick);
        var initial = new EntityPose[world.Count];
        world.CopyPoses(initial);
        var defense = ActorPose(initial, new(3));
        var view = new ActorView(_models[defense.UnitType], defense.UnitType);
        AddChild(view.Node);
        var turret = (Node3D)view.Node.FindChild("TurretSocket", recursive: true, owned: false);
        var fragments = _firingEffects.Node.GetNode<MultiMeshInstance3D>("ImpactFragments").Multimesh;
        var destroyed = new HashSet<long>();
        bool survivingHit = false, turningBeforeRelease = false, hadRelease = false;
        try
        {
            for (int tick = 1; tick <= 310; tick++)
            {
                world.Step(commands[tick].ToArray());
                WorldEvent? intercepted = null;
                bool contacted = false;
                foreach (var e in world.Events)
                {
                    if (e.Kind == WorldEventKind.ProjectileIntercepted) intercepted = e;
                    if (e.Kind == WorldEventKind.ProjectileImpact && e.Impact is { Airborne: true }) contacted = true;
                    AcceptFiringEvent(e);
                }
                Check(frames.TryPublish(world), "Could not publish the interception lab.");
                using var frame = frames.AcquireLatest()!;
                var pose = ActorPose(frame.Poses, defense.Id);
                var weapon = frame.Weapons[pose.WeaponOffset];
                WorldEvent? release = _barrelShots.Remove(defense.Id, out var shotEvent) ? shotEvent : null;
                const float alpha = 0.5f;
                view.Apply(pose, alpha, _terrain, frame.Tick, weapon, frame.TickRate, release);
                var forward = turret.GlobalBasis * Vector3.Forward;
                float measured = Mathf.Atan2(forward.X, forward.Z);
                float previous = Mathf.Atan2(weapon.PreviousFacing.X, weapon.PreviousFacing.Y);
                float current = Mathf.Atan2(weapon.Facing.X, weapon.Facing.Y);
                float expected = release is { } fired
                    ? Mathf.Atan2(fired.Departure.MountFacing.X, fired.Departure.MountFacing.Y)
                    : Mathf.LerpAngle(previous, current, alpha);
                Check(Math.Abs(Mathf.AngleDifference(measured, expected)) < 0.01f,
                    "The visible AA turret did not match the simulated aim at windup or release.");
                turningBeforeRelease |= !hadRelease && weapon.WindupEndTick > tick && Math.Abs(Mathf.AngleDifference(previous, measured)) > 0.05f;
                hadRelease |= release.HasValue;
                UpdateFiringEffects(frame, 0);
                if (intercepted is { } kill)
                {
                    destroyed.Add(kill.ProjectileId);
                    Check(fragments.VisibleInstanceCount == 3, "A successful interception must spawn three falling fragments.");
                    foreach (var shot in frame.Projectiles)
                        Check(shot.Id != kill.ProjectileId, "A destroyed munition must no longer render its rocket motor.");
                }
                else if (contacted)
                {
                    Check(fragments.VisibleInstanceCount == 0, "A rocket that survives a hit should not break apart.");
                    survivingHit = true;
                }
            }
            Check(destroyed.Count == 2 && survivingHit && fragments.VisibleInstanceCount == 0,
                "The lab must show cruise and ballistic interceptions, a nonlethal hit and finite debris.");
            Check(turningBeforeRelease && hadRelease, "The AA turret must visibly turn before releasing the interceptor.");
            GD.Print("Sandbox3D interceptions: staged turret turn, aligned release, cruise and ballistic breakup, intact hit and debris expiry.");
        }
        finally
        {
            view.Node.Free();
            _barrelShots.Clear();
            _firingEvents.Clear();
            _firingEffects.ClearInterceptions();
            _firingEffects.BeginFrame();
            _firingEffects.Publish();
            _rocketSmoke.Clear();
        }
    }

    private void VerifyRidgeCombat()
    {
        using var world = _scenario.CreateRidgeWorld();
        var frames = new FrameExchange(projectLaunchAim: true);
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
        float initialPitch = HowitzerAimPitch(world, frames, howitzer, reloading: false);
        Check(initialPitch > Mathf.DegToRad(25), "The howitzer must raise its barrel on the first frame of the order.");

        var shot = new ProjectilePose[1];
        bool clearedCrest = false;
        bool verifiedElevation = false;
        WorldPosition? impact = null;
        int targetHealth = target.Health;
        while (world.Tick < 130 && targetHealth == target.Health)
        {
            Check(!Fired(cannon.Id), "The direct weapon fired across the ridge.");
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.WeaponFired && e.Entity == howitzer)
                {
                    VerifyHowitzerBarrel(world, frames, e);
                    verifiedElevation = true;
                }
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
        Check(verifiedElevation && clearedCrest && targetHealth < target.Health && !world.IsVisible(1, target.Id),
            $"Expected a shell over the crest and damage to the hidden target. " +
            $"Cleared crest: {clearedCrest}, impact: {impact}, health: {targetHealth}, visible: {world.IsVisible(1, target.Id)}.");

        var clearPoint = _scenario.RidgePondCenter;
        Check(Mathf.IsEqualApprox(initialPitch, HowitzerAimPitch(world, frames, howitzer, reloading: true)),
            "The howitzer must keep its angle while reloading.");
        world.Step([Command(CommandKind.ForceFire, howitzer, clearPoint, 3)]);
        Check(HowitzerAimPitch(world, frames, howitzer, reloading: true) > initialPitch + 0.2f,
            "A new aiming point must raise the barrel immediately during reload.");
        world.Step([Command(CommandKind.Stop, howitzer, default, 4), Command(CommandKind.ForceFire, cannon.Id, clearPoint, 5),
            Command(CommandKind.Move, scout, _scenario.RidgeOverlook, 6)]);
        Check(frames.TryPublish(world), "Could not publish the cancelled aim.");
        using (var frame = frames.AcquireLatest(1)!)
        {
            var stopped = ActorPose(frame.Poses, howitzer);
            var mount = frame.Weapons[stopped.WeaponOffset];
            Check(mount.Reloading && mount.LaunchAim is null, "Stopping the howitzer must cancel its aim before reload ends.");
        }
        long windupDeadline = world.Tick + 35;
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
        VerifyHowitzerOnSlope(howitzer);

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

    private void VerifyHowitzerOnSlope(EntityId howitzer)
    {
        using var world = _scenario.CreateRidgeWorld();
        var grid = _scenario.RidgeGrid;
        var slope = new WorldPosition(40 * CellSize + CellSize / 2, 10 * CellSize + CellSize / 2);
        slope = slope with { Elevation = grid.SurfaceElevationAt(slope) };
        var poses = new EntityPose[world.Count];
        world.Step([new(1, 1, 1, CommandKind.Move, howitzer, slope)]);
        while (world.Tick < 180)
        {
            world.CopyPoses(poses);
            var pose = ActorPose(poses, howitzer);
            if (pose.Current == slope && pose.Previous == slope) break;
            world.Step();
        }
        Check(world.Tick < 180, "The howitzer could not reach the east slope.");
        // The western edge of a smaller body sits less than half a cell uphill.
        int radius = _orderCatalog.Units[ActorPose(poses, howitzer).UnitType].Body.HalfWidth;
        int uphill = grid.SurfaceElevationAt(slope with { X = slope.X - radius });
        var aim = _scenario.RidgeTarget;
        world.Step([new(world.Tick + 1, 1, 2, CommandKind.ForceFire, howitzer, aim)]);
        bool firedFromSlope = false;
        long deadline = world.Tick + 130;
        while (world.Tick < deadline)
        {
            foreach (var e in world.Events)
            {
                if (e.Entity != howitzer) continue;
                if (e.Kind == WorldEventKind.WeaponFired)
                {
                    int localSurface = grid.SurfaceElevationAt(e.SourcePosition);
                    Check(uphill > slope.Elevation && localSurface >= uphill - 1 && e.SourcePosition.Elevation >= localSurface + 128,
                        $"Expected clearance on the uphill edge: center {slope.Elevation}, edge {uphill}, ground {localSurface}, source {e.SourcePosition}.");
                    firedFromSlope = true;
                }
                if (e.Kind == WorldEventKind.ProjectileImpact)
                {
                    Check(firedFromSlope && Math.Abs(e.Position.X - aim.X) <= CellSize && Math.Abs(e.Position.Y - aim.Y) <= CellSize,
                        $"The howitzer shell struck at {e.Position} instead of clearing the slope towards {aim}.");
                    GD.Print("Sandbox3D slope combat: moved howitzer cleared its own slope and hit across the ridge.");
                    return;
                }
            }
            world.Step();
        }
        Check(false, "The howitzer never hit after moving to the slope.");
    }

    private float HowitzerAimPitch(SimulationWorld world, FrameExchange frames, EntityId howitzer, bool reloading)
    {
        Check(frames.TryPublish(world), "Could not publish the howitzer aim.");
        using var frame = frames.AcquireLatest(1)!;
        var pose = ActorPose(frame.Poses, howitzer);
        var mount = frame.Weapons[pose.WeaponOffset];
        Check(mount.LaunchAim.HasValue && mount.Reloading == reloading && world.Events.ToArray().All(e =>
            e.Entity != howitzer || e.Kind != WorldEventKind.WeaponFired), "Expected a planned trajectory without a new shot.");
        var view = new ActorView(_models[pose.UnitType], pose.UnitType);
        AddChild(view.Node);
        try
        {
            var pivot = (Node3D)view.Node.FindChild("BarrelPivot", recursive: true, owned: false);
            view.Apply(pose, 0, _terrain, frame.Tick, mount, frame.TickRate);
            float firstPitch = pivot.Rotation.X;
            view.Apply(pose, 0, _terrain, frame.Tick + frame.TickRate, mount, frame.TickRate);
            Check(firstPitch > 0 && firstPitch < pivot.Rotation.X && firstPitch < Mathf.DegToRad(8),
                "The howitzer must start raising the barrel immediately, with a limited angular step.");
            return pivot.Rotation.X;
        }
        finally { view.Node.Free(); }
    }

    private void VerifyMovingTurret(UnitCatalog catalog, string unitId, bool canFireWhileMoving)
    {
        int type = Array.FindIndex(catalog.Units.ToArray(), unit => unit.Id == unitId);
        int targetType = Array.FindIndex(catalog.Units.ToArray(), unit => unit.Id == "target-tank");
        var grid = new NavigationGrid(24, 18);
        using var world = new SimulationWorld(catalog.Units, 24 * CellSize, 18 * CellSize, navigationGrid: grid);
        var unit = world.AddInitialUnit(type, new(3 * CellSize, 7 * CellSize), 1);
        var target = world.AddInitialUnit(targetType, new(6 * CellSize, 4 * CellSize), 2);
        var frames = new FrameExchange(projectLaunchAim: true);
        var view = new ActorView(_models[type], type);
        AddChild(view.Node);
        try
        {
            var turret = (Node3D)view.Node.FindChild("TurretSocket", recursive: true, owned: false);
            var pivot = turret.GetNode<Node3D>(BarrelRig.PivotPath);
            world.Step([new(1, 0, 1, CommandKind.Move, unit, new(11 * CellSize, 7 * CellSize))]);
            bool aimedOnMove = false, firedOnMove = false;
            int travelledTicks = 0;
            while (world.Tick < 90)
            {
                Check(frames.TryPublish(world), "Could not publish the mobile gun scenario.");
                using (var frame = frames.AcquireLatest()!)
                {
                    var pose = ActorPose(frame.Poses, unit);
                    var weapon = frame.Weapons[pose.WeaponOffset];
                    WorldEvent? shot = null;
                    foreach (var e in world.Events)
                        if (e.Entity == unit && e.Kind == WorldEventKind.WeaponFired) shot = e;
                    view.Apply(pose, 0, _terrain, frame.Tick, weapon, frame.TickRate, shot);
                    if (pose.Current != pose.Previous)
                    {
                        travelledTicks++;
                        aimedOnMove |= weapon.LaunchAim is not null && Math.Abs(turret.Rotation.Y) > 0.1f && pivot.Rotation.X > 0.01f;
                        if (!canFireWhileMoving)
                            Check(weapon.LaunchAim is null && shot is null && Mathf.IsZeroApprox(turret.Rotation.Y) &&
                                Mathf.IsZeroApprox(pivot.Rotation.X), "A stationary-fire turret must travel with the hull.");
                        else if (shot is { } fired)
                        {
                            float rise = LaunchDirection(_models[type].TurretMount!.Weapon, fired.SourcePosition, fired.Position).Y;
                            Check(rise is > 0 and < 0.35f, "The tank round must leave on a shallow arc.");
                            firedOnMove = true;
                        }
                    }
                }
                if (firedOnMove || !canFireWhileMoving && travelledTicks >= 12) break;
                world.Step();
            }
            Check(travelledTicks >= 4 && (!canFireWhileMoving || aimedOnMove && firedOnMove),
                $"{unitId} did not show its configured aiming policy while travelling.");
            if (!canFireWhileMoving)
            {
                world.Step([new(world.Tick + 1, 0, 2, CommandKind.AttackTarget, unit, TargetEntity: target)]);
                bool raisedWhenStopped = false;
                long deadline = world.Tick + 45;
                while (world.Tick < deadline && !raisedWhenStopped)
                {
                    Check(frames.TryPublish(world), "Could not publish the stopped gun.");
                    using var frame = frames.AcquireLatest()!;
                    var pose = ActorPose(frame.Poses, unit);
                    view.Apply(pose, 0, _terrain, frame.Tick, frame.Weapons[pose.WeaponOffset], frame.TickRate);
                    raisedWhenStopped = pose.Current == pose.Previous && pivot.Rotation.X > 0.1f;
                    if (!raisedWhenStopped) world.Step();
                }
                Check(raisedWhenStopped, "The howitzer must start raising the barrel after it has stopped.");
            }
            GD.Print($"Sandbox3D {unitId}: turret and barrel verified in transit and at engagement.");
        }
        finally { view.Node.Free(); }
    }

    private void VerifyHowitzerBarrel(SimulationWorld world, FrameExchange frames, WorldEvent shot)
    {
        Check(frames.TryPublish(world), "Could not publish the howitzer launch.");
        using var frame = frames.AcquireLatest(1)!;
        var pose = ActorPose(frame.Poses, shot.Entity);
        var mount = frame.Weapons[pose.WeaponOffset];
        var model = _models[pose.UnitType];
        var view = new ActorView(model, pose.UnitType);
        AddChild(view.Node);
        try
        {
            var pivot = (Node3D)view.Node.FindChild("BarrelPivot", recursive: true, owned: false);
            var muzzle = pivot.GetNode<Node3D>("Barrel/ProjectileOrigin");
            view.Apply(pose, 0, _terrain, frame.Tick, mount, frame.TickRate, barrelShot: shot);
            var direction = LaunchDirection(model.TurretMount!.Weapon, shot.SourcePosition, shot.Position);
            var launchPoint = VisualMuzzle(pose.UnitType, shot.SourcePosition, shot.Departure, direction);
            var shell = frame.Projectiles[0];
            Check(pivot.RotationDegrees.X > 25 && pivot.GlobalPosition.DirectionTo(muzzle.GlobalPosition).Dot(direction) > 0.999f &&
                muzzle.GlobalPosition.DistanceTo(launchPoint) < 0.001f && shell.LaunchProjection is { LaunchTangent: { } tangent } &&
                mount.LaunchAim == tangent && Display(tangent).Normalized().Dot(direction) > 0.999f,
                "The forecast, barrel, launch effect and shell must share the arc's initial direction.");
            AcceptFiringEvent(shot);
            UpdateFiringEffects(frame, 0);
            var flashes = _firingEffects.Node.GetNode<MultiMeshInstance3D>("MuzzleFlashes").Multimesh;
            var shellAt = BatchOrigin(_projectiles.Node.Multimesh);
            var flashAt = BatchOrigin(flashes);
            Check(shellAt.DistanceTo(launchPoint) < 0.001f && flashes.VisibleInstanceCount == 1 && flashAt.DistanceTo(launchPoint) < 0.15f,
                $"Expected shell {shellAt} and flash {flashAt} at muzzle {launchPoint}. Flashes: {flashes.VisibleInstanceCount}.");
            float farPitch = pivot.Rotation.X;
            view.Apply(pose, 0.5f, _terrain, frame.Tick, mount, frame.TickRate);
            var recoil = launchPoint - muzzle.GlobalPosition;
            Check(recoil.Dot(direction) > 0.05f && recoil.Cross(direction).Length() < 0.001f,
                "Only the barrel should recoil along the bore axis.");
            var clearedAim = mount with { LaunchAim = null };
            view.Apply(pose, 0, _terrain, frame.Tick + 1, clearedAim, frame.TickRate);
            Check(pivot.Rotation.X > 0 && pivot.Rotation.X < farPitch,
                "Cancelling aim must begin lowering the barrel smoothly during reload.");
            view.Apply(pose, 0, _terrain, frame.Tick + frame.TickRate, clearedAim, frame.TickRate);
            Check(frame.Tick + frame.TickRate < mount.ReadyTick && Mathf.IsZeroApprox(pivot.Rotation.X),
                "The barrel must be able to return to rest before reload completes.");
            GD.Print($"Sandbox3D howitzer: barrel at {Mathf.RadToDeg(farPitch + model.Barrel!.RestPitch):F1}° with flash and shell at the muzzle.");
        }
        finally
        {
            view.Node.Free();
            _barrelShots.Clear();
            _firingEvents.Clear();
        }

        static Vector3 BatchOrigin(MultiMesh mesh)
        {
            var buffer = mesh.Buffer;
            return buffer.Length >= 12 ? new(buffer[3], buffer[7], buffer[11]) : Vector3.Zero;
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

    private void VerifyPowerArmorTransport()
    {
        using var world = _scenario.CreateWorld();
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        var armor = poses.Single(p => _orderCatalog.Units[p.UnitType].Id == "power-armor");
        var carrier = poses.Single(p => _orderCatalog.Units[p.UnitType].Id == "terrain-apc");
        world.Step([new(1, 1, 1, CommandKind.Enter, armor.Id, TargetEntity: carrier.Id)]);
        while (world.Tick < 120) world.Step();
        world.CopyPoses(poses);
        var passenger = ActorPose(poses, armor.Id);
        var roster = new TransportRoster();
        roster.Add(passenger, _orderCatalog.Units[armor.UnitType]);
        Check(passenger.Carrier == carrier.Id && roster.Used(carrier.Id) == 2,
            $"Boarding failed: {passenger.Current}, {passenger.Order}, host={carrier.Current}, aboard={passenger.Carrier}, seats={roster.Used(carrier.Id)}.");
        world.Step([new(121, 1, 2, CommandKind.Unload, carrier.Id)]);
        world.CopyPoses(poses);
        Check(ActorPose(poses, armor.Id).Carrier == default, "The terrain APC did not unload the armored soldier.");
    }

    private void VerifyQueuedTerrainGroup()
    {
        using var world = _scenario.CreateWorld();
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        var members = new EntitySet(poses.Where(pose => pose.Presentation.Owner == 1).Select(pose => pose.Id));
        WorldPosition Point(int x, int y)
        {
            var position = new WorldPosition(x * CellSize + CellSize / 2, y * CellSize + CellSize / 2);
            return position with { Elevation = _scenario.Grid.SurfaceElevationAt(position) };
        }

        world.Step([
            new(1, 0, 1, CommandKind.MoveSelected, Position: Point(19, 8), Recipients: members),
            new(1, 0, 2, CommandKind.MoveSelected, Position: Point(9, 18), Recipients: members, Queued: true),
            new(1, 0, 3, CommandKind.MoveSelected, Position: Point(25, 20), Recipients: members, Queued: true)
        ]);
        var frames = new FrameExchange();
        Check(frames.TryPublish(world), "Could not publish the queued group.");
        var finalSlots = new HashSet<WorldPosition>();
        using (var frame = frames.AcquireLatest()!)
            foreach (var id in members.Ids)
            {
                var queued = frame.PendingOrderGuides(id);
                Check(queued.Length == 2 && queued[1] is not null, "A unit lost the last waypoint while queuing.");
                var slot = queued[1]!.Value.Position;
                finalSlots.Add(slot with { Elevation = _scenario.Grid.SurfaceElevationAt(slot) });
            }
        Check(finalSlots.Count == members.Count, "The queued formation has duplicate final slots.");

        int trees = world.GroupRouteBuilds;
        while (world.Tick < 1500)
        {
            world.Step();
            trees += world.GroupRouteBuilds;
            foreach (var e in world.Events)
                Check(e.Kind != WorldEventKind.NoRoute || !members.Ids.Contains(e.Entity),
                    $"A group unit lost its route on tick {world.Tick}: {e.Entity}, {e.Position}.");
            world.CopyPoses(poses);
            int arrived = 0;
            foreach (var pose in poses)
                if (pose.Presentation.Owner == 1 && pose.Guide is null && pose.Current == pose.Previous &&
                    finalSlots.Contains(pose.Current)) arrived++;
            if (arrived != members.Count) continue;
            GD.Print($"Sandbox3D queued relief: {arrived} distinct slots reached across three orders at tick {world.Tick}, {trees} group trees.");
            return;
        }
        throw new InvalidOperationException("The queued group did not reach all of its positions after reversing across the slope.");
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
            VerifyPowerArmorTransport();
            VerifyInfantry(frame.Poses[^5], "Power armor", movementOnly: true);
            VerifyInfantry(frame.Poses[^4], "UAV operator", movementOnly: true);
            VerifyInfantry(frame.Poses[^3], "Sniper");
            _rocketeer = frame.Poses[^2].Id;
            _target = frame.Poses[^1].Id;
            VerifyRocketeerClips(frame.Poses[^2]);
            VerifyModularVehicles(frame);
            VerifySelectionAndCamera();
            VerifyCameraCursors();
            VerifyReliefPicking();
            Press(Key.M);
            var firstPixel = Pixel(FirstGoal);
            UpdateCursorAt(firstPixel);
            Check(_overlay.Cursor == RtsCursor.Move && _terrain.Pick(_camera, firstPixel) == FirstGoal &&
                FindChild("GroundCommandCursor") is null, "The raised move point should have only a screen cursor.");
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
                Check(scout.Guide is { Kind: UnitActionKind.Move, Position: var guideGoal } && guideGoal == FirstGoal &&
                    second.Guide is null && _overlay.Orders.Showing,
                    "The visible order guide must lead to the accepted current destination.");
                var pending = frame.PendingOrderGuides(_scout);
                Check(pending.Length == 1 && pending[0]?.Position == FinalGoal && frame.PendingOrderGuides(_secondScout).IsEmpty,
                    "The second arrow must use the exact queued ground point for the selected scout.");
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
                VerifyGroupOrderLines(frame);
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
                Check(_overlay.Cursor == RtsCursor.Attack,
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
                    animation.CurrentAnimation == "RpgFire" && _lightRockets.Node.Multimesh.VisibleInstanceCount == 1,
                    $"Rocketeer at tick {frame.Tick}: run={_rocketRan}, windup={_rocketAimed}, " +
                    $"firing={weapon.Animation.IsActive(frame.Tick)}, animation={animation.CurrentAnimation}, " +
                    $"visible rockets={_lightRockets.Node.Multimesh.VisibleInstanceCount}.");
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

    private void VerifyInfantry(EntityPose scout, string name, bool movementOnly = false)
    {
        var actor = _actors[scout.Id];
        var player = (AnimationPlayer)actor.Node.FindChild("AnimationPlayer", recursive: true, owned: false);
        string[] clips = movementOnly ? ["MixIdle", "MixRunLowReady"]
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
            var travelling = vehicle with { Previous = vehicle.Current with { Y = vehicle.Current.Y + 32 },
                Presentation = vehicle.Presentation with { BodyFacing = north, PreviousBodyFacing = north } };
            actor.Apply(travelling, 1, _terrain, frame.Tick);
            Check(turret.GetChildCount() == 1, "The modular vehicle must have a separate turret on its socket.");
            Check(animation.CurrentAnimation == "Drive" && animation.GetAnimation("Drive").GetTrackCount() > 0,
                "Moving the vehicle did not start its running gear animation.");
            int entry = TerrainScenario.RampStartX * CellSize;
            int y = (TerrainScenario.RampStartY + 1) * CellSize + CellSize / 2;
            var ramp = travelling with { Previous = new(entry - 64, y), Current = new(entry + 64, y, TerrainScenario.RampRise / 16) };
            var slope = new Vector3(-TerrainScenario.RampRise, CellSize, 0).Normalized();
            for (int i = 0; i <= 4; i++)
            {
                var now = frame.Timestamp + i * Stopwatch.Frequency / (4 * frame.TickRate);
                float alpha = RenderAlpha(frame, now);
                float expected = i / 4f;
                actor.Apply(ramp, alpha, _terrain, frame.Tick + 1);
                Check(Math.Abs(alpha - expected) < 0.0001f &&
                    actor.Node.Position.IsEqualApprox(Display(ramp.Previous).Lerp(Display(ramp.Current), expected)),
                    $"A vehicle skipped the intermediate position at {expected:P0} of a tick.");
                var up = Vector3.Up.Lerp(slope, expected).Normalized();
                var turretForward = turret.GlobalBasis * Vector3.Forward;
                Check(actor.Node.Basis.Y.Dot(up) > 0.99999f && Math.Abs(turretForward.Dot(up)) < 0.0001f &&
                    Math.Abs(turretForward.Dot(actor.Node.Basis.Z)) > 0.999f,
                    $"The vehicle or its travelling turret lost the slope at {expected:P0} of a tick.");
            }
            actor.Apply(ramp with { Presentation = ramp.Presentation with { BodyFacing = east } }, 1, _terrain, frame.Tick + 1);
            Check(actor.Node.Basis.Z.Y > 0.2f, "The vehicle nose did not pitch up when facing uphill.");
            actor.Apply(vehicle, 1, _terrain, frame.Tick);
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
        Check(MenuOpen && _session!.IsPaused, "Escape did not open the pause menu.");
        Press(Key.Escape);
        Check(!MenuOpen && _selection.Count == 2, "Closing the menu lost the selection.");
        ChangeSelection([], SelectionChange.Replace);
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

    private void VerifyCameraCursors()
    {
        var focus = _cameraFocus;
        var rotation = _camera.Rotation;
        _camera.Rotation = rotation with { Y = 0 };
        var edge = new Vector2(ViewRect.Position.X + 2, ViewRect.GetCenter().Y);
        _cameraFocus = new(_mapSize.X / 2, focus.Y, _mapSize.Y / 2);
        var outside = edge - Vector2.Right * 24;
        Check(EdgePanDirection(outside) == Vector2I.Left, "The camera must keep scrolling outside the viewport.");
        UpdateCursorAt(outside);
        Check(_overlay.Cursor == RtsCursor.Default, "An outside pointer must not draw the game's edge cursor.");
        UpdateCursorAt(edge);
        Check(_overlay.Cursor == RtsCursor.EdgeScroll && _overlay.ScrollDirection == Vector2I.Left,
            "The edge cursor must show the available scroll direction.");
        _cameraFocus.X = 0;
        var diagonal = new Vector2(edge.X, ViewRect.Position.Y + 2);
        UpdateCursorAt(diagonal);
        Check(_overlay.Cursor == RtsCursor.EdgeScroll && _overlay.ScrollDirection == Vector2I.Up,
            "The diagonal edge cursor must show the remaining direction along the boundary.");
        UpdateCursorAt(edge);
        Check(_overlay.Cursor == RtsCursor.EdgeBlocked && _overlay.ScrollDirection == Vector2I.Left,
            "The camera boundary must show the crossed arrow.");
        var center = ViewRect.GetCenter();
        Mouse(MouseButton.Middle, center, true);
        UpdateCursorAt(center);
        Check(_overlay.Cursor == RtsCursor.CameraPan, "Middle button down must switch the cursor before dragging.");
        Mouse(MouseButton.Middle, center, false);
        UpdateCursorAt(center);
        Check(_overlay.Cursor != RtsCursor.CameraPan, "Middle button up must restore the cursor at the pointer.");
        _cameraFocus = focus;
        _camera.Rotation = rotation;
        PositionCamera();
    }

    private void VerifyReliefPicking()
    {
        var cliff = new WorldPosition(19 * CellSize + 384, TerrainScenario.ReliefEndY * CellSize + CellSize / 2, TerrainScenario.PlateauElevation);
        var facePixel = Pixel(cliff);
        Check(_terrain.Pick(_camera, facePixel, out float faceDepth) is null && float.IsFinite(faceDepth),
            "The ray must hit the cliff face without picking ground behind it.");
        var scout = _actors[_scout];
        var originalPosition = scout.Node.Position;
        var offset = scout.PickCenter - originalPosition;
        var origin = _camera.ProjectRayOrigin(facePixel);
        var direction = _camera.ProjectRayNormal(facePixel);
        try
        {
            scout.Node.Position = origin + direction * (Mathf.Sqrt(faceDepth) + 1) - offset;
            Check(Pick(facePixel) != _scout, "A click through the cliff selected an obscured unit.");
            scout.Node.Position = origin + direction * (Mathf.Sqrt(faceDepth) - 1) - offset;
            Check(Pick(facePixel) == _scout, "A unit in front of the cliff could not be selected.");
        }
        finally { scout.Node.Position = originalPosition; }
        Click(MouseButton.Right, facePixel);
        var cursor = Pixel(FirstGoal);
        Check(_terrain.Pick(_camera, cursor) == FirstGoal, "The ray missed the exact raised target before zoom.");
        Mouse(MouseButton.WheelUp, cursor, true);
        Check(_terrain.Pick(_camera, cursor) == FirstGoal, "Zoom lost the raised point beneath the cursor.");
        Check(_terrain.Pick(_camera, Pixel(FinalGoal)) == FinalGoal, "The ramp ray did not recover the sub-cell target and its height.");
    }

    private void VerifyGroupOrderLines(FrameExchange.FrameLease frame)
    {
        var lines = _overlay.Orders;
        var firstGoal = Pixel(_groupFirstGoal);
        var secondGoal = Pixel(_groupSecondGoal);
        _selection.SetPrimary(_secondScout);
        UpdateOrderLines(frame);
        Check(lines.Segments.Length == 1 && lines.Segments[0].To == secondGoal &&
            lines.Segments[0].From == _camera.UnprojectPosition(_actors[_secondScout].Node.Position) &&
            lines.SecondaryMarkers.Length == 1 && lines.SecondaryMarkers[0].Position == firstGoal,
            "The primary scout must own the group arrow, with a dim marker at the other scout's destination.");

        ChangeSelection([_scout], SelectionChange.Replace);
        UpdateOrderLines(frame);
        Check(lines.Segments.Length == 1 && lines.Segments[0].To == firstGoal &&
            lines.Segments[0].From == _camera.UnprojectPosition(_actors[_scout].Node.Position) &&
            lines.SecondaryMarkers.IsEmpty, "A single scout must show its own destination and arrow.");
        ChangeSelection([_scout, _secondScout], SelectionChange.Replace);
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
        ChangeSelection([], SelectionChange.Replace);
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

    private void Press(Key key, bool control = false, bool alt = false)
    {
        using var input = new InputEventKey
        { Device = VerificationInputDevice, PhysicalKeycode = key, Pressed = true, CtrlPressed = control, AltPressed = alt };
        GetViewport().PushInput(input, inLocalCoords: true);
    }

    private static void Check(bool success, string error)
    {
        if (!success) throw new InvalidOperationException(error);
    }
}
