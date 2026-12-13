using DeclarativeContent;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Authoring;
using OpenWarfareRTS.Godot.Audio;
using OpenWarfareRTS.Godot.Rendering;

/// <summary>Executed by Godot itself: tests scene serialization, transforms and headless independent output.</summary>
public partial class MapAuthoringChecks : Node
{
    internal const string Sample = "res://content/labs/maps/AuthoringMap.tscn";
    private int _checks;

    public override void _Ready()
    {
        try
        {
            CheckIsometricGrenade();
            if (OS.GetCmdlineUserArgs().Contains("--verify-grenade-release"))
            {
                GetTree().Quit();
                return;
            }
            Run();
            MapTerrainChecks.Run(Check);
            CheckVisualLayers2D();
            CheckDiagonalRelief();
            CheckDiagonalCliffMap();
            CheckDiagonalRampsRocketeers();
            CheckAircraftOnReliefMaps();
            CheckAircraftOverMountainDecorations();
            CheckDirectFire();
            CheckShotProfiles("isometric");
            CheckShotProfiles("topdown");
            CheckCombatAudio();
            CheckBattleTraces();
            CheckInterceptionEffects();
            CheckBattleDamage("isometric");
            CheckBattleDamage("topdown");
            CheckBreakawaySprites("isometric");
            CheckBreakawaySprites("topdown");
            CheckCoastalWrecks();
            CheckIndirectFireMap();
            CheckIndirectFireMap(isometric: true);
            GD.Print($"OPENRTS_AUTHORING_CHECKS:{_checks} passed"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
        finally { foreach (Node child in GetChildren()) child.Free(); }
    }

    private void CheckBreakawaySprites(string mod)
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath($"res://content/{mod}/game.yaml"));
        var catalog = manifest.LoadUnits();
        var models = manifest.LoadModels();
        var damage = new BattleDamageView(catalog, models);
        var sprites = new SpriteWorldView(catalog, models) { Damage = damage };
        var camera = new Camera3D { RotationDegrees = new(mod == "isometric" ? -45 : -90, 0, 0) };
        AddChild(camera);
        AddChild(damage.Node);
        AddChild(sprites.Node);
        sprites.AlignDepthWithCamera(camera);
        var grid = new NavigationGrid(16, 16);
        using var world = new SimulationWorld(catalog.Units, 16384, 16384, navigationGrid: grid);
        var types = catalog.Units.ToList();
        int tank = Type("tank"), rotor = Type("tiltrotor"), apc = Type("apc-mg"), howitzer = Type("howitzer");
        var heavy = new EntityId(1);
        var weak = new EntityId(2);
        var aircraft = new EntityId(3);
        var vehicle = new EntityId(4);
        var artillery = new EntityId(5);
        var parkedAircraft = new EntityId(6);
        var upgradedVehicle = new EntityId(7);
        var shards = damage.Node.GetNode<MultiMeshInstance3D>("WreckShards").Multimesh;
        var frames = new FrameExchange();
        var heavyPosition = new WorldPosition(128, 7168);
        var weakPosition = new WorldPosition(4096, 7168);
        var flightPosition = new WorldPosition(7168, 4096, 3200);
        AcceptLoss(heavy, tank, heavyPosition, ProjectileKind.Cannon, catalog.Units[tank].MaxHealth);
        AcceptLoss(weak, tank, weakPosition, ProjectileKind.Hitscan, 9);
        AcceptLoss(aircraft, rotor, flightPosition, ProjectileKind.Missile, catalog.Units[rotor].MaxHealth);
        AcceptLoss(vehicle, apc, new(8192, 7168), ProjectileKind.Cannon, catalog.Units[apc].MaxHealth);
        AcceptLoss(artillery, howitzer, new(11264, 7168), ProjectileKind.Cannon, catalog.Units[howitzer].MaxHealth);
        AcceptLoss(parkedAircraft, rotor, new(9216, 4096), ProjectileKind.Missile, catalog.Units[rotor].MaxHealth);
        AcceptLoss(upgradedVehicle, apc, new(8192, 10240), ProjectileKind.Cannon, catalog.Units[apc].MaxHealth,
            states: types[apc].StateMask("cannon"));

        for (int tick = 0; tick < 8; tick++) world.Step();
        Draw();
        Check(damage.Wrecks[heavy] is { Part: "turret", Detached.Opacity: > 0 } turret &&
            turret.Detached.Offset.X < -0.3f && damage.Wrecks[weak] is
                { Effect: BattleDamageView.DestructionEffect.Burn, Part: null } &&
            damage.Wrecks[aircraft] is { Falling: true, Part: "rotor-left" } &&
            shards.VisibleInstanceCount >= 12, $"{mod} did not draw distinct burn, blast, and aircraft debris.");
        Check(damage.Wrecks[vehicle] is { Part: "turret" } && damage.Wrecks[artillery] is { Part: "turret" } &&
            damage.Wrecks[vehicle].Detached.Offset.Y > damage.Wrecks[artillery].Detached.Offset.Y &&
            damage.Wrecks[parkedAircraft].Part is null && damage.Wrecks[upgradedVehicle].Part == "cannon",
            $"{mod} did not use each model's lift, configuration, or airborne restrictions.");
        int withTurret = sprites.SpriteCount;
        for (int tick = 8; tick < 108; tick++) world.Step();
        Draw();
        Check(damage.Wrecks[heavy] is { Detached.Opacity: 0 } && shards.VisibleInstanceCount == 0 &&
            sprites.SpriteCount < withTurret, $"{mod} kept drawing a separated turret after the debris expired.");

        int Type(string id) => types.FindIndex(type => type.Id == id);

        void AcceptLoss(EntityId id, int type, WorldPosition point, ProjectileKind projectile, int amount, uint states = 0)
        {
            damage.Accept(new(1, WorldEventKind.Destroyed, id, point, type, Owner: 1)
            {
                Destruction = new(point, FacingDirection.North, point.Elevation > 0)
                {
                    Hit = new(amount, projectile, true, id == heavy ? new(-1, 0) : new(1, 0), point),
                    WeaponFacing = new(1, 0),
                    VisualStates = states
                }
            });
        }

        void Draw()
        {
            Check(frames.TryPublish(world), "Could not publish the breakaway sprite fixture.");
            using var frame = frames.AcquireLatest()!;
            damage.Apply(frame, 0, camera.Basis.Z);
            sprites.Apply(frame.Poses, 0, frame.Tick, frame.TickRate, frame.Weapons);
        }
    }

