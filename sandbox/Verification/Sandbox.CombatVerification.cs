using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private async Task VerifyCombatPresentation()
    {
        var catalog = _catalog!; using var world = new SimulationWorld(catalog.Units, 48 * 1024, 32 * 1024);
        int Type(string id) => catalog.Units.ToList().FindIndex(u => u.Id == id);
        void Spawn(string id, int x, int y, uint owner) => world.AddInitialUnit(Type(id), new(x * 1024, y * 1024), owner);
        Spawn("tank-mixed", 12, 10, 1); Spawn("bunker-cannon", 16, 10, 2);
        Spawn("engineer", 12, 18, 1); Spawn("apc-mg", 14, 18, 1); Spawn("rocketeer", 19, 18, 2);
        Spawn("rifleman", 25, 10, 1); Spawn("bunker-mixed", 29, 10, 2); Spawn("rifleman", 29, 11, 2);
        bool firedMain = false, firedRocket = false, repaired = false, exploded = false;
        var saved = _displayPoses; int savedCount = _displayCount; var selected = _selection.Snapshot();
        var cameraPosition = _camera!.Position; float cameraSize = _camera.Size;
        _camera.Position = new(20, 40, 14); _camera.Size = 21;
        _selectionRing!.Visible = true;
        _combatEffects!.Clear();
        int effectBatches = _combatEffects.Node.GetChildCount();
        try
        {
            // The isometric tank needs to turn its main mount while stationary.
            int moveTick = catalog.Units[Type("tank-mixed")].Weapons[0].FireWhileMoving ? 2 : 12;
            for (int tick = 1; tick <= 40; tick++)
            {
                WorldCommand[] commands = tick switch {
                    1 =>
                    [
                        new(1, 0, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(2)),
                        new(1, 0, 2, CommandKind.AttackTarget, new(5), TargetEntity: new(4)),
                        new(1, 0, 3, CommandKind.UseAbility, new(6), TargetEntity: new(7), Action: "grenade"),
                        new(1, 0, 4, CommandKind.SetAutoCast, new(3), Action: "repair", Enabled: false)
                    ],
                    _ when tick == moveTick => [new(tick, 0, 1, CommandKind.Move, new(1), new(12 * 1024, 13 * 1024))],
                    35 => [new(35, 0, 1, CommandKind.RepairTarget, new(3), TargetEntity: new(4))], _ => [] };
                world.Step(commands);
                foreach (var value in world.Events)
                {
                    _combatEffects.Accept(value);
                    if (value.Kind == WorldEventKind.WeaponFired && value.Entity.Value == 1)
                    { firedMain |= value.Mount == 0; firedRocket |= value.Mount == 1; }
                    repaired |= value.Kind == WorldEventKind.Repaired;
                    exploded |= value.Kind == WorldEventKind.ProjectileImpact && value.Entity.Value == 6;
                }
                var poses = new EntityPose[world.Count]; var weapons = new WeaponPose[world.WeaponCount]; var shots = new ProjectilePose[world.ProjectileCount];
                world.CopyPoses(poses); world.CopyWeaponPoses(weapons); world.CopyProjectilePoses(shots);
                _sprites!.Apply(poses, 0.5f, tick, world.TickRate, weapons); _combatEffects.Apply(shots, 0.5f, tick);
                if (tick == 18 && _manifest.Settings.Presentation.Camera != OpenWarfareRTS.Content.GameCamera.Isometric)
                {
                    var mount = weapons.First(w => w.Entity.Value == 1 && w.Mount == 0);
                    var turret = _sprites.Node.GetChildren().OfType<MultiMeshInstance3D>().Single(n => n.Name == "Sprite_mixed-turret").Multimesh.Buffer;
                    float angle = SpriteWorldView.Angle(mount.PreviousFacing, mount.Facing, 0.5f);
                    if (!Mathf.IsEqualApprox(turret[0], MathF.Cos(angle) * 2) || !Mathf.IsEqualApprox(turret[8], MathF.Sin(angle) * 2))
                        throw new InvalidOperationException("Moving turret did not use its mount's target facing.");
                }
                if (tick == 18 && (_combatEffects.ProjectileCount < 2 || _combatEffects.Node.GetChildCount() != effectBatches ||
                    !_combatEffects.Node.GetChildren().OfType<MultiMeshInstance3D>().Any(batch =>
                        batch.Multimesh.Mesh is PlaneMesh && batch.Multimesh.VisibleInstanceCount > 0)))
                    throw new InvalidOperationException("Projectile sprite batches missing or per-shot nodes created.");
                if (tick == 36)
                {
                    var tracers = _combatEffects.Node.GetNode<MultiMeshInstance3D>("Tracers").Multimesh;
                    var buffer = tracers.Buffer; bool horizontalRepair = false;
                    var repairShot = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.WeaponFired && e.Entity.Value == 3);
                    float expectedLength = (repairShot.Position.X - repairShot.SourcePosition.X) / 1024f;
                    for (int i = 0; i < tracers.VisibleInstanceCount; i++)
                    {
                        int n = i * 16;
                        if (MathF.Abs(buffer[n + 12] - 0.2f) < 0.001f && MathF.Abs(buffer[n + 13] - 1) < 0.001f)
                            horizontalRepair |= MathF.Abs(MathF.Abs(buffer[n + 2]) - expectedLength) < 0.001f && MathF.Abs(buffer[n + 10]) < 0.001f;
                    }
                    if (!horizontalRepair) throw new InvalidOperationException("Repair beam does not follow the source-to-target segment.");
                    _displayPoses = poses; _displayCount = poses.Length; RefreshSelection(); _selection.Change([new(3)], OpenWarfareRTS.Godot.Controls.SelectionChange.Replace);
                    if (!ActivateAction(UnitActionKind.Repair) || _armedAction != UnitActionKind.Repair) throw new InvalidOperationException("Repair action mode unavailable.");
                    _pointer = Screen(poses.Single(p => p.Id.Value == 4)); UpdateRtsCursor();
                    if (_rtsOverlay!.Cursor != OpenWarfareRTS.Godot.Controls.RtsCursor.Repair) throw new InvalidOperationException("Repair cursor missing on a damaged ally.");
                    _armedAction = null;
                }
                if (tick is 18 or 24 or 36 && _capturePath is not null && DisplayServer.GetName() != "headless")
                {
                    _selection.Change([], OpenWarfareRTS.Godot.Controls.SelectionChange.Replace); UpdateSelection(1);
                    if (_label is not null) _label.Text = $"OpenWarfare RTS · оружие · тик {tick}\nПулемёт + ракета на ходу · граната · ремонт союзника";
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    using var screenshot = GetViewport().GetTexture().GetImage();
                    string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_capturePath))!, $"combat-{tick}.png");
                    if (screenshot.SavePng(path) != Error.Ok) throw new IOException("Combat capture failed.");
                }
            }
            if (!firedMain || !firedRocket || !repaired || !exploded) throw new InvalidOperationException($"Combat presentation scenario incomplete: {firedMain}/{firedRocket}/{repaired}/{exploded}.");
            foreach (string id in new[] { "heavy-gunner", "flamethrower" })
            {
                int gunner = Type(id);
                if (gunner >= 0) await VerifyGunnerSprites(gunner, id);
            }
            if (Type("rigger") >= 0) VerifyRiggerSprites();
            int trooper = Type("turret-operator");
            if (trooper >= 0) await VerifyTurretSprites(trooper);
            GD.Print("OPENRTS_COMBAT_PRESENTATION:PASS independent weapons, batched projectile sprites, impacts and repair action/cursor");
        }
        finally
        {
            _combatEffects.Clear(); _combatEffects.Apply([], 1, 40);
            _camera.Position = cameraPosition; _camera.Size = cameraSize;
            _displayPoses = saved; _displayCount = savedCount; RefreshSelection(); _selection.Change(selected, OpenWarfareRTS.Godot.Controls.SelectionChange.Replace); _armedAction = null;
        }
    }

    private async Task VerifyTurretSprites(int type)
    {
        const int cell = WorldPosition.UnitsPerCell;
        using var world = new SimulationWorld(_catalog!.Units, 32 * cell, 32 * cell, players: [new(1, "Test", 240)]);
        var left = world.AddInitialUnit(type, new(15 * cell, 17 * cell), 1);
        var right = world.AddInitialUnit(type, new(17 * cell, 15 * cell), 1);
        world.Step([new WorldCommand(1, 0, 1, CommandKind.StartUpgrade, right, TargetEntity: right, Action: "plasma")]);
        while (world.Tick < 65) world.Step();
        var poses = new EntityPose[2];
        var weapons = new WeaponPose[4];
        _combatEffects!.Clear();
        var layers = _sprites!.Node.GetChildren().OfType<MultiMeshInstance3D>()
            .Where(n => n.Multimesh.Mesh is PlaneMesh { Material: ShaderMaterial }).ToArray();
        var trails = _combatEffects.Node.GetNode<MultiMeshInstance3D>("FiringEffects/PlasmaTrails").Multimesh;
        var bursts = _combatEffects.Node.GetNode<MultiMeshInstance3D>("FiringEffects/PlasmaImpacts").Multimesh;
        bool sawGesture = false, sawBothShots = false;
        int impactTick = -1;
        world.CopyPoses(poses);
        VerifyExosuitPortraits(poses[0], poses[1]);
        var projectiles = _combatEffects.Node.GetChildren().OfType<MultiMeshInstance3D>()
            .Select(node => node.Multimesh)
            .Where(mesh => mesh.Mesh is PlaneMesh && mesh.Mesh.SurfaceGetMaterial(0) is StandardMaterial3D { AlbedoTexture: not null })
            .ToArray();
        for (int tick = 66; tick <= 130; tick++)
        {
            world.Step(tick == 66
                ? [new WorldCommand(66, 0, 2, CommandKind.ForceFire, left, new(15 * cell, 22 * cell)),
                   new WorldCommand(66, 0, 3, CommandKind.ForceFire, right, new(17 * cell, 20 * cell))]
                : []);
            world.CopyPoses(poses);
            world.CopyWeaponPoses(weapons);
            _sprites.Apply(poses, 0, tick, world.TickRate, weapons);
            foreach (var e in world.Events)
            {
                _combatEffects.Accept(e);
                if (e.Kind == WorldEventKind.ProjectileImpact && e.Entity == right) impactTick = tick;
            }
            var shots = new ProjectilePose[world.ProjectileCount];
            world.CopyProjectilePoses(shots);
            _combatEffects.Apply(shots, 0.5f, tick, actors: poses, weapons: weapons, cameraBack: _camera!.Basis.Z);
            if (tick == impactTick && (trails.VisibleInstanceCount != 0 || bursts.VisibleInstanceCount != 1))
                throw new InvalidOperationException("The plasma trail must give way to a single pulse on impact.");
            if (impactTick >= 0 && tick == impactTick + 3 && _capturePath is not null && DisplayServer.GetName() != "headless")
            {
                _camera.Position = new Vector3(16, 0, 20) + _camera.Basis.Z * 32;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var picture = GetViewport().GetTexture().GetImage();
                var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_capturePath))!, "turret-impacts.png");
                if (picture.SavePng(file) != Error.Ok) throw new IOException("Impact capture failed.");
            }
            if (!sawBothShots && shots.Length == 2)
            {
                if (trails.VisibleInstanceCount != 1) throw new InvalidOperationException("Only plasma should leave a light trail.");
                var visible = projectiles.Where(m => m.VisibleInstanceCount == 1)
                    .Select(m => (StandardMaterial3D)m.Mesh.SurfaceGetMaterial(0)).ToArray();
                if (!visible.Any(m => m.AlbedoTexture.ResourcePath.EndsWith("/cannon-shell.png", StringComparison.Ordinal)) ||
                    !visible.Any(m => m.AlbedoTexture is GradientTexture2D { Fill: GradientTexture2D.FillEnum.Radial } &&
                        m.BillboardMode == BaseMaterial3D.BillboardModeEnum.Enabled))
                    throw new InvalidOperationException("Expected a standard shell and a separate camera-facing plasma orb.");
                if (shots.All(s => tick >= s.Departure.Tick + 3))
                {
                    sawBothShots = true;
                    if (_capturePath is not null && DisplayServer.GetName() != "headless")
                    {
                        _camera.Size = 5;
                        _camera.Position = new Vector3(16, 0, 17) + _camera.Basis.Z * 32;
                        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                        using var picture = GetViewport().GetTexture().GetImage();
                        var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_capturePath))!, "turret-shots.png");
                        if (picture.SavePng(file) != Error.Ok) throw new IOException("Turret shot capture failed.");
                    }
                }
            }
            if (sawGesture || !weapons.Any(w => w.Entity == left && w.WindupEndTick > tick) ||
                !weapons.Any(w => w.Entity == right && w.WindupEndTick > tick)) continue;
            if (weapons.Max(w => w.WindupEndTick) - tick > 3) continue;
            sawGesture = true;
            foreach (string part in new[] { "lance-body", "bastion-body", "lance-turret", "bastion-turret" })
            {
                var layer = layers.Single(n => n.Multimesh.VisibleInstanceCount == 1 &&
                    ((ShaderMaterial)((PlaneMesh)n.Multimesh.Mesh).Material).GetShaderParameter("sprite_texture")
                    .AsGodotObject() is Texture2D t && t.ResourcePath.EndsWith($"/{part}.png", StringComparison.Ordinal));
                if (!part.EndsWith("-body", StringComparison.Ordinal)) continue;
                var mat = (ShaderMaterial)((PlaneMesh)layer.Multimesh.Mesh).Material;
                var uv = mat.GetShaderParameter("uv_rect").AsVector4();
                int cellIndex = Mathf.RoundToInt(uv.Y * 12) * 16 + Mathf.RoundToInt(uv.X * 16);
                if (cellIndex % 24 < 10) throw new InvalidOperationException($"Missing console gesture for {part} at {tick}: {cellIndex}, {uv}.");
            }
            if (_capturePath is null || DisplayServer.GetName() == "headless") continue;
            _selectionRing!.Visible = false;
            if (_label is not null) _label.Text = "Экзобойцы · турели";
            _camera!.Size = 3;
            _camera.Position = new Vector3(16, 0, 16) + _camera.Basis.Z * 32;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var screenshot = GetViewport().GetTexture().GetImage();
            string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_capturePath))!, "turrets.png");
            if (screenshot.SavePng(path) != Error.Ok) throw new IOException("Turret capture failed.");
        }
        if (!sawGesture) throw new InvalidOperationException("The operators did not prepare together.");
        if (!sawBothShots) throw new InvalidOperationException("Both turret projectiles must be visible in flight.");
        if (impactTick < 0 || bursts.VisibleInstanceCount != 0 || trails.VisibleInstanceCount != 0)
            throw new InvalidOperationException("Missing or lingering plasma impact.");
        GD.Print("OPENRTS_TURRETS:PASS operator layers, portraits, shell, plasma trail and impact");
    }

    private void VerifyExosuitPortraits(EntityPose normal, EntityPose upgraded)
    {
        int gunner = _catalog!.Units.ToList().FindIndex(u => u.Id == "heavy-gunner");
        var icons = new[] { UnitIcon(gunner), UnitPortrait(normal), UnitPortrait(upgraded) };
        if (icons.Distinct().Count() != 3 || icons[1] != UnitIcon(normal.UnitType))
            throw new InvalidOperationException("Production, base and upgraded portraits are inconsistent.");
        foreach (var icon in icons)
        {
            using var image = icon?.GetImage();
            if (image is null || image.IsEmpty() || image.GetUsedRect().Size.Y < image.GetHeight() / 2)
                throw new InvalidOperationException("Missing or empty exosuit portrait.");
        }
    }

    private void VerifyRiggerSprites()
    {
        var frames = _sprites!.Node.GetChildren().OfType<MultiMeshInstance3D>()
            .Where(n => n.Multimesh.Mesh is PlaneMesh { Material: ShaderMaterial m } &&
                m.GetShaderParameter("sprite_texture").AsGodotObject() is Texture2D texture &&
                texture.ResourcePath.EndsWith("/rigger.png", StringComparison.Ordinal)).ToArray();
        RiggerVerification.Check(_catalog!, "rigger", "site-power", _sprites.Node, (poses, channels, tick, rate) =>
        {
            _sprites.Apply(poses, 0, tick, rate, channels);
            var active = frames.Single(n => n.Multimesh.VisibleInstanceCount == 1);
            var material = (ShaderMaterial)((PlaneMesh)active.Multimesh.Mesh).Material;
            var uv = material.GetShaderParameter("uv_rect").AsVector4();
            int tile = Mathf.RoundToInt(uv.Y * 24) * 25 + Mathf.RoundToInt(uv.X * 25);
            return tile switch { < 184 => "Idle/Move", < 328 => "Build", < 464 => "Weld", _ => "Scan" };
        });
    }

    private async Task VerifyGunnerSprites(int gunner, string id)
    {
        const int cell = WorldPosition.UnitsPerCell;
        using var world = new SimulationWorld(_catalog!.Units, 32 * cell, 32 * cell);
        bool flame = id == "flamethrower";
        var source = world.AddInitialUnit(gunner, new(16 * cell, 16 * cell), 1);
        _combatEffects!.Clear();
        var poses = new EntityPose[1];
        var weapons = new WeaponPose[1];
        int count = 0;
        var frames = _sprites!.Node.GetChildren().OfType<MultiMeshInstance3D>()
            .Where(n => n.Multimesh.Mesh is PlaneMesh { Material: ShaderMaterial m } &&
                m.GetShaderParameter("sprite_texture").AsGodotObject() is Texture2D texture &&
                texture.ResourcePath.EndsWith($"/{id}.png", StringComparison.Ordinal)).ToArray();
        for (int tick = 1; tick <= 80; tick++)
        {
            world.Step(tick == 1
                ? [new WorldCommand(1, 0, 1, CommandKind.ForceFire, source, new(16 * cell, (flame ? 19 : 20) * cell))]
                : []);
            world.CopyPoses(poses);
            world.CopyWeaponPoses(weapons);
            foreach (var e in world.Events)
            {
                _combatEffects.Accept(e);
                if (e.Kind == WorldEventKind.WeaponFired) count++;
            }
            _sprites.Apply(poses, 0, tick, world.TickRate, weapons);
            _combatEffects.Apply([], 0, tick);
            var active = frames.Single(n => n.Multimesh.VisibleInstanceCount == 1);
            var material = (ShaderMaterial)((PlaneMesh)active.Multimesh.Mesh).Material;
            var uv = material.GetShaderParameter("uv_rect").AsVector4();
            int sample = (Mathf.RoundToInt(uv.Y * 20) * 20 + Mathf.RoundToInt(uv.X * 20)) % 50;
            var channel = weapons[0];
            bool shooting = channel.Animation.DurationTicks > 0 && channel.Animation.IsActive(tick);
            if (channel.WindupEndTick > tick ? sample is < 10 or > 13 :
                shooting ? sample is < 14 or > 39 : sample != 0)
                throw new InvalidOperationException($"Unexpected gunner sprite {sample} at tick {tick}.");
            if (tick == 23 && flame && _combatEffects.Node.GetNode<MultiMeshInstance3D>("FiringEffects/FlameStream").Multimesh.VisibleInstanceCount <= 0)
                throw new InvalidOperationException("Missing isometric flame effect.");
            if (tick == 23 && _capturePath is not null && DisplayServer.GetName() != "headless")
            {
                _selectionRing!.Visible = false;
                if (_label is not null) _label.Text = flame ? "Огнемётчик · изометрия" : "Пулемётчик · изометрия";
                _camera!.Size = flame ? 3.8f : 3;
                _camera.Position = new Vector3(16, 0, flame ? 17 : 16) + _camera.Basis.Z * 32;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var screenshot = GetViewport().GetTexture().GetImage();
                string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_capturePath))!, flame ? "flamethrower.png" : "gunner.png");
                if (screenshot.SavePng(path) != Error.Ok) throw new IOException("Gunner capture failed.");
            }
        }
        if (count != 26) throw new InvalidOperationException($"Expected one {id} burst, got {count} shots.");
        if (flame && _combatEffects.Node.GetNode<MultiMeshInstance3D>("FiringEffects/FlameStream").Multimesh.VisibleInstanceCount != 0)
            throw new InvalidOperationException("Flame effect persisted beyond recovery.");
        GD.Print($"OPENRTS_GUNNER:PASS {id} isometric windup, burst and return to idle");
    }
}