    private void CheckCoastalWrecks()
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath("res://content/isometric/game.yaml"));
        var catalog = manifest.LoadUnits();
        const int size = 1024, width = 24, depth = 32, shore = 6;
        byte water = catalog.Locomotion!.TerrainIndex("water");
        var grid = new NavigationGrid(width, depth,
            terrain: Enumerable.Range(0, width * depth).Select(i => i / width >= shore ? water : (byte)0));
        var sprites = new SpriteWorldView(catalog, manifest.LoadModels());
        var damage = new BattleDamageView(catalog);
        var camera = new Camera3D { Position = new(0, 7, 7), RotationDegrees = new(-45, 0, 0) };
        AddChild(camera); AddChild(damage.Node); AddChild(sprites.Node);
        sprites.Damage = damage;
        sprites.AlignDepthWithCamera(camera);
        sprites.SetFlightSurface(grid);

        using var world = new SimulationWorld(catalog.Units, width * size, depth * size, navigationGrid: grid);
        var types = catalog.Units.ToList();
        var aircraft = Add("fighter", 14, 28, 3800);
        var ship = Add("escort-corvette", 4, 10);
        var wet = Add("apc-mg", 8, 11);
        var dry = Add("apc-mg", 8, 3);
        var sub = Add("low-profile-submarine", 18, 12);
        world.Step([new(1, 0, 1, CommandKind.UseAbility, sub, Action: "submerge")]);
        for (int tick = 0; tick < 26; tick++) world.Step();
        world.Step(new[] { aircraft, ship, wet, dry, sub }.Select((id, i) => new WorldCommand(world.Tick + 1, 0, i + 2, CommandKind.Destroy, id)).ToArray());
        var loss = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.Destroyed && e.Entity == sub);
        Check(loss.Destruction is { Submergence: >= 0.75f } motion && motion.SupportTerrain == water,
            "The death event did not retain the submarine's submerged water contact.");
        foreach (var e in world.Events) damage.Accept(e);
        var deckWreck = new EntityId(99);
        var deckPosition = new WorldPosition(20 * size, 22 * size, 4096);
        damage.Accept(new(world.Tick, WorldEventKind.Destroyed, deckWreck, deckPosition, types.FindIndex(type => type.Id == "tank"))
        {
            Destruction = new(deckPosition, FacingDirection.North, false, water, DropToElevation: 0)
        });
        int droneType = types.FindIndex(type => type.Id == "kamikaze-drone");
        var interceptedDrone = new EntityId(97);
        var spentDrone = new EntityId(98);
        var dronePosition = new WorldPosition(20 * size, 14 * size, 2100);
        var droneLoss = new WorldEvent(world.Tick, WorldEventKind.Destroyed, interceptedDrone, dronePosition, droneType)
        {
            Destruction = new(dronePosition, FacingDirection.North, true)
        };
        damage.Accept(droneLoss);
        damage.Accept(new(world.Tick, WorldEventKind.ProjectileImpact, spentDrone, dronePosition, droneType));
        damage.Accept(droneLoss with { Entity = spentDrone });
        var frames = new FrameExchange();
        Draw();
        Check(damage.Wrecks[ship].InWater && damage.Wrecks[wet].InWater && !damage.Wrecks[dry].InWater &&
            damage.Wrecks[aircraft].Falling && damage.Wrecks[deckWreck] is { Falling: true, InWater: false } &&
            !damage.Wrecks.ContainsKey(sub) && sprites.SpriteCount >= 5,
            "Coastal casualties were not separated into sinking, airborne and dry wrecks.");
        Check(damage.Wrecks[interceptedDrone].Falling && !damage.Wrecks.ContainsKey(spentDrone),
            "An intercepted drone should tumble and a drone that detonated on impact should leave no second wreck.");
        for (int tick = 0; tick < 28; tick++) world.Step();
        Draw();
        Check(damage.Wrecks[ship].SinkDepth > 0.12f && damage.Wrecks[wet].SinkDepth > 0.12f &&
            damage.Wrecks[deckWreck] is { Falling: false, InWater: true, Position.Elevation: 0 } &&
            damage.Wrecks[dry].SinkDepth == 0 && damage.Node.GetNode<MultiMeshInstance3D>("WreckRipples").Multimesh.VisibleInstanceCount >= 3,
            "Sinking hulls and submarine should produce surface effects while the dry hull stays at ground level.");
        for (int tick = 28; tick < 75; tick++) world.Step();
        Draw();
        Check(damage.Wrecks[aircraft] is { Falling: false, InWater: true, SinkDepth: > 0 },
            "A plane hitting open water must splash down and sink.");
        for (int tick = 75; tick < 170; tick++) world.Step();
        Draw();
        Check(!damage.Wrecks.ContainsKey(ship) && !damage.Wrecks.ContainsKey(wet) &&
            !damage.Wrecks.ContainsKey(aircraft) && damage.Wrecks.ContainsKey(dry), "Sunken models must retire while the dry wreck remains.");

        EntityId Add(string id, int x, int y, int elevation = 0) =>
            world.AddInitialUnit(types.FindIndex(type => type.Id == id), new(x * size, y * size, elevation), 1);

        void Draw()
        {
            Check(frames.TryPublish(world), "Could not publish the coastal damage fixture.");
            using var frame = frames.AcquireLatest()!;
            damage.Apply(frame, 0, camera.Basis.Z);
            sprites.Apply(frame.Poses, 0, frame.Tick, frame.TickRate, frame.Weapons);
        }
    }

    private void CheckBattleDamage(string mod)
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath($"res://content/{mod}/game.yaml"));
        var catalog = manifest.LoadUnits();
        var models = manifest.LoadModels();
        var sprites = new SpriteWorldView(catalog, models);
        var damage = new BattleDamageView(catalog);
        sprites.Damage = damage;
        AddChild(sprites.Node);
        AddChild(damage.Node);
        using var world = new SimulationWorld(catalog.Units, 16384, 16384, navigationGrid: new NavigationGrid(16, 16));
        var types = catalog.Units.ToList();
        var tank = world.AddInitialUnit(types.FindIndex(type => type.Id == "tank"), new(3072, 4096), 1);
        var aircraft = world.AddInitialUnit(types.FindIndex(type => type.Id == "tiltrotor"), new(7680, 5680, 3200), 2);
        world.Step([new(1, 0, 1, CommandKind.Destroy, tank), new(1, 0, 2, CommandKind.Destroy, aircraft)]);
        foreach (var e in world.Events) damage.Accept(e);
        var frames = new FrameExchange();
        var eye = new Vector3(0, 0.65f, 0.76f);
        Draw();
        Check(damage.Wrecks[tank] is { Falling: false } && damage.Wrecks[aircraft] is { Falling: true } &&
            damage.Node.Multimesh.VisibleInstanceCount > 0 && sprites.SpriteCount >= 2, $"{mod} did not render wrecks and falling aircraft.");
        var departureFacing = damage.Wrecks[aircraft].Facing;
        for (int tick = 0; tick < 37; tick++) world.Step();
        Draw();
        Check(damage.Wrecks[aircraft] is { Falling: true } spinning && spinning.Facing != departureFacing,
            $"{mod} did not show a new heading during the longer fall.");
        for (int tick = 37; tick < 60; tick++) world.Step();
        Draw();
        Check(damage.Wrecks[aircraft] is { Falling: false, Position.Elevation: 0 } && sprites.SpriteCount >= 2,
            $"{mod} did not render the aircraft wreck at ground level.");
        var stoppedFacing = damage.Wrecks[aircraft].Facing;
        world.Step();
        Draw();
        Check(damage.Wrecks[aircraft].Facing == stoppedFacing, $"{mod} kept rotating the wreck after impact.");
        sprites.ClearWrecks();
        Draw();
        Check(sprites.SpriteCount == 0, $"{mod} did not clear the combat wrecks.");

        void Draw()
        {
            Check(frames.TryPublish(world), "Could not publish combat damage.");
            using var frame = frames.AcquireLatest()!;
            damage.Apply(frame, 0, eye);
            sprites.Apply(frame.Poses, 0, frame.Tick, frame.TickRate, frame.Weapons);
        }
    }

    private void CheckIsometricGrenade()
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath("res://content/isometric/game.yaml"));
        var catalog = manifest.LoadUnits();
        var models = manifest.LoadModels();
        int unit = catalog.Units.ToList().FindIndex(u => u.Id == "rifleman");
        var type = catalog.Units[unit];
        var position = new WorldPosition(4096, 4096);
        var target = position with { X = position.X + 2048 };
        var sprites = new SpriteWorldView(catalog, models);
        var effectCatalog = EffectCatalog.Load(manifest.Effects);
        var effects = new CombatEffectsView(catalog, effectCatalog, models);
        AddChild(sprites.Node); AddChild(effects.Node);
        var source = GD.Load<SpriteFrames>("res://resources/units/isometric/swat-rifleman.tres");
        var projectiles = new ProjectilePose[1];
        bool graphics = DisplayServer.GetName() != "headless";

        Vector4 AtlasRegion(SimulationWorld world, string atlas, float alpha)
        {
            var poses = new EntityPose[world.Count];
            var mounts = new WeaponPose[world.WeaponCount];
            world.CopyPoses(poses); world.CopyWeaponPoses(mounts);
            sprites.Apply(poses.AsSpan(0, 1), alpha, world.Tick, world.TickRate, mounts);
            var batch = sprites.Node.GetChildren().OfType<MultiMeshInstance3D>().Single(n => n.Multimesh.VisibleInstanceCount == 1);
            var material = (ShaderMaterial)batch.Multimesh.Mesh.SurfaceGetMaterial(0);
            Check(material.GetShaderParameter("sprite_texture").As<Texture2D>().ResourcePath.EndsWith("/swat-" + atlas + ".png"),
                $"Rifleman at tick {world.Tick} used the wrong atlas, expected {atlas}.");
            return material.GetShaderParameter("uv_rect").AsVector4();
        }

        Vector4 FrameRegion(string clip, int frame)
        {
            var texture = (AtlasTexture)source.GetFrameTexture(clip, frame);
            var rect = texture.Region;
            var size = texture.Atlas.GetSize();
            return new(rect.Position.X / size.X, rect.Position.Y / size.Y, rect.Size.X / size.X, rect.Size.Y / size.Y);
        }

        using var world = new SimulationWorld(catalog.Units, 12288, 12288);
        var id = world.AddInitialUnit(unit, position, 1);
        world.Step([new(1, 0, 1, CommandKind.UseAbility, id, target, Action: "grenade")]);
        Check(world.ProjectileCount == 0 && AtlasRegion(world, "throw-windup", 0).IsEqualApprox(FrameRegion("throw-windup-2", 0)),
            "The eastward throw did not begin on its first held-grenade frame.");
        var mounts = new WeaponPose[type.Weapons.Count];
        world.CopyWeaponPoses(mounts);
        var grenade = mounts.Single(p => type.Weapons[p.Mount].Id == "grenade");
        long release = grenade.WindupEndTick;
        Check(release == 19, "The isometric throw must wind up for 18 ticks.");
        while (world.Tick < release - 1)
        {
            world.Step();
            Check(world.ProjectileCount == 0, "Grenade appeared before the release tick.");
        }
        Check(AtlasRegion(world, "throw-windup", 1).IsEqualApprox(
            FrameRegion("throw-windup-2", source.GetFrameCount("throw-windup-2") - 1)),
            "The last pre-release snapshot must still display the grenade in hand.");
        world.Step();
        Check(world.Tick == release && world.ProjectileCount == 1 && world.Events.ToArray().Count(e => e.Kind == WorldEventKind.WeaponFired) == 1 &&
            AtlasRegion(world, "throw-release", 0).IsEqualApprox(FrameRegion("throw-release-2", 0)),
            "The projectile and first empty-hand frame must appear on the same tick.");
        world.CopyProjectilePoses(projectiles);
        effects.Apply(projectiles, 0, world.Tick);
        var shot = effects.Node.GetNode<MultiMeshInstance3D>("drone-grenade").Multimesh;
        var rifleModel = models.Models["infantry-rifleman"];
        var local = rifleModel.Animations["throw"].LaunchLocal!.Value;
        var origin = new Vector3(4, SpriteWorldView.OverlayHeight, 4);
        var expected = origin + new Vector3(-(float)local.Z, (float)local.Y, (float)local.X) * (float)rifleModel.Scale;
        var projectile = projectiles[0];
        var style = effectCatalog.Weapons[type.Weapons[projectile.Mount].Weapon.Id];
        var launch = effects.LaunchVisual(unit, projectile.Mount, projectile.Departure, style, Vector3.Right);
        Check(shot.VisibleInstanceCount == 1 && launch is { } departure && departure.Center.IsEqualApprox(expected),
            $"The projectile did not start at the east-facing release hand. Expected {expected}, got {launch?.Center}, visible count {shot.VisibleInstanceCount}.");
        if (graphics) Check(shot.GetInstanceTransform(0).Origin.IsEqualApprox(expected), "The rendered grenade did not start in the hand.");

        world.Step([new(release + 1, 0, 2, CommandKind.Move, id, position with { Y = position.Y + 96 })]);
        AtlasRegion(world, "travel", 0);
        var flight = new List<Vector3> { expected };
        while (world.ProjectileCount > 0)
        {
            world.CopyProjectilePoses(projectiles);
            effects.Apply(projectiles, 1, world.Tick);
            if (graphics) flight.Add(shot.GetInstanceTransform(0).Origin);
            world.Step();
        }
        Check(world.Events.ToArray().Any(e => e.Kind == WorldEventKind.ProjectileImpact && e.Position == target),
            "The released grenade lost its original target after a move order.");
        AtlasRegion(world, "stand", 0);
        if (graphics)
        {
            float peak = flight.Max(p => p.Y);
            Check(peak > expected.Y + 0.3f && flight[^1].Y < peak - 0.5f, "The grenade did not rise and then descend.");
            Check(flight.Zip(flight.Skip(1)).All(pair => pair.First.X < pair.Second.X &&
                MathF.Abs(pair.First.Y - pair.Second.Y) < 0.55f), "The grenade turned back or snapped vertically.");
        }

        using var cancelled = new SimulationWorld(catalog.Units, 12288, 12288);
        id = cancelled.AddInitialUnit(unit, position, 1);
        cancelled.Step([new(1, 0, 1, CommandKind.UseAbility, id, target, Action: "grenade")]);
        cancelled.Step([new(2, 0, 2, CommandKind.Stop, id)]);
        AtlasRegion(cancelled, "stand", 0);
        while (cancelled.Tick <= release) cancelled.Step();
        Check(cancelled.ProjectileCount == 0, "Cancelling windup left a ghost throw.");

        using var shooting = new SimulationWorld(catalog.Units, 12288, 12288);
        var shooter = shooting.AddInitialUnit(unit, position, 1);
        var enemy = shooting.AddInitialUnit(unit, target, 2);
        shooting.Step([new(1, 0, 1, CommandKind.AttackTarget, shooter, TargetEntity: enemy)]);
        WorldEvent fired = default;
        for (int tick = 1; tick <= 12; tick++)
        {
            fired = shooting.Events.ToArray().FirstOrDefault(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == shooter);
            if (fired.Departure.Tick > 0) break;
            shooting.Step();
        }
        Check(fired.Departure.Tick > 0 && AtlasRegion(shooting, "shoot", 0).IsEqualApprox(FrameRegion("shoot-2", 0)),
            "The first firing frame did not face the target.");
        var muzzle = rifleModel.Parts.Single(p => p.Id == "body").MuzzleLocal!.Value;
        var muzzleEast = origin + new Vector3(-(float)muzzle.Z, (float)muzzle.Y, (float)muzzle.X) * (float)rifleModel.Scale;
        var rifleLaunch = effects.LaunchVisual(unit, fired.Mount, fired.Departure, effectCatalog.Weapons["rifleman"], Vector3.Right);
        Check(rifleLaunch is { } barrel && barrel.Center.IsEqualApprox(muzzleEast),
            "The rifle launch point did not follow the firing direction independently of the body.");
        effects.Accept(fired); effects.Apply([], 0, shooting.Tick);
        var tracers = effects.Node.GetNode<MultiMeshInstance3D>("FiringEffects/BulletTracers").Multimesh;
        var flashes = effects.Node.GetNode<MultiMeshInstance3D>("FiringEffects/MuzzleFlashes").Multimesh;
        var impacts = effects.Node.GetNode<MultiMeshInstance3D>("FiringEffects/BulletImpacts").Multimesh;
        Check(tracers.VisibleInstanceCount == 1 && flashes.VisibleInstanceCount == 1 && impacts.VisibleInstanceCount == 0 &&
            effects.Node.GetNode<MultiMeshInstance3D>("Tracers").Multimesh.VisibleInstanceCount == 0,
            "A rifle shot should start with the dedicated flash and tracer.");
        if (graphics)
        {
            var trace = tracers.GetInstanceTransform(0);
            Check((trace.Origin - trace.Basis.X / 2).IsEqualApprox(muzzleEast) && trace.Basis.X.Length() < 1,
                "The short rendered tracer did not start at the muzzle.");
        }
        effects.Apply([], 0, shooting.Tick + 3);
        Check(tracers.VisibleInstanceCount == 0 && flashes.VisibleInstanceCount == 0 && impacts.VisibleInstanceCount == 1,
            "The impact should follow the flash and tracer.");
        effects.Apply([], 0, shooting.Tick + 8);
        Check(impacts.VisibleInstanceCount == 0 && effects.ActiveEffects == 0, "Expired shots should leave no effect.");
        var profiles = new FiringEffectsView(dynamicLights: false);
        AddChild(profiles.Node);
        var shortTracer = profiles.Node.GetNode<MultiMeshInstance3D>("BulletTracers").Multimesh;
        var bulletImpact = profiles.Node.GetNode<MultiMeshInstance3D>("BulletImpacts").Multimesh;
        var pistol = effectCatalog.Weapons["operator-pistol"];
        var sniper = effectCatalog.Weapons["sniper-rifle"];
        var autocannon = effectCatalog.Weapons["autocanon"];
        profiles.BeginFrame();
        profiles.DrawShot(Vector3.Zero, Vector3.Right * 5, pistol, 0.09f, Vector3.Up);
        profiles.DrawShot(Vector3.Zero, Vector3.Right * 5, sniper, 0.09f, Vector3.Up);
        profiles.Publish();
        Check(shortTracer.VisibleInstanceCount == 1 && bulletImpact.VisibleInstanceCount == 1 &&
            Mathf.IsEqualApprox(shortTracer.Buffer[0], (float)pistol.SmallArms!.TracerLength),
            "The pistol should still show its short tracer when the faster rifle shot reaches the target.");
        Check(autocannon.SmallArms!.TracerLength > sniper.SmallArms!.TracerLength &&
            effectCatalog.Weapons["bastion-laser"].SmallArms is null && effectCatalog.Weapons["bastion-railgun"].SmallArms is null,
            "Autocannon and energy weapon effects must retain their separate profiles.");
        var fragments = profiles.Node.GetNode<MultiMeshInstance3D>("ImpactFragments").Multimesh;
        var rings = profiles.Node.GetNode<MultiMeshInstance3D>("WaterRings").Multimesh;
        var cannon = effectCatalog.Weapons["cannon"];
        var terrain = catalog.Locomotion!;
        int tank = catalog.Units.ToList().FindIndex(actor => actor.Id == "tank");
        (ImpactContact Contact, ImpactSurface Surface, int Clouds, int Fragments, int Rings)[] cases =
        [
            (new(default, Terrain: terrain.TerrainIndex("grass")), ImpactSurface.Dust, 2, 0, 0),
            (new(default, Terrain: terrain.TerrainIndex("water")), ImpactSurface.Water, 1, 5, 1),
            (new(default, UnitType: tank, Terrain: terrain.TerrainIndex("water")), ImpactSurface.Metal, 1, 5, 0),
            (new(default, Airborne: true), ImpactSurface.Air, 1, 0, 0)
        ];
        foreach (var sample in cases)
        {
            var surface = FiringEffectsView.SurfaceOf(catalog, sample.Contact);
            profiles.BeginFrame();
            profiles.DrawProjectileImpact(Vector3.Zero, cannon, 0.25f, Vector3.Up, surface, Vector3.Right);
            profiles.Publish();
            Check(surface == sample.Surface && bulletImpact.VisibleInstanceCount == sample.Clouds &&
                fragments.VisibleInstanceCount == sample.Fragments && rings.VisibleInstanceCount == sample.Rings,
                $"Wrong impact response for {sample.Surface}.");
        }
        profiles.Node.Free();
        var droneType = catalog.Units.ToList().FindIndex(u => u.Id == "grenade-drone");
        var dropStyle = effectCatalog.Weapons["drone-dropped-grenade"];
        Check(dropStyle.AirDrop && !style.AirDrop && dropStyle.ProjectileModel == style.ProjectileModel,
            "The drone and rifleman should share the grenade mesh with distinct release animations.");
        using var drops = new SimulationWorld(catalog.Units, 12288, 12288);
        var drone = drops.AddInitialUnit(droneType, new(6144, 6144, 2048), 1);
        var poses = new EntityPose[1];
        var channels = new WeaponPose[1];
        int AttachedParts()
        {
            drops.CopyPoses(poses);
            drops.CopyWeaponPoses(channels);
            sprites.Apply(poses, 1, drops.Tick, drops.TickRate, channels);
            return sprites.Node.GetChildren().OfType<MultiMeshInstance3D>().Sum(n => n.Multimesh.VisibleInstanceCount);
        }
        int loaded = AttachedParts();
        drops.Step([new(1, 0, 1, CommandKind.ForceFire, drone, new(6144, 4700))]);
        while (drops.ProjectileCount == 0 && drops.Tick < 30) drops.Step();
        Check(drops.ProjectileCount == 1 && AttachedParts() == loaded - 1, "The released grenade remained attached to the drone.");
        drops.CopyProjectilePoses(projectiles);
        var dropped = projectiles[0];
        var socket = effects.LaunchVisual(droneType, 0, dropped.Departure, dropStyle, Vector3.Down);
        var center = new Vector3(dropped.Departure.Origin.X, dropped.Departure.Origin.Elevation, dropped.Departure.Origin.Y) / 1024f;
        var offset = new Vector3(0, 0.298f - 0.159f, -0.315f - 0.149f) * 0.4f;
        Check(socket is { } anchor && anchor.Center.IsEqualApprox(center + offset + Vector3.Up * SpriteWorldView.OverlayHeight),
            "The drone release must include both the module and grenade offsets.");
        effects.Apply(projectiles, 1, drops.Tick, reliefProjection: true);
        Check(shot.VisibleInstanceCount == 1, "The grenade mesh disappeared at separation.");
        if (graphics) Check(shot.GetInstanceTransform(0).Origin.IsEqualApprox(socket!.Value.Center),
            "The visible grenade jumped at separation.");
        drops.Step([new(drops.Tick + 1, 0, 2, CommandKind.Stop, drone)]);
        while (drops.Tick < channels[0].ReadyTick) drops.Step();
        Check(AttachedParts() == loaded, "The drone did not present its remaining grenade after reload.");
        GD.Print("OPENRTS_GRENADE_RELEASE:PASS hand throw, drone socket, separation and reload");

        int fighter = catalog.Units.ToList().FindIndex(u => u.Id == "fighter");
        using var pass = new SimulationWorld(catalog.Units, 24576, 24576);
        var jet = pass.AddInitialUnit(fighter, new(12288, 19456, 5120), 1);
        var stores = effects.Node.GetNode<MultiMeshInstance3D>("air-missile").Multimesh;
        void DrawPass()
        {
            pass.CopyPoses(poses);
            pass.CopyWeaponPoses(channels);
            pass.CopyProjectilePoses(projectiles);
            effects.Apply(projectiles.AsSpan(0, pass.ProjectileCount), 1, pass.Tick, reliefProjection: true,
                actors: poses, weapons: channels);
        }
        pass.Step([new(1, 0, 1, CommandKind.ForceFire, jet, new(12288, 6144))]);
        DrawPass();
        Check(stores.VisibleInstanceCount == 2, "Fighter should carry two ready missiles.");
        while (pass.ProjectileCount == 0 && pass.Tick < 90) pass.Step();
        DrawPass();
        Check(pass.ProjectileCount == 1 && stores.VisibleInstanceCount == 2 && channels[0].NextOutlet == 1,
            "One wing store must become the airborne missile on the release frame.");
        var start = projectiles[0].LaunchProjection!.Value.Origin!.Value;
        var releasePoint = new Vector3(start.X, start.Elevation, start.Y) / 1024f + Vector3.Up * SpriteWorldView.OverlayHeight;
        if (graphics) Check(stores.GetInstanceTransform(1).Origin.IsEqualApprox(releasePoint),
            "Fighter missile jumped at release.");
        pass.Step();
        DrawPass();
        var missile = catalog.Units[fighter].Weapon!;
        var motor = RocketSmokeView.Motor.At(effectCatalog.Weapons[missile.Id], missile, projectiles[0], pass.Tick + 1, pass.TickRate);
        Check(motor.Exhaust == 0 && motor.SmokeSize == 0 && (!graphics ||
            stores.GetInstanceTransform(1).Origin.Y < releasePoint.Y), "Fighter missile must fall before ignition.");
        GD.Print("OPENRTS_AIR_LAUNCH:PASS wing stores, separation and delayed ignition");
    }

    private void CheckVisualLayers2D()
    {
        var root = GD.Load<PackedScene>("res://content/labs/maps/RockyPass.tscn").Instantiate<OpenRtsMap2D>();
        AddChild(root);
        var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(root.ContentManifest)).LoadUnits();
        var original = MapCompiler.Compile(MapSceneExtractor2D.Extract(root), catalog);
        var terrain = root.Terrain!;
        var ramp = new Vector2I(15, 14);
        var atlas = terrain.GetCellAtlasCoords(ramp);
        int source = terrain.GetCellSourceId(ramp);
        TileMapLayer Overlay(OpenRtsMap2D map, Vector2I at, Vector2I tile)
        {
            var overlay = new TileMapLayer { TileSet = map.Terrain!.TileSet };
            map.AddChild(overlay);
            overlay.Owner = map;
            overlay.SetCell(at, 0, tile);
            return overlay;
        }
        var lower = Overlay(root, ramp, atlas);
        var upper = Overlay(root, ramp, Vector2I.Zero);
        root.VisualLayers = [lower, upper];
        var colored = MapCompiler.Compile(MapSceneExtractor2D.Extract(root), catalog);
        Check(colored.GameplayFingerprint == original.GameplayFingerprint && colored.DataFingerprint != original.DataFingerprint &&
            colored.Map.VisualAt(ramp.X, ramp.Y) == "grass" && colored.Source.Surface!.SequenceEqual(original.Source.Surface!),
            "The last visual paint must win without replacing the gameplay ramp.");
        root.VisualLayers = [upper, lower];
        Check(MapCompiler.Compile(MapSceneExtractor2D.Extract(root), catalog).Write() == original.Write(),
            "Swapping visual layer priority did not restore the original appearance.");
        using var packed = new PackedScene();
        Check(packed.Pack(root) == Error.Ok, "Visual layers could not be serialized.");
        var reopened = packed.Instantiate<OpenRtsMap2D>();
        try
        {
            Check(reopened.VisualLayers.Count == 2 && MapCompiler.Compile(MapSceneExtractor2D.Extract(reopened), catalog).Write() == original.Write(),
                "Visual layer order did not survive serialization.");
        }
        finally { reopened.Free(); }
        var seams = MapReliefDiagnostics.Scan(original.Map.Grid).ToHashSet();
        terrain.SetCell(ramp, source, Vector2I.Zero);
        var changed = MapCompiler.Compile(MapSceneExtractor2D.Extract(root), catalog);
        Check(MapReliefDiagnostics.Scan(changed.Map.Grid).Except(seams).Any(edge => edge.Ramp && (edge.Cell == ramp || edge.Neighbor == ramp)),
            "Replacing a ramp tile did not flag its newly discontinuous seam.");
        terrain.SetCell(ramp, source, atlas, (int)TileSetAtlasSource.TransformFlipH);
        Reject(() => MapSceneExtractor2D.Extract(root), "A visual layer hid an invalid flipped gameplay ramp.");

        var cliff = GD.Load<PackedScene>("res://content/labs/maps/DiagonalCliffs.tscn").Instantiate<OpenRtsMap2D>();
        AddChild(cliff);
        var cliffCatalog = GameManifest.Load(ProjectSettings.GlobalizePath(cliff.ContentManifest)).LoadUnits();
        var before = MapCompiler.Compile(MapSceneExtractor2D.Extract(cliff), cliffCatalog);
        var cut = cliff.Terrain!.GetUsedCells().First(cell => cliff.Terrain.GetCellTileData(cell).GetCustomData("UpperTerrainId").AsString() == "water");
        var shoreAtlas = (TileSetAtlasSource)cliff.Terrain.TileSet!.GetSource(0);
        var shoreTile = cliff.Terrain.GetCellAtlasCoords(cut);
        int shoreAlternative = shoreAtlas.CreateAlternativeTile(shoreTile);
        try
        {
            shoreAtlas.GetTileData(shoreTile, shoreAlternative).SetCustomData("UpperVisualId", "mud");
            var overlay = Overlay(cliff, cut, shoreTile);
            overlay.SetCell(cut, 0, shoreTile, shoreAlternative);
            cliff.VisualLayers = [overlay];
            var after = MapCompiler.Compile(MapSceneExtractor2D.Extract(cliff), cliffCatalog);
            Check(after.Map.UpperVisualAt(cut.X, cut.Y) == "mud" && after.GameplayFingerprint == before.GameplayFingerprint &&
                after.DataFingerprint != before.DataFingerprint, "Visual styling of the upper triangle changed gameplay.");
        }
        finally { shoreAtlas.RemoveAlternativeTile(shoreTile, shoreAlternative); }
    }

    private void CheckDirectFire()
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath("res://content/isometric/game.yaml"));
        var catalog = manifest.LoadUnits();
        var models = manifest.LoadModels();
        var effects = EffectCatalog.Load(manifest.Effects);
        var view = new CombatEffectsView(catalog, effects, models);
        AddChild(view.Node);
        var units = catalog.Units.ToList();
        int targetType = units.FindIndex(unit => unit.Id == "rifleman");
        var rounds = new ProjectilePose[1];
        foreach (var name in new[] { "tank", "rocketeer" })
        {
            int type = units.FindIndex(unit => unit.Id == name);
            var weapon = units[type].Weapons[0].Weapon;
            var style = effects.Weapons[weapon.Id];
            var batch = view.Node.GetChildren().OfType<MultiMeshInstance3D>().Single(node =>
                (node.Multimesh.Mesh.SurfaceGetMaterial(0) as StandardMaterial3D)?.AlbedoTexture?.ResourcePath == style.ProjectileTexture)
                .Multimesh;
            view.Clear();
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                catalog.Units, 12288, 12288, players: [new(1, "Blue"), new(2, "Red"), new(3, "Green")]);
            var source = world.AddInitialUnit(type, new(4096, 4096), 1);
            var target = world.AddInitialUnit(targetType, new(8192, 4096), 2);
            world.Step([new(1, 0, 1, CommandKind.AttackTarget, source, TargetEntity: target)]);
            while (world.ProjectileCount == 0 && world.Tick <= 15) world.Step();
            Check(world.ProjectileCount == 1, name + ": direct fire fixture must launch one shot.");
            var fired = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.WeaponFired && e.Entity == source);
            world.CopyProjectilePoses(rounds);
            var shot = rounds[0];
            var muzzle = view.LaunchVisual(type, shot.Mount, shot.Departure, style, Vector3.Right);
            view.Apply(rounds, 1, world.Tick);
            var previous = Center();
            Check(shot.Current == fired.SourcePosition && muzzle.HasValue && previous.IsEqualApprox(muzzle.Value.Center),
                name + ": the first shot must use the simulated and rendered launch anchors.");

            for (int i = 0; i < 5; i++)
            {
                world.Step();
                world.CopyProjectilePoses(rounds);
                view.Apply(rounds, 0, world.Tick);
                Check(Center().IsEqualApprox(previous), name + ": the projectile jumped between published frames.");
                view.Apply(rounds, 1, world.Tick);
                var current = Center();
                Check(current.X > previous.X, name + ": projectile moved away from its target in the initial flight.");
                previous = current;
            }
            world.Step([new(world.Tick + 1, 0, 2, CommandKind.Remove, source),
                new(world.Tick + 1, 0, 3, CommandKind.Spawn, Position: new(8192, 6144), UnitType: targetType, Owner: 3)]);
            var exchange = new FrameExchange();
            Check(exchange.TryPublish(world), "Could not publish the flight after its shooter was removed.");
            using var observed = exchange.AcquireLatest(viewer: 2)!;
            Check(!observed.Poses.ToArray().Any(p => p.Id == source) && observed.Projectiles.Length == 1 &&
                observed.Projectiles[0].LaunchProjection is { } anchor && anchor.Origin == fired.SourcePosition,
                name + ": the observer lost the previously seen launch anchor when the shooter disappeared.");
            using var lateObserver = exchange.AcquireLatest(viewer: 3)!;
            Check(lateObserver.Projectiles.Length == 1 && lateObserver.Projectiles[0].Departure == default &&
                lateObserver.Projectiles[0].LaunchProjection is { Origin: null },
                name + ": a viewer who missed the launch must receive altitude data without its origin.");
            view.Apply(observed.Projectiles, 1, world.Tick);
            float height = Center().Y;
            view.Apply(lateObserver.Projectiles, 1, world.Tick);
            Check(Mathf.IsEqualApprox(Center().Y, height),
                name + ": the projectile altitude changed between visible and hidden launch views.");

            Vector3 Center()
            {
                var data = batch.Buffer;
                return new(data[3], data[7], data[11]);
            }
        }
    }

    private void CheckCombatAudio()
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath("res://content/topdown/game.yaml"));
        var catalog = manifest.LoadUnits();
        int apc = catalog.Units.ToList().FindIndex(unit => unit.Id == "apc-mg");
        int tank = catalog.Units.ToList().FindIndex(unit => unit.Id == "tank");
        int howitzer = catalog.Units.ToList().FindIndex(unit => unit.Id == "howitzer");
        int machineGun = catalog.Units[apc].Weapons.ToList().FindIndex(mount => mount.Id == "option-mg");
        var effects = new CombatEffectsView(catalog, EffectCatalog.Load(manifest.Effects), manifest.LoadModels());
        var audio = new CombatAudio(catalog, effects.Style);
        var camera = new Camera3D
        {
            Position = new(16, 20, 16), RotationDegrees = new(-90, 0, 0),
            Projection = Camera3D.ProjectionType.Orthogonal, Size = 12
        };
        AddChild(camera);
        AddChild(audio.Node);
        var area = camera.GetViewport().GetVisibleRect();
        var center = Point(16, 16);
        var offscreen = Point(33, 16);
        var voices = audio.Node.GetChildren().OfType<AudioStreamPlayer2D>().ToArray();
        try
        {
            audio.BeginFrame(camera, area, 100, 25);
            for (int i = 0; i < 80; i++)
                audio.Accept(new(100, WorldEventKind.WeaponFired, new((uint)i + 1), UnitType: apc, Mount: machineGun, SourcePosition: center));
            audio.Accept(new(100, WorldEventKind.WeaponFired, new(101), UnitType: tank, SourcePosition: offscreen));
            audio.FinishFrame([]);
            var cannon = voices.SingleOrDefault(voice => voice.Playing && voice.Stream.ResourceName == "Cannon");
            Check(voices.Count(voice => voice.Playing) == 2 && voices.Count(voice =>
                voice.Playing && voice.Stream.ResourceName == "MachineGun") == 1,
                "Simultaneous machine guns in one location should share one voice.");
            Check(!camera.IsPositionInFrustum(new Vector3(33, 0, 16)) && cannon is not null &&
                cannon.Position.X > area.GetCenter().X && cannon.VolumeLinear < 0.2f,
                "An off-screen cannon should be quieter and audible on the correct side.");

            audio.Clear();
            audio.BeginFrame(camera, area, 101, 25);
            for (int y = 10; y <= 22; y += 4)
                for (int x = 10; x <= 22; x += 4)
                    audio.Accept(new(101, WorldEventKind.WeaponFired, new((uint)(x + 32 * y)), UnitType: apc,
                        Mount: machineGun, SourcePosition: Point(x, y)));
            audio.FinishFrame([]);
            Check(voices.All(voice => voice.Playing), "The test should fill the combat voice pool with automatic fire.");

            audio.BeginFrame(camera, area, 102, 25);
            audio.Accept(new(102, WorldEventKind.ProjectileImpact, new(2), center, howitzer, ProjectileId: 12));
            audio.FinishFrame([]);
            Check(voices.All(voice => voice.Playing) && voices.Count(voice => voice.Stream.ResourceName == "Blast") == 1,
                "A heavy impact should take a voice from automatic fire when the pool is full.");

            audio.Clear();
            var shell = new ProjectilePose(14, howitzer, 0, Point(15, 16) with { Elevation = 4096 },
                center with { Elevation = 3872 }, new(1, 0)) { LaunchProjection = new(null, 0, 0.4f, 0.3f) };
            audio.BeginFrame(camera, area, 104, 25);
            audio.FinishFrame([shell]);
            var pass = voices.SingleOrDefault(voice => voice.Playing);
            Check(pass?.Stream.ResourceName == "ShellPass", "A visible descending shell should make an audible pass near the camera.");
            pass!.Stop();
            audio.BeginFrame(camera, area, 105, 25);
            audio.FinishFrame([shell]);
            Check(voices.All(voice => !voice.Playing), "A projectile should play its pass once.");
        }
        finally { camera.Free(); audio.Node.Free(); effects.Node.Free(); }

        static WorldPosition Point(int x, int y) => new(x * WorldPosition.UnitsPerCell, y * WorldPosition.UnitsPerCell);
    }

    private void CheckBattleTraces()
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath("res://content/isometric/game.yaml"));
        var catalog = manifest.LoadUnits();
        int howitzer = catalog.Units.ToList().FindIndex(unit => unit.Id == "howitzer");
        int rifleman = catalog.Units.ToList().FindIndex(unit => unit.Id == "rifleman");
        byte grass = catalog.Locomotion!.TerrainIndex("grass");
        byte water = catalog.Locomotion.TerrainIndex("water");
        const int side = 12;
        var cells = Enumerable.Range(0, side * side).ToArray();
        var grid = new NavigationGrid(side, side,
            terrain: cells.Select(i => i % side >= 9 ? water : grass),
            surface: cells.Select(i => new SurfaceSample(256 * (i % side))),
            rises: cells.Select(_ => new SurfaceRise(256, 0)));
        var view = new CombatEffectsView(catalog, EffectCatalog.Load(manifest.Effects));
        AddChild(view.Node);
        var marks = view.Node.GetNode<MultiMeshInstance3D>("BattleTraces/ScorchMarks").Multimesh;
        var dust = view.Node.GetNode<MultiMeshInstance3D>("BattleTraces/SettlingDust").Multimesh;
        try
        {
            long impact = 20;
            var dry = Point(4);
            view.Accept(Hit(howitzer, impact, dry));
            view.Accept(Hit(howitzer, impact + 1, dry with { X = dry.X + 32 }));
            view.Accept(Hit(howitzer, impact, Point(10)));
            view.Accept(Hit(howitzer, impact, Point(6) with { Elevation = 4096 }, airborne: true));
            view.Accept(Hit(rifleman, impact, Point(7)));
            view.Apply([], 0, impact + 19, ground: grid);
            Check(marks.VisibleInstanceCount == 1 && dust.VisibleInstanceCount > 0 && view.ActiveEffects == 0,
                "Only one ground trace should remain after the flash. Nearby hits merge, while water, airborne and rifle hits leave no trace.");
            var mark = marks.Buffer;
            Check(mark[2] < -0.2f && mark[6] > 0.9f && Math.Abs(mark[3] - (dry.X + 32) / 1024f) < 0.015f,
                "The scorch should follow the slope at the latest hit.");

            view.Apply([], 0, impact + 75, ground: grid);
            Check(marks.VisibleInstanceCount == 1 && dust.VisibleInstanceCount == 0, "Dust should settle before the scorch fades.");
            view.Apply([], 0, impact + 193, ground: grid);
            Check(marks.VisibleInstanceCount == 1 && marks.Buffer[15] < mark[15] * 0.5f, "The scorch should fade toward the end of its lifetime.");
            view.Apply([], 0, impact + 230, ground: grid);
            Check(marks.VisibleInstanceCount == 0, "Scorches should expire without leaving permanent map state.");
        }
        finally { view.Node.Free(); }

        WorldPosition Point(int x)
        {
            var ground = new WorldPosition(1024 * x + 512, 4608);
            return ground with { Elevation = grid.SurfaceElevationAt(ground) };
        }

        static WorldEvent Hit(int type, long tick, WorldPosition point, bool airborne = false) =>
            new WorldEvent(tick, WorldEventKind.ProjectileImpact, new(1), point, type) { Impact = new(point, Airborne: airborne) };
    }

    private void CheckInterceptionEffects()
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath("res://content/isometric/game.yaml"));
        var catalog = manifest.LoadUnits();
        int defender = catalog.Units.ToList().FindIndex(unit => unit.Id == "mobile-aa");
        var view = new CombatEffectsView(catalog, EffectCatalog.Load(manifest.Effects));
        AddChild(view.Node);
        var effects = view.Node.GetNode<Node3D>("FiringEffects");
        var debris = effects.GetNode<MultiMeshInstance3D>("ImpactFragments").Multimesh;
        var clouds = effects.GetNode<MultiMeshInstance3D>("BulletImpacts").Multimesh;
        var position = new WorldPosition(4096, 4096, 3072);
        var impact = new WorldEvent(20, WorldEventKind.ProjectileImpact, new(1), position, defender, ProjectileId: 8)
            { Impact = new(position, Airborne: true) };
        var destruction = impact with { Kind = WorldEventKind.ProjectileIntercepted, ProjectileId = 7 };
        try
        {
            view.Accept(impact);
            view.Accept(destruction with { Impact = null });
            view.Apply([], 0, 20);
            Check(debris.VisibleInstanceCount == 0 && clouds.VisibleInstanceCount == 1,
                "An ordinary hit or radar-only report should play the existing impact without debris.");

            view.Clear();
            view.Accept(impact with { UnitType = -1, Entity = default });
            view.Accept(destruction with { UnitType = -1, Entity = default });
            view.Apply([], 0, 28);
            Check(debris.VisibleInstanceCount == 3 && clouds.VisibleInstanceCount >= 4,
                "A visible interception must show falling fragments and smoke even if the launcher is concealed.");
            view.Apply([], 0, 48);
            Check(debris.VisibleInstanceCount == 0 && clouds.VisibleInstanceCount == 0,
                "Airborne debris and smoke should expire.");
        }
        finally { view.Node.Free(); }
    }

    private void CheckShotProfiles(string mod)
    {
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath($"res://content/{mod}/game.yaml"));
        var catalog = manifest.LoadUnits();
        var models = manifest.LoadModels();
        var effects = new CombatEffectsView(catalog, EffectCatalog.Load(manifest.Effects), models);
        var sprites = new SpriteWorldView(catalog, models) { Firing = effects };
        var camera = new Camera3D { RotationDegrees = new(mod == "isometric" ? -45 : -90, 0, 0) };
        AddChild(camera);
        AddChild(effects.Node);
        AddChild(sprites.Node);
        sprites.AlignDepthWithCamera(camera);
        effects.AlignDepthWithCamera(camera);
        var dry = new NavigationGrid(16, 16);
        var ground = new WorldPosition(5120, 6144);
        using var world = new SimulationWorld(catalog.Units, 16384, 16384, navigationGrid: dry);
        var types = catalog.Units.ToList();
        int tank = types.FindIndex(type => type.Id == "tank");
        int howitzer = types.FindIndex(type => type.Id == "howitzer");
        int carrier = types.FindIndex(type => type.Id == "apc-mg");
        var tankId = world.AddInitialUnit(tank, ground, 1);
        var frames = new FrameExchange();
        Check(frames.TryPublish(world), "Could not publish the shot-profile sprite fixture.");
        using var frame = frames.AcquireLatest()!;
        int mg = Enumerable.Range(0, types[carrier].Weapons.Count).Single(index => types[carrier].Weapons[index].Id == "option-mg");
        var flash = Batch("MuzzleFlashes");
        var tracer = Batch("BulletTracers");
        var smoke = Batch("BulletImpacts");
        var present = new List<bool>();
        int interval = types[carrier].Weapons[mg].Weapon.BurstIntervalTicks;
        for (int i = 0; i < 3; i++)
        {
            long tick = 10 + i * interval;
            effects.Clear();
            effects.Accept(Shot(carrier, mg, new EntityId(2), tick));
            Apply(tick, 0, dry);
            Check(flash.VisibleInstanceCount == 1, $"{mod}: the APC must flash on every shot.");
            present.Add(tracer.VisibleInstanceCount == 1);
        }
        Check(present[0] != present[1] && present[1] != present[2], $"{mod}: the APC mount did not use sparse tracers.");

        effects.Clear();
        effects.Accept(Shot(tank, 0, tankId, 20));
        var resting = SpritePositions(20, 0);
        var recoiling = SpritePositions(20, 0.63f);
        var returned = SpritePositions(32, 0);
        Check(resting.Length == 2 && recoiling.Zip(resting).Count(pair =>
                pair.First.DistanceTo(pair.Second) > 0.07f) == 1 &&
            returned.Zip(resting).All(pair => pair.First.IsEqualApprox(pair.Second)),
            $"{mod}: only the tank turret sprite should recoil and return. Rest={string.Join(", ", resting)}, " +
            $"peak={string.Join(", ", recoiling)}, returned={string.Join(", ", returned)}.");

        effects.Clear();
        effects.Accept(Shot(howitzer, 0, new EntityId(3), 40));
        Apply(52, 0, dry);
        int dustAndSmoke = smoke.VisibleInstanceCount;
        if (catalog.Locomotion!.Terrains.Contains("water"))
        {
            byte water = catalog.Locomotion.TerrainIndex("water");
            var wet = new NavigationGrid(16, 16, terrain: Enumerable.Repeat(water, 256));
            Apply(52, 0, wet);
            Check(smoke.VisibleInstanceCount == 2, $"{mod}: ground dust should give way to the two muzzle clouds over water.");
        }
        Check(dustAndSmoke == 5 && flash.VisibleInstanceCount == 0,
            $"{mod}: the howitzer smoke and ground dust must outlast the flash.");
        Apply(70, 0, dry);
        Check(smoke.VisibleInstanceCount == 0, $"{mod}: the howitzer clouds did not expire.");

        WorldEvent Shot(int type, int mount, EntityId entity, long tick)
        {
            var east = new FacingDirection(1, 0);
            return new(tick, WorldEventKind.WeaponFired, entity, ground with { X = 9216 }, type, Mount: mount,
                SourcePosition: ground with { X = 5520, Elevation = 600 })
            { Departure = new(tick, entity, ground, east, east) };
        }

        void Apply(long tick, float alpha, NavigationGrid surface) =>
            effects.Apply([], alpha, tick, cameraBack: camera.Basis.Z, ground: surface);

        MultiMesh Batch(string name) => effects.Node.GetNode<MultiMeshInstance3D>($"FiringEffects/{name}").Multimesh;

        Vector3[] SpritePositions(long tick, float alpha)
        {
            sprites.Apply(frame.Poses, alpha, tick, frame.TickRate, frame.Weapons);
            return sprites.Node.GetChildren().OfType<MultiMeshInstance3D>()
                .SelectMany(node => ReadPositions(node.Multimesh)).ToArray();

            static IEnumerable<Vector3> ReadPositions(MultiMesh mesh)
            {
                var data = mesh.Buffer;
                for (int i = 0; i < mesh.VisibleInstanceCount; i++)
                {
                    int offset = i * 20;
                    yield return new(data[offset + 3], data[offset + 7], data[offset + 11]);
                }
            }
        }
    }

    private void CheckIndirectFireMap(bool isometric = false)
    {
        var root = GD.Load<PackedScene>("res://content/labs/maps/IndirectFire.tscn").Instantiate<OpenRtsMap2D>();
        AddChild(root);
        var manifest = GameManifest.Load(ProjectSettings.GlobalizePath(isometric ? "res://content/isometric/game.yaml" : root.ContentManifest));
        var catalog = manifest.LoadUnits();
        var compiled = MapCompiler.Compile(MapSceneExtractor2D.Extract(root), catalog);
        var map = MapCompiler.Read(new("indirect-fire", compiled.Write()), catalog).Map;
        var players = new Dictionary<string, PlayerDefinition> { ["blue"] = new(1, "Blue"), ["red"] = new(2, "Red") };
        using var world = map.Prepare(players).CreateWorld();
        var effects = EffectCatalog.Load(manifest.Effects);
        var models = manifest.LoadModels();
        var view = new CombatEffectsView(catalog, effects, models);
        AddChild(view.Node);
        var rounds = new ProjectilePose[128];
        var actors = new EntityPose[world.Count];
        var mounts = new WeaponPose[world.WeaponCount];
        var textures = view.Node.GetChildren().OfType<MultiMeshInstance3D>()
            .Select(batch => (batch.Multimesh, Texture: (batch.Multimesh.Mesh.SurfaceGetMaterial(0) as StandardMaterial3D)?.AlbedoTexture))
            .Where(batch => !string.IsNullOrEmpty(batch.Texture?.ResourcePath))
            .ToDictionary(batch => batch.Texture!.ResourcePath, batch => batch.Multimesh);
        var batches = new[] { "howitzer", "salvo-rocket", "cruise-missile", "ballistic-missile" }.ToDictionary(
            id => id, id => effects.Weapons[id].ProjectileModel is { } model
                ? view.Node.GetNode<MultiMeshInstance3D>(model.GetFile().GetBaseName()).Multimesh
                : textures[effects.Weapons[id].ProjectileTexture!]);
        var smoke = view.Node.GetNode<MultiMeshInstance3D>("RocketSmoke").Multimesh;
        var flashes = view.Node.GetNode<MultiMeshInstance3D>("FiringEffects/MuzzleFlashes").Multimesh;
        var kinds = new HashSet<ProjectileTrajectory>();
        var boosted = new HashSet<string>();
        var sustained = new HashSet<string>();
        var hits = new HashSet<string>();
        var loaded = new HashSet<string>();
        var emptied = new HashSet<string>();
        var departures = new HashSet<string>();
        var raised = new Dictionary<string, (Vector3 Position, Vector3 Direction)>();
        var pitched = new HashSet<string>();
        var flightSamples = new Dictionary<long, (int Tick, Vector3 Position, float Weight)>();
        var earlyScudSteps = new HashSet<long>();
        int texturedBatches = 0;
        bool descending = false;
        bool residualTrail = false;
        bool coasted = false;
        bool checkedMuzzle = false;
        for (int tick = 0; tick < 300; tick++)
        {
            if (tick > 0) world.Step();
            foreach (var e in world.Events) view.Accept(e);
            var active = rounds.AsSpan(0, world.ProjectileCount);
            world.CopyPoses(actors); world.CopyWeaponPoses(mounts); world.CopyProjectilePoses(active);
            view.Apply(active, 1, world.Tick, reliefProjection: true, actors: actors, weapons: mounts, ground: world.NavigationGrid);
            foreach (var actor in actors)
            {
                if (actor.WeaponCount == 0) continue;
                var weapon = catalog.Units[actor.UnitType].Weapons[0].Weapon;
                var effect = effects.Weapons[weapon.Id];
                if (effect.MountedRocket is null) continue;
                var channel = mounts[actor.WeaponOffset];
                var batch = batches[weapon.Id];
                if (channel.WindupEndTick == world.Tick + 1)
                {
                    Check(batch.VisibleInstanceCount == 1, weapon.Id + ": ready projectile missing during windup.");
                    raised[weapon.Id] = Instance(batch);
                }
                if (!channel.Reloading && channel.WindupEndTick == 0 && batch.VisibleInstanceCount == 1)
                {
                    Check(MathF.Abs(Instance(batch).Direction.Y) < 0.001f, weapon.Id + ": ready projectile should rest flat.");
                    loaded.Add(weapon.Id);
                }
                if (channel.Reloading && batch.VisibleInstanceCount == 0) emptied.Add(weapon.Id);
            }
            foreach (var shot in active)
            {
                var weapon = catalog.Units[shot.UnitType].Weapons[shot.Mount].Weapon;
                var effect = effects.Weapons[weapon.Id];
                var batch = batches[weapon.Id];
                if (shot.Current.Elevation > 1536) kinds.Add(weapon.Trajectory);
                long age = world.Tick - shot.Departure.Tick;
                var anchor = shot.LaunchProjection!.Value;
                if (weapon.Projectile == ProjectileKind.Missile)
                {
                    var motor = RocketSmokeView.Motor.At(effect, weapon, shot, world.Tick + 1, world.TickRate);
                    if (age == 0 && motor.SmokeSize > 0) boosted.Add(weapon.Id);
                    if (age > 0 && Mathf.IsEqualApprox(motor.Exhaust, (float)effect.RocketMotor!.Sustain.ExhaustLength))
                        sustained.Add(weapon.Id);
                    if (weapon.Id == "ballistic-missile" && Mathf.IsEqualApprox(motor.Exhaust, (float)effect.RocketMotor!.Sustain.ExhaustLength) &&
                        motor.SmokeOpacity > 0.1f && batch.VisibleInstanceCount == 1)
                    {
                        var rocket = Instance(batch);
                        var tail = rocket.Position - rocket.Direction * (float)effect.Size;
                        var buffer = smoke.Buffer;
                        for (int i = 0; i < smoke.VisibleInstanceCount; i++)
                        {
                            int n = i * 16;
                            var puff = new Vector3(buffer[n + 3], buffer[n + 7], buffer[n + 11]);
                            residualTrail |= puff.DistanceTo(tail) < 0.5f && buffer[n] < effect.RocketMotor!.Boost.SmokeSize;
                        }
                    }
                    if (weapon.Id == "ballistic-missile" && anchor.ProfileProgress >= effect.RocketMotor!.CoastAt &&
                        shot.Current.Elevation < shot.Previous.Elevation)
                        coasted = residualTrail && motor == default;
                }
                if (age == 0)
                {
                    var fired = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.WeaponFired &&
                        e.Entity == shot.Departure.Source && e.Mount == shot.Mount);
                    Check(shot.Previous == fired.SourcePosition && shot.Current == fired.SourcePosition &&
                        anchor.Origin == fired.SourcePosition && anchor.CurrentWeight == 1,
                        weapon.Id + ": projectile and firing event must share the simulated muzzle.");
                }
                if (!checkedMuzzle && shot.Departure.Tick == world.Tick && weapon.Id == "howitzer")
                {
                    var shotPosition = Instance(batch).Position;
                    var launch = shot.Departure;
                    float body = SpriteWorldView.Angle(launch.BodyFacing, launch.BodyFacing, 1);
                    float aim = SpriteWorldView.Angle(launch.MountFacing, launch.MountFacing, 1);
                    if (isometric)
                    {
                        const float step = MathF.Tau / 32;
                        body = MathF.Floor(Mathf.PosMod(body, MathF.Tau) / step + 0.5f) * step;
                        aim = MathF.Floor(Mathf.PosMod(aim, MathF.Tau) / step + 0.5f) * step;
                    }
                    var offset = new Vector2(0, isometric ? 0.52f : 0.18f).Rotated(body) +
                        new Vector2(0, isometric ? -2.313f : (0.10f - 0.71f) * 1.65f).Rotated(aim);
                    var expected = new Vector3(launch.Origin.X / 1024f,
                        launch.Origin.Elevation / 1024f + SpriteWorldView.OverlayHeight, launch.Origin.Y / 1024f) +
                        new Vector3(offset.X, isometric ? 1.401f : 0, offset.Y) * (float)models.Models[catalog.Presentations[shot.UnitType].Model!].Scale;
                    var flashBuffer = flashes.Buffer;
                    bool flashAtMuzzle = false;
                    for (int i = 0; i < flashes.VisibleInstanceCount; i++)
                    {
                        int n = i * 16;
                        var right = new Vector3(flashBuffer[n], flashBuffer[n + 4], flashBuffer[n + 8]);
                        flashAtMuzzle |= (Instance(flashes, i).Position - right * 0.13f).DistanceTo(expected) < 0.001f;
                    }
                    Check(shotPosition.DistanceTo(expected) < 0.001f && flashAtMuzzle,
                        "The first projectile sprite and the flash must share the rotated muzzle position.");
                    checkedMuzzle = true;
                }
                if (shot.Departure.Tick == world.Tick && effect.MountedRocket is { } mount)
                {
                    Check(batch.VisibleInstanceCount == 1 && raised.TryGetValue(weapon.Id, out _), weapon.Id + ": launch did not replace the mounted sprite.");
                    var before = raised[weapon.Id]; var after = Instance(batch);
                    Check(before.Position.DistanceTo(after.Position) < 0.001f && before.Direction.Dot(after.Direction) > 0.9999f &&
                        Mathf.IsEqualApprox(after.Direction.Y, MathF.Sin(Mathf.DegToRad((float)mount.LaunchPitch))),
                        weapon.Id + ": the first flying sprite must match the raised rocket.");
                    if (isometric)
                    {
                        var data = batch.Buffer;
                        Check(Mathf.IsEqualApprox(new Vector3(data[2], data[6], data[10]).Length(), 0.75f),
                            weapon.Id + ": the rocket mesh did not match the scaled launcher.");
                    }
                    var tail = after.Position - after.Direction * (float)effect.Size;
                    var motor = RocketSmokeView.Motor.At(effect, weapon, shot, world.Tick + 1, world.TickRate);
                    float smokeAge = 1 / motor.SmokeTicks;
                    var firstPuff = tail + Vector3.Up * (smokeAge * motor.SmokeSize);
                    var smokeBuffer = smoke.Buffer;
                    bool exhaust = false;
                    for (int i = 0; i < smoke.VisibleInstanceCount; i++)
                    {
                        int n = 16 * i;
                        exhaust |= new Vector3(smokeBuffer[n + 3], smokeBuffer[n + 7], smokeBuffer[n + 11]).DistanceTo(firstPuff) < 0.001f &&
                            Mathf.IsEqualApprox(smokeBuffer[n], motor.SmokeSize * (1 + smokeAge * 1.9f));
                    }
                    Check(exhaust, weapon.Id + ": smoke should originate at the rocket tail, with its own scale.");
                    departures.Add(weapon.Id);
                }
                if (batch.VisibleInstanceCount == 1)
                {
                    var actual = Instance(batch);
                    if (flightSamples.TryGetValue(shot.Id, out var before) && before.Tick == tick - 1)
                    {
                        var delta = before.Position.DirectionTo(actual.Position);
                        Check(anchor.PreviousWeight == before.Weight && actual.Direction.Dot(delta) > 0.9999f,
                            weapon.Id + ": flight must remain continuous and the projectile must face the rendered tangent.");
                        if (weapon.Id == "ballistic-missile" && age is >= 1 and <= 6)
                        {
                            Check(delta.Y > 0, $"SCUD dived on flight tick {age}.");
                            if (earlyScudSteps.Add(age) && age == 3)
                            {
                                using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => map.Prepare(players).CreateWorld());
                                var restoredShots = new ProjectilePose[restored.ProjectileCount];
                                restored.CopyProjectilePoses(restoredShots);
                                Check(active.SequenceEqual(restoredShots), "A runtime snapshot must keep the launch anchor and its weight mid-flight.");
                                view.Apply([shot with { Departure = default, LaunchProjection = anchor with { Origin = null } }], 1, world.Tick);
                                Check(Mathf.IsEqualApprox(Instance(batch).Position.Y, actual.Position.Y),
                                    "A SCUD revealed from fog must keep the same altitude as a visible launch.");
                                view.Apply(active, 1, world.Tick, reliefProjection: true, actors: actors, weapons: mounts, ground: world.NavigationGrid);
                            }
                        }
                        if (actual.Direction.Y > 0.1f) pitched.Add(weapon.Id);
                        descending |= actual.Direction.Y < -0.1f;
                    }
                    flightSamples[shot.Id] = (tick, actual.Position, anchor.CurrentWeight);
                }
            }
            foreach (var e in world.Events)
                if (e.Kind == WorldEventKind.ProjectileImpact)
                {
                    var weapon = catalog.Units[e.UnitType].Weapons[e.Mount].Weapon;
                    if (e.TargetEntity != default || weapon.ScatterRadius > 0 && actors.Any(actor =>
                        actor.Presentation.Owner == 2 &&
                        Math.Abs(actor.Current.Elevation - e.Position.Elevation) <= weapon.SplashRadius + 256 &&
                        ObjectGeometry.WithinRadius(catalog.Units[actor.UnitType], actor.Current, e.Position, weapon.SplashRadius)))
                        hits.Add(weapon.Id);
                }
            texturedBatches = Math.Max(texturedBatches, batches.Values.Count(batch => batch.VisibleInstanceCount > 0));
        }
        string[] launchers = ["ballistic-missile", "cruise-missile"];
        Check(boosted.SetEquals(["salvo-rocket", .. launchers]) && sustained.IsSupersetOf(launchers),
            $"Expected boost smoke followed by weaker exhaust. Boosted: {string.Join(", ", boosted)}. " +
            $"Sustained: {string.Join(", ", sustained)}.");
        Check(residualTrail && coasted, "The ballistic missile should show a thin mid-flight trail and finish without exhaust.");
        Check(checkedMuzzle, "The indirect-fire fixture never exercised a muzzle anchor.");
        Check(loaded.SetEquals(launchers) && departures.SetEquals(launchers) && emptied.SetEquals(launchers),
            "Both launchers must render the loaded, launch and empty states.");
        Check(pitched.Contains("howitzer") && pitched.Contains("ballistic-missile") && descending,
            "Elevated flight must exercise both climbing and descending sprite pitch.");
        Check(earlyScudSteps.Count == 6, "The SCUD check must cover every tick of its initial climb.");
        Check(kinds.SetEquals([ProjectileTrajectory.Arc, ProjectileTrajectory.Ballistic, ProjectileTrajectory.Cruise]) &&
            hits.SetEquals(["howitzer", "salvo-rocket", "ballistic-missile", "cruise-missile"]) && texturedBatches == 4,
            $"Indirect Fire did not render and hit across the cliff with all four units. Flew {string.Join(", ", kinds)}, hit {string.Join(", ", hits)}, textured {texturedBatches}.");
        view.Apply([], 1, world.Tick + 120);
        Check(smoke.VisibleInstanceCount == 0, "Rocket smoke should expire after flight.");

        static (Vector3 Position, Vector3 Direction) Instance(MultiMesh batch, int index = 0)
        {
            var data = batch.Buffer;
            int n = index * 16;
            return (new(data[n + 3], data[n + 7], data[n + 11]), -new Vector3(data[n + 2], data[n + 6], data[n + 10]).Normalized());
        }
    }

    private void CheckAircraftOnReliefMaps()
    {
        const int size = WorldPosition.UnitsPerCell;
        (string Scene, WorldPosition Start, WorldPosition Target)[] routes =
        [
            ("RockyPass", new(22 * size + 512, 24 * size + 512), new(22 * size + 512, 8 * size + 512)),
            ("DiagonalRamps", new(14 * size + 512, 23 * size + 512), new(14 * size + 512, 14 * size + 512)),
            ("DiagonalCliffs", new(size / 2, 8 * size + 512), new(8 * size + 512, 8 * size + 512)),
        ];
        var poses = new EntityPose[1];
        foreach (var (scene, start, target) in routes)
        {
            var map = GD.Load<PackedScene>($"res://content/labs/maps/{scene}.tscn").Instantiate<OpenRtsMap2D>();
            AddChild(map);
            var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(map.ContentManifest)).LoadUnits();
            var compiled = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
            var grid = MapCompiler.Read(new(scene, compiled.Write()), catalog).Map.Grid;
            var aircraft = catalog.Units.Single(unit => unit.Id == "tiltrotor");
            var flight = aircraft.Flight!;
            using var world = new SimulationWorld([aircraft], grid.Width * size, grid.Height * size, navigationGrid: grid);
            var departure = start with { Elevation = grid.SurfaceElevationAt(start) + flight.CruiseAltitude };
            var id = world.AddInitialUnit(0, departure, owner: 1);
            var relief = new FlightRelief(grid.SurfaceElevationAt);
            relief.Initialize(grid);
            FlyTo(target);
            FlyTo(departure);
            Check(poses[0].Current == departure, $"{scene}: aircraft did not settle back at its original altitude.");
            map.Free();

            void FlyTo(WorldPosition goal)
            {
                world.Step([new(world.Tick + 1, 0, 1, CommandKind.Move, id, goal)]);
                var expected = goal with { Elevation = grid.SurfaceElevationAt(goal) + flight.CruiseAltitude };
                bool safe = true, overCliff = false;
                int clearance = int.MaxValue;
                for (int tick = 0; tick < 240; tick++)
                {
                    world.CopyPoses(poses);
                    var pose = poses[0];
                    int peak = relief.Peak(pose.Previous, pose.Current, aircraft.Body);
                    int gap = Math.Min(pose.Previous.Elevation, pose.Current.Elevation) - flight.HalfHeight - peak;
                    safe &= gap >= 0 && Math.Abs(pose.Current.Elevation - pose.Previous.Elevation) <= flight.VerticalSpeed;
                    if (grid.IsCliff(grid.CellAt(pose.Current)))
                    {
                        overCliff = true;
                        clearance = Math.Min(clearance, gap);
                    }
                    if (pose.Current == expected) break;
                    world.Step();
                }
                Check(safe && overCliff && poses[0].Current == expected, $"{scene}: relief flight failed approaching {expected}, current {poses[0].Current}.");
                GD.Print($"OPENRTS_CLIFF_FLIGHT:{scene} clearance={clearance}");
            }
        }
    }

    private void CheckAircraftOverMountainDecorations()
    {
        const int size = WorldPosition.UnitsPerCell;
        var root = GD.Load<PackedScene>("res://content/labs/maps/IsometricMountains.tscn").Instantiate<OpenRtsMap2D>();
        AddChild(root);
        try
        {
            var manifest = GameManifest.Load(ProjectSettings.GlobalizePath(root.ContentManifest));
            var catalog = manifest.LoadUnits();
            var source = MapSceneExtractor2D.Extract(root);
            var compiled = MapCompiler.Compile(TerrainDecoration.Apply(source, catalog, root.DecorationSeed), catalog);
            var grid = compiled.Map.Grid;
            int tallest = compiled.Map.Decorations.Where(item => TerrainDecoration.IsMountainPiece(item.Variant))
                .Select(item => item.Variant).Distinct().Max(variant => Mathf.CeilToInt(TerrainDecorationView.MountainMeshHeight(variant) * size));
            Check(grid.MaximumFlightObstacleHeight >= tallest && !grid.HasSurface, "Flat mountain terrain must clear the actual rock mesh.");
            var relief = new FlightRelief(grid.SurfaceElevationAt);
            relief.Initialize(grid);
            foreach (string id in new[] { "tiltrotor", "fighter" })
            {
                var aircraft = catalog.Units.Single(unit => unit.Id == id);
                var flight = aircraft.Flight!;
                var start = new WorldPosition(size / 2, 5 * size + size / 2, flight.CruiseAltitude);
                var destination = new WorldPosition(grid.Width * size - size / 2, start.Y);
                SimulationWorld Create(int workers)
                {
                    var scenario = new SimulationWorld([aircraft], grid.Width * size, grid.Height * size,
                        navigationGrid: grid, navigationWorkers: workers);
                    scenario.AddInitialUnit(0, start, 1);
                    return scenario;
                }
                using var world = Create(1);
                world.Step([new(1, 0, 1, CommandKind.Move, new EntityId(1), destination)]);
                using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(4));
                int minimumClearance = int.MaxValue;
                bool reached = false, respectedClimbRate = true;
                var poses = new EntityPose[1];
                for (int tick = 0; tick < 480; tick++)
                {
                    world.CopyPoses(poses);
                    var pose = poses[0];
                    int peak = relief.Peak(pose.Previous, pose.Current, aircraft.Body);
                    if (peak >= grid.MaximumFlightObstacleHeight)
                        minimumClearance = Math.Min(minimumClearance, Math.Min(pose.Previous.Elevation, pose.Current.Elevation) - flight.HalfHeight - tallest);
                    respectedClimbRate &= Math.Abs(pose.Current.Elevation - pose.Previous.Elevation) <= flight.VerticalSpeed;
                    if (pose.Current.X >= destination.X - size)
                    {
                        reached = true;
                        break;
                    }
                    world.Step();
                    restored.Step();
                }
                Check(reached && respectedClimbRate && minimumClearance is > 0 and < int.MaxValue && world.Report() == restored.Report(),
                    $"{id}: unsafe, incomplete or divergent mountain crossing.");
                GD.Print($"OPENRTS_MOUNTAIN_FLIGHT:{id}, clearance={minimumClearance}, tallest={tallest}");
            }
        }
        finally { root.Free(); }
    }

    private void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); _checks++; }
    private void Reject(Action action, string message)
    {
        try { action(); } catch (ContentException) { _checks++; return; }
        throw new InvalidOperationException(message);
    }

    private void CheckDiagonalRelief()
    {
        var map = GD.Load<PackedScene>("res://content/labs/maps/RockyPass.tscn").Instantiate<OpenRtsMap2D>();
        AddChild(map);
        var layer = map.Terrain!;
        var atlas = (TileSetAtlasSource)layer.TileSet!.GetSource(0);
        var ramp = new Vector2I(2, 0);
        var cell = new Vector2I(28, 21);
        int alternative = atlas.CreateAlternativeTile(ramp);
        try
        {
            var tile = atlas.GetTileData(ramp, alternative);
            tile.SetCustomData("TerrainId", "road");
            tile.SetCustomData("VisualId", "rock-ramp");
            tile.SetCustomData("Elevation", 1024);
            tile.SetCustomData("Rise", new Vector2I(128, -256));
            layer.SetCell(cell, 0, ramp, alternative);
            var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(map.ContentManifest)).LoadUnits();
            var compiled = MapCompiler.Compile(MapSceneExtractor2D.Extract(map), catalog);
            var grid = MapCompiler.Read(new("diagonal relief", compiled.Write()), catalog).Map.Grid;
            int index = grid.Index(new(cell.X, cell.Y));
            Check(grid.SurfaceRiseAt(index) == new OpenWarfareRTS.Core.Navigation.SurfaceRise(128, -256) &&
                grid.SurfaceAt(index).Slope == 287, "The TileMapLayer diagonal relief was lost in compilation.");

            var terrain = new TerrainSurface(grid);
            using var mesh = terrain.Mesh;
            Check(mesh.GetSurfaceCount() == 2 && mesh.SurfaceGetMaterial(1) is BaseMaterial3D
                { CullMode: BaseMaterial3D.CullModeEnum.Disabled }, "Rock faces must be visible from both sides.");
            var camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 8 };
            AddChild(camera);
            var center = new Vector3(28.5f, 0.5f, 21.5f);
            camera.Position = center + new Vector3(0, 4, 6);
            camera.LookAt(center);
            const int size = WorldPosition.UnitsPerCell;
            var point = new WorldPosition(28 * size + 256, 21 * size + 768, 928);
            Check(terrain.Pick(camera, camera.UnprojectPosition(new(28.25f, 928f / size, 21.75f))) == point,
                "Picking the diagonal surface lost exact XY or height.");
            camera.Projection = Camera3D.ProjectionType.Perspective;
            Check(terrain.Pick(camera, camera.UnprojectPosition(new(28.25f, 928f / size, 21.75f))) == point,
                "Perspective picking lost the diagonal ramp position.");
            Check(terrain.Pick(camera, camera.UnprojectPosition(new(40, 0, 21.5f))) is null,
                "A ray outside the terrain returned a ground point.");
        }
        finally
        {
            layer.EraseCell(cell);
            atlas.RemoveAlternativeTile(ramp, alternative);
        }
    }

    private void CheckDiagonalCliffMap()
    {
        var map = GD.Load<PackedScene>("res://content/labs/maps/DiagonalCliffs.tscn").Instantiate<OpenRtsMap2D>();
        AddChild(map);
        var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(map.ContentManifest)).LoadUnits();
        var source = MapSceneExtractor2D.Extract(map);
        var compiled = MapCompiler.Compile(MapSource.Read(new("diagonal cliffs source", source.Write())), catalog);
        var game = MapCompiler.Read(new("diagonal cliffs artifact", compiled.Write()), catalog).Map;
        var grid = game.Grid;
        Check(grid.HasCliffs && grid.HasSplitTerrain && !grid.HasSlopedSurface &&
            Enumerable.Range(0, grid.CellCount).Count(grid.IsCliff) == 16 &&
            MapReliefDiagnostics.Scan(grid).Count() == 0, "Whole cliff cells or the split shore did not round-trip.");

        var terrain = new TerrainSurface(grid);
        using var mesh = terrain.Mesh;
        var camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 20 };
        AddChild(camera);
        camera.Position = new(8, 15, 8);
        camera.RotationDegrees = new(-90, 0, 0);
        const int size = WorldPosition.UnitsPerCell;
        var low = new WorldPosition(5 * size + 512, 5 * size + 512);
        var high = new WorldPosition(7 * size + 512, 5 * size + 512, size);
        var crest = new WorldPosition(6 * size + 512, 5 * size + 512, size);
        Check(Pick(low) == low && Pick(high) == high && Pick(crest) is null,
            "Picking lost an open surface or accepted the blocked cliff cell.");
        var shore = new WorldPosition(size + 256, size + 768);
        var water = new WorldPosition(size + 768, size + 256);
        var infantry = catalog.Units.Single(type => type.Id == "ramp-rifleman");
        var resolver = new OpenWarfareRTS.Core.Navigation.DestinationResolver(grid, infantry.Locomotor);
        Check(grid.TerrainAt(low) == catalog.Locomotion!.TerrainIndex("grass") &&
            grid.TerrainAt(high) == catalog.Locomotion.TerrainIndex("mud") &&
            grid.TerrainAt(crest) == catalog.Locomotion.TerrainIndex("mountains") &&
            grid.SurfaceElevationAt(shore) == grid.SurfaceElevationAt(water) && resolver.CanStop(shore) &&
            !resolver.CanStop(water) && game.UpperVisualAt(1, 1) == "water",
            "The two terrain IDs and visual IDs did not survive the compiler or flat shore clearance.");
        var wall = new Vector3(6.5f, 0.5f, 5.5f);
        camera.Position = wall + new Vector3(-5, 4, -5);
        camera.LookAt(wall);
        Check(terrain.Pick(camera, camera.UnprojectPosition(wall)) is null, "The diagonal rock face accepted a ground order.");

        var players = new Dictionary<string, PlayerDefinition> { ["blue"] = new(1, "Blue") };
        using var world = game.Prepare(players).CreateWorld();
        using var replay = game.Prepare(players).CreateWorld(4);
        var poses = new EntityPose[2];
        world.CopyPoses(poses);
        Check(poses[0].Current.Elevation == 0 && poses[1].Current.Elevation == size, "The two scouts loaded at incorrect elevations.");
        var goal = new WorldPosition(13 * size + 512, poses[0].Current.Y);
        WorldCommand[] orders = [new(1, 0, 1, CommandKind.Move, poses[0].Id, goal),
            new(1, 1, 1, CommandKind.Move, poses[1].Id, high)];
        world.Step(orders);
        replay.Step(orders);
        bool detoured = false, grounded = true;
        for (int t = 0; t < 350 && world.MovingCount != 0; t++)
        {
            world.Step();
            replay.Step();
            world.CopyPoses(poses);
            grounded &= poses[0].Current.Elevation == 0 && poses[1].Current.Elevation == size;
            detoured |= Math.Abs(poses[0].Current.Y - goal.Y) >= 3 * size;
        }
        Check(grounded && detoured && poses[0].Current == goal && poses[1].Current == high &&
            world.Report() == replay.Report(), "The scouts did not stay on their respective levels and replay the cliff detour.");

        WorldPosition? Pick(WorldPosition position) => terrain.Pick(camera,
            camera.UnprojectPosition(new Vector3(position.X, position.Elevation, position.Y) / size));
    }

    private void CheckDiagonalRampsRocketeers()
    {
        var scene = GD.Load<PackedScene>("res://content/labs/maps/DiagonalRamps.tscn").Instantiate<OpenRtsMap2D>();
        AddChild(scene);
        var catalog = GameManifest.Load(ProjectSettings.GlobalizePath(scene.ContentManifest)).LoadUnits();
        var source = MapSceneExtractor2D.Extract(scene);
        var grid = MapCompiler.Compile(source, catalog).Map.Grid;
        Check(!MapReliefDiagnostics.Scan(grid).Any(), "DiagonalRamps has a height gap outside the authored cliffs.");
        var rocketeer = catalog.Units.Single(type => type.Id == "rocketeer");
        var weapon = rocketeer.Weapon!;
        Check(weapon.Trajectory == ProjectileTrajectory.Direct, "The cliff lab must use the actual direct-fire missile.");
        var ridge = source.Objects.Where(obj => obj.Type == "rocketeer" && obj.Owner == "blue").Select(obj => OnGround(obj.Position)).ToArray();
        var valley = source.Objects.Where(obj => obj.Type == "rocketeer" && obj.Owner == "red").Select(obj => OnGround(obj.Position)).ToArray();
        Check(ridge.Length == 3 && valley.Length == 3 && ridge.All(p => p.Elevation == 1024) && valley.All(p => p.Elevation == 0),
            "The two rocketeer groups must be on opposite levels.");

        var positions = new DestinationResolver(grid, rocketeer.Locomotor);
        foreach (var point in ridge.Concat(valley))
            Check(positions.CanStop(point), $"A rocketeer has an invalid starting point: {point}, body {rocketeer.Body}, cell {grid.CellAt(point)}.");
        var attacker = new UnitDefinition("test-rocketeer", rocketeer.MaxHealth, ["idle", "fire"],
            body: rocketeer.Body, weapon: weapon, movable: false, locomotor: rocketeer.Locomotor);
        var target = new UnitDefinition("test-target", rocketeer.MaxHealth,
            body: rocketeer.Body, armor: rocketeer.Armor, movable: false, locomotor: rocketeer.Locomotor);
        foreach (bool uphill in new[] { false, true })
        {
            int blocked = 0, rockHits = 0, targetHits = 0;
            foreach (var high in ridge)
                foreach (var low in valley)
                {
                    var (from, to) = uphill ? (low, high) : (high, low);
                    var result = Fire(from, to);
                    if (!result.Fired) blocked++;
                    else if (result.Impact is { } impact && grid.IsCliff(grid.CellAt(impact.Position))) rockHits++;
                    else if (result.Health < target.MaxHealth) targetHits++;
                    else throw new InvalidOperationException($"A direct missile missed without hitting rock from {from} to {to}.");
                }
            Check(blocked > 0 && targetHits > 0 && blocked + rockHits + targetHits == 9,
                $"Expected both blocked and open shots, got blocked={blocked}, rock={rockHits}, hits={targetHits}.");
            GD.Print($"OPENRTS_CLIFF_FIRE:{(uphill ? "uphill" : "downhill")} blocked={blocked}, rock={rockHits}, target={targetHits}");
        }

        var redirected = Fire(valley[0], ridge[0], moveTarget: true);
        Check(redirected.Fired && redirected.Health == target.MaxHealth && redirected.Impact is { } hit &&
            grid.IsCliff(grid.CellAt(hit.Position)), $"Redirected missile did not strike rock: {redirected}.");

        WorldPosition OnGround(WorldPosition point) => point with { Elevation = grid.SurfaceElevationAt(point) };

        (bool Fired, int Health, WorldEvent? Impact) Fire(WorldPosition from, WorldPosition to, bool moveTarget = false)
        {
            long dx = (long)to.X - from.X, dy = (long)to.Y - from.Y, dz = (long)to.Elevation - from.Elevation;
            Check(dx * dx + dy * dy + dz * dz <= (long)weapon.Range * weapon.Range, "Rocketeer pair is out of weapon range.");
            var victim = moveTarget ? new UnitDefinition(target.Id, target.MaxHealth,
                body: target.Body, armor: target.Armor, locomotor: target.Locomotor) : target;
            using var world = new SimulationWorld([attacker, victim], grid.Width * grid.CellSize, grid.Height * grid.CellSize,
                navigationGrid: grid);
            var first = world.AddInitialUnit(0, from, owner: 1);
            var second = world.AddInitialUnit(1, to, owner: 2);
            world.Step([new(1, 0, 1, CommandKind.AttackTarget, first, TargetEntity: second)]);
            bool fired = false;
            WorldEvent? impact = null;
            for (int tick = 1; tick <= 96; tick++)
            {
                bool launched = false;
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.WeaponFired) launched = true;
                    else if (e.Kind == WorldEventKind.ProjectileImpact) impact = e;
                if (impact.HasValue) break;
                if (moveTarget && !fired && launched)
                {
                    var inland = to with { Y = to.Y - 4 * grid.CellSize };
                    world.Step([new(world.Tick + 1, 0, 2, CommandKind.Move, second, inland)]);
                }
                else world.Step();
                fired |= launched;
            }
            var poses = new EntityPose[2];
            world.CopyPoses(poses);
            return (fired, poses[1].Health, impact);
        }
    }

    private void Run()
    {
        var catalog = GameManifest.Load(ProjectSettings.GlobalizePath("res://content/topdown/game.yaml")).LoadUnits();
        var root = GD.Load<PackedScene>(Sample).Instantiate<OpenRtsMap>();
        AddChild(root);
        var source = MapSceneExtractor.Extract(root);
        var compiled = MapCompiler.Compile(source, catalog);
        Check(source.Objects.Select(o => o.Type).SequenceEqual(new[] { "rifleman", "tank", "engineer" }), "Three catalog types lost or reordered.");
        Check(source.Objects[0].Id == "patrol/rifle" && source.Objects[1].Position == new WorldPosition(14336, 12288), "Subscene ID/transform was not extracted.");
        Check(source.Slots.Single(s => s.Id == "east").Reverse, "Inspector start properties were not loaded.");
        string baseline = compiled.Write();
        var group = root.GetNode<OpenRtsMapGroup>("Patrol");
        group.Name = "RenamedPrefab";
        root.MoveChild(group, 0);
        root.GetNode<Node3D>("Decoration").Scale = new(3, 4, 5);
        Check(MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog).Write() == baseline, "Rename/tree order/decoration changed semantic data.");

        var packed = new PackedScene();
        Check(packed.Pack(root) == Error.Ok, "Pack failed.");
        var reloaded = packed.Instantiate<OpenRtsMap>(); AddChild(reloaded);
        Check(MapCompiler.Compile(MapSceneExtractor.Extract(reloaded), catalog).Write() == baseline, "Pack/reopen changed stable ID/order/positions.");
        RemoveChild(reloaded); reloaded.Free(); packed.Dispose();

        var other = GD.Load<PackedScene>("res://content/labs/maps/AuthoringSquad.tscn").Instantiate<OpenRtsMapGroup>();
        other.InstanceId = "second"; other.Order = 3; other.Position = new(12, 0, 16); root.AddChild(other);
        var instanced = MapSceneExtractor.Extract(root);
        Check(instanced.Objects.Count == 6 && instanced.Objects[0].Id == "second/rifle", "Instance context or explicit group order was lost.");
        other.InstanceId = group.InstanceId;
        Reject(() => MapSceneExtractor.Extract(root), "Duplicate prefab namespace accepted.");
        root.RemoveChild(other); other.Free();

        var unit = group.GetNode<OpenRtsMapObject>("Rifleman");
        var duplicate = (OpenRtsMapObject)unit.Duplicate(); group.AddChild(duplicate);
        Reject(() => MapSceneExtractor.Extract(root), "Native duplicate ID/order accepted.");
        MapAuthoringIdentity.Repair(root, (node, field, value) => node.Set(field, value));
        Check(duplicate.ObjectId != unit.ObjectId && duplicate.Order > 2 && MapSceneExtractor.Extract(root).Objects.Count == 4, "Explicit identity repair failed.");
        group.RemoveChild(duplicate); duplicate.Free();

        unit.Position = new(0.00048828125f, 0, 0.00048828125f);
        Check(MapSceneExtractor.Extract(root).Objects.Single(o => o.Id == "patrol/rifle").Position == new WorldPosition(12289, 12289), "Half-unit rounding rule changed.");
        unit.Position = Vector3.Zero;
        var parent = new Node3D { Name = "Organization" }; group.AddChild(parent);
        unit.Reparent(parent);
        Check(MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog).Write() == baseline, "Reparent within context changed semantic data.");
        unit.Reparent(group); group.RemoveChild(parent); parent.Free();

        unit.Scale = new(2, 1, 1); Reject(() => MapSceneExtractor.Extract(root), "Scale accepted."); unit.Scale = Vector3.One;
        unit.Rotation = new(0, 0.1f, 0); Reject(() => MapSceneExtractor.Extract(root), "Rotation accepted."); unit.Rotation = Vector3.Zero;
        unit.Position = new(0, 0.1f, 0); Reject(() => MapSceneExtractor.Extract(root), "Height accepted."); unit.Position = Vector3.Zero;
        unit.TopLevel = true; Reject(() => MapSceneExtractor.Extract(root), "TopLevel accepted."); unit.TopLevel = false;
        unit.Position = new(float.NaN, 0, 0); Reject(() => MapSceneExtractor.Extract(root), "Nonfinite position accepted."); unit.Position = Vector3.Zero;
        unit.Order = 1; Reject(() => MapSceneExtractor.Extract(root), "Duplicate order accepted."); unit.Order = 0;
        unit.TypeId = "missing"; Reject(() => MapCompiler.Compile(MapSceneExtractor.Extract(root), catalog), "Missing type accepted."); unit.TypeId = "rifleman";
        root.IsSkirmish = false; Reject(() => MapSceneExtractor.Extract(root), "Start on fixture accepted."); root.IsSkirmish = true;
        var nested = new OpenRtsMap(); root.AddChild(nested);
        Reject(() => MapSceneExtractor.Extract(root), "Nested map root accepted."); root.RemoveChild(nested); nested.Free();
        root.Scale = new(2, 1, 1); Reject(() => MapSceneExtractor.Extract(root), "Root transform accepted."); root.Scale = Vector3.One;
        var tank = group.GetNode<OpenRtsMapObject>("Tank");
        var engineer = group.GetNode<OpenRtsMapObject>("Engineer");
        unit.Order = tank.Order = int.MaxValue - 1; engineer.Order = -1;
        MapAuthoringIdentity.Repair(root, (node, field, value) => node.Set(field, value));
        Check(new[] { unit.Order, tank.Order, engineer.Order }.All(o => o >= 0) &&
            new[] { unit.Order, tank.Order, engineer.Order }.Distinct().Count() == 3, "Order repair overflowed its Int32 key space.");
        unit.Order = 0; tank.Order = 1; engineer.Order = 2;

        var fixture = new OpenRtsMap { Name = "Fixture", IsSkirmish = false, Size = new(8, 8) }; AddChild(fixture);
        fixture.AddChild(new OpenRtsMapObject { Name = "Owned", ObjectId = "owned", TypeId = "rifleman", OwnerSlot = "blue", Position = new(2, 0, 2) });
        var owned = MapCompiler.Compile(MapSceneExtractor.Extract(fixture), catalog);
        using (var fixtureWorld = owned.Map.Prepare(new Dictionary<string, PlayerDefinition> { ["blue"] = new(1, "Blue"), ["red"] = new(2, "Red") }).CreateWorld())
            Check(owned.Source.Objects[0].Owner == "blue" && owned.Source.Slots.All(s => !s.Position.HasValue), "Fixture owner/slots were not extracted.");
        RemoveChild(fixture); fixture.Free();

        var players = new Dictionary<string, PlayerDefinition> { ["west"] = new(1, "Blue"), ["east"] = new(2, "Red") };
        var set = StartingSet.Load(new("infantry", File.ReadAllText(ProjectSettings.GlobalizePath("res://content/topdown/start-sets/infantry.yaml"))));
        var loaded = MapCompiler.Read(new("sample.ortmap.json", baseline), catalog);
        using var world = compiled.Map.Prepare(players, set).CreateWorld();
        using var roundtrip = loaded.Map.Prepare(players, set).CreateWorld(4);
        Check(world.Report() == roundtrip.Report() && compiled.Map.Prepare(players, set).UnitCount == 9, "Scene compiled world differs from independent reader.");
        string output = OS.GetCmdlineUserArgs().FirstOrDefault(a => a.StartsWith("--authoring-output=", StringComparison.Ordinal))?[19..]
            ?? ProjectSettings.GlobalizePath("res://artifacts/maps/authoring-check.ortmap.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!); MapCompiler.Save(compiled, output);
        GD.Print("OPENRTS_AUTHORING_WORLD:" + System.Text.Json.JsonSerializer.Serialize(world.Report()));
        RemoveChild(root); root.Free();
    }
}
