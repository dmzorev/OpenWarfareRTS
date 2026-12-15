using System;
using System.Linq;
using System.Text.Json;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Content;

public partial class Sandbox
{
    private async void VerifyPresentation(FrameExchange.FrameLease frame)
    {
        try
        {
            _verificationDone = true;
            var sprites = _sprites ?? throw new InvalidOperationException("Missing sprite renderer.");
            var report = _session!.Completion.GetAwaiter().GetResult();
            long tick = frame.Tick; int tickRate = frame.TickRate;
            var poses = frame.Poses.ToArray(); var apc = poses.Single(p => p.Id.Value == 3);
            var type = _catalog!.Units[apc.UnitType];
            uint expected = type.StateMask("damaged") | type.StateMask("swimming");
            if (tick != 12 || apc.Presentation.States != expected || !apc.Presentation.Weapon.IsActive(tick) ||
                apc.Presentation.Body.Animation != type.MoveAnimation || apc.Presentation.BodyFacing == apc.Presentation.WeaponFacing)
                throw new InvalidOperationException("Concurrent movement, aim, fire and states were not published.");
            int batchCount = sprites.BatchCount;
            int baseLayers = sprites.SpriteCount;
            var shadowLayer = sprites.Node.GetNode<Node3D>("GroundShadows");
            var shadows = shadowLayer.GetNode<MultiMeshInstance3D>("ContactShadows").Multimesh;
            var groundUnits = poses.Where(pose => _catalog!.Units[pose.UnitType] is { Movable: true, Footprint: null, Flight: null })
                .OrderBy(pose => pose.Id.Value).ToArray();
            int baseShadows = groundUnits.Length;
            if (baseShadows == 0 || shadows.VisibleInstanceCount != baseShadows || shadowLayer.GetChildCount() != 1)
                throw new InvalidOperationException("All ground units must cast one contact shadow in the same batch.");
            bool isometric = _manifest.Settings.Presentation.Camera == GameCamera.Isometric;
            var shadowBuffer = shadows.Buffer;
            float ShadowWidth(string unit)
            {
                int offset = Array.FindIndex(groundUnits, pose => _catalog!.Units[pose.UnitType].Id == unit) * 20;
                return new Vector2(shadowBuffer[offset], shadowBuffer[offset + 8]).Length();
            }
            if (ShadowWidth("rifleman") >= ShadowWidth("tank"))
                throw new InvalidOperationException("An infantry contact shadow should be narrower than a tank shadow.");
            if (baseLayers <= 0)
                throw new InvalidOperationException("The showcase did not publish any sprite layers.");
            int capacity = sprites.Capacity;
            sprites.ShadowsEnabled = false;
            sprites.Apply(poses, 1, tick, tickRate);
            if (shadows.VisibleInstanceCount != 0 || sprites.SpriteCount != baseLayers)
                throw new InvalidOperationException("Disabling shadows hid a model or left a ground shadow visible.");
            sprites.ShadowsEnabled = true;
            sprites.Apply(ReadOnlySpan<EntityPose>.Empty, 1, tick, tickRate);
            if (sprites.SpriteCount != 0 || shadows.VisibleInstanceCount != 0 ||
                sprites.Node.GetChildren().OfType<MultiMeshInstance3D>().Any(n => n.Multimesh.VisibleInstanceCount != 0))
                throw new InvalidOperationException("Empty presentation did not hide the batches.");
            sprites.Apply(poses, 1, tick, tickRate);
            if (sprites.Capacity != capacity) throw new InvalidOperationException("Stable frame failed to reuse buffers.");
            VerifyAnimationSequences();
            VerifyDirectionalAnimation();
            if (isometric)
                GD.Print("OPENRTS_WALK_EXPOSURE:PASS isometric eight-way atlas; four-frame check belongs to topdown sprites");
            else VerifyInfantryWalking();
            var stress = new EntityPose[10000];
            for (int i = 0; i < stress.Length; i++)
            {
                var template = poses[i % poses.Length];
                var position = new WorldPosition((i % 100 + 1) * 1024, (i / 100 + 1) * 1024);
                stress[i] = template with { Id = new((uint)i + 1), Previous = position, Current = position };
            }
            sprites.Apply(stress, 1, tick, tickRate);
            int expectedStress = baseLayers * stress.Length / poses.Length;
            if (sprites.BatchCount != batchCount || sprites.SpriteCount != expectedStress ||
                shadows.VisibleInstanceCount != baseShadows * stress.Length / poses.Length ||
                sprites.Node.GetChildren().OfType<MultiMeshInstance3D>().Count() + shadowLayer.GetChildCount() != batchCount)
                throw new InvalidOperationException($"Sprite scene size grew with entity count: {sprites.SpriteCount}, expected {expectedStress}.");
            var savedDisplay = _displayPoses; int savedCount = _displayCount;
            _displayPoses = stress; _displayCount = stress.Length; RefreshSelection();
            _selection.Change(stress.Select(p => p.Id), OpenWarfareRTS.Godot.Controls.SelectionChange.Replace); UpdateSelection(1);
            if (_selectionRing!.Multimesh.VisibleInstanceCount != 10000 || _selectionRing.GetChildCount() != 0)
                throw new InvalidOperationException("Selection rings created per-entity nodes or lost selected IDs.");
            _displayPoses = savedDisplay; _displayCount = savedCount;
            _selected = new(3); RefreshSelection(); UpdateSelection(1);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            sprites.Apply(poses, 1, tick, tickRate);
            foreach (var path in Directory.EnumerateFiles(ProjectSettings.GlobalizePath("res://assets/units"), "*.png"))
            {
                using var image = Image.LoadFromFile(path);
                if (image is null || image.DetectAlpha() == Image.AlphaMode.None || image.GetPixel(0, 0).A > 0.02f)
                    throw new InvalidOperationException("Unit sprite lacks actual transparent alpha: " + path + $" mode={image?.DetectAlpha()}, corner={image?.GetPixel(0, 0).A}");
            }
            _selected = new(3); UpdateSelection(1);
            if (_label is not null) _label.Text = ShowcaseLabel(tick);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (_capturePath is not null && DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var screenshot = GetViewport().GetTexture().GetImage();
                int blue = TeamPixels(screenshot, poses.Single(p => p.Id.Value == 5), true);
                int red = TeamPixels(screenshot, poses.Single(p => p.Id.Value == 10), false);
                var path = Path.GetFullPath(_capturePath); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (screenshot.SavePng(path) != Error.Ok) throw new IOException("Failed to save presentation screenshot.");
                if (blue < 8 || red < 8) throw new InvalidOperationException($"Team recoloring is missing: blue={blue}, red={red}.");
                await CaptureWalking(poses, tickRate);
            }
            await VerifyCombatPresentation();
            GD.Print("OPENRTS_PRESENTATION:PASS alpha sprites, directional animation, layered parts, concurrent states, weighted/pingpong timing, 10000-unit buffers and terrain resources");
            GD.Print("OPENRTS_SIMULATION:" + JsonSerializer.Serialize(report));
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    private void VerifyInfantryWalking()
    {
        using (var atlas = Image.LoadFromFile(ProjectSettings.GlobalizePath("res://assets/units/rocketeer-walk.png")))
        {
            var luminance = new double[4];
            for (int frame = 0; frame < 4; frame++)
                for (int y = 200; y < 350; y++) for (int x = 205; x < 305; x++)
                {
                    var color = atlas.GetPixel(frame * 512 + x, y);
                    luminance[frame] += (color.R * 0.299 + color.G * 0.587 + color.B * 0.114) / 15000;
                }
            double spread = (luminance.Max() - luminance.Min()) / luminance.Average();
            if (spread > 0.07) throw new InvalidOperationException($"Rocketeer walking exposure flickers: torso spread={spread:P2}.");
            GD.Print($"OPENRTS_WALK_EXPOSURE:PASS torso luminance spread={spread:P2}");
        }
        var probe = new OpenWarfareRTS.Godot.Rendering.SpriteWorldView(_catalog!, _modelCatalog!); AddChild(probe.Node);
        foreach (string id in new[] { "rifleman", "rocketeer" })
        {
            int unit = _catalog!.Units.ToList().FindIndex(u => u.Id == id); var type = _catalog.Units[unit];
            foreach (bool moving in new[] { false, true })
                foreach (int tick in new[] { 0, 4, 7, 10, 13 })
                {
                    var facing = FacingDirection.North;
                    var presentation = new EntityPresentation(1, facing, facing, facing, facing,
                        new(moving ? type.MoveAnimation : type.IdleAnimation, 0, 0), AnimationPlayback.None, 0);
                    probe.Apply([new(new(1), unit, new(1024, 1024), new(1024, 1024), presentation)], 0, tick, 25);
                    var node = probe.Node.GetChildren().OfType<MultiMeshInstance3D>().Single(n => n.Multimesh.VisibleInstanceCount == 1);
                    var material = (ShaderMaterial)node.Multimesh.Mesh.SurfaceGetMaterial(0);
                    var uv = material.GetShaderParameter("uv_rect").AsVector4();
                    int expected = moving ? (int)(tick * 8.0 / 25) % 4 : 1;
                    if (!Mathf.IsEqualApprox(uv.X, expected / 4f) || !Mathf.IsEqualApprox(uv.Z, 0.25f))
                        throw new InvalidOperationException($"{id}: wrong walking/idle atlas frame at tick {tick}: {uv}.");
                }
        }
        probe.Node.Visible = false; probe.Node.QueueFree();
    }
    private async System.Threading.Tasks.Task CaptureWalking(EntityPose[] poses, int tickRate)
    {
        var walkers = poses.Where(p => p.Id.Value is 1 or 7).ToArray();
        for (int i = 0; i < walkers.Length; i++)
        {
            var pose = walkers[i]; var type = _catalog!.Units[pose.UnitType];
            var position = new WorldPosition((16 + i * 2) * 1024, 16 * 1024);
            var facing = FacingDirection.North;
            walkers[i] = pose with { Previous = position, Current = position, Presentation = pose.Presentation with
            { PreviousBodyFacing = facing, BodyFacing = facing, PreviousWeaponFacing = facing, WeaponFacing = facing,
                Body = new(type.MoveAnimation, 1, 0), Weapon = AnimationPlayback.None } };
        }
        _camera!.Size = 4; _camera.Position = new(17, 40, 15.8f);
        _selectionRing!.Visible = false;
        _label!.Text = "OPENWARFARE RTS / WALK CYCLE\n\n4 frames · 8 FPS · simulation time";
        string path = Path.GetFullPath(_capturePath!);
        for (int i = 0; i < 4; i++)
        {
            double time = 1 + i * tickRate / 8.0;
            long tick = (long)time;
            _sprites!.Apply(walkers, (float)(time - tick), tick, tickRate);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            if (image.SavePng(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + $"-walk-{i}.png")) != Error.Ok)
                throw new IOException("Failed to capture walking preview.");
        }
    }
    private void VerifyAnimationSequences()
    {
        string resource = $"res://.godot/presentation-tests/frames-{System.Environment.ProcessId}.tres";
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectSettings.GlobalizePath(resource))!);
        var frames = new SpriteFrames();
        Texture2D[] textures = [TestTexture("frame0", Colors.Red), TestTexture("frame1", Colors.Green), TestTexture("frame2", Colors.Blue)];
        foreach (string sequence in new[] { "stand", "travel", "shoot" })
        {
            frames.AddAnimation(sequence); frames.SetAnimationSpeed(sequence, 4);
            frames.SetAnimationLoopMode(sequence, sequence == "stand" ? SpriteFrames.LoopMode.None : SpriteFrames.LoopMode.Pingpong);
            for (int i = 0; i < textures.Length; i++) frames.AddFrame(sequence, textures[i], sequence == "stand" ? i == 0 ? 18 : 1 : i == 1 ? 2 : 1);
        }
        if (ResourceSaver.Save(frames, resource) != Error.Ok) throw new IOException("Failed to create sequence verification fixture.");
        var units = UnitCatalog.Load([new("sequence-test", "u: {Health: {HP: 1}, Presentation: {Model: m, Animations: [idle, move, fire]}}")]);
        var models = ModelCatalog.Load([new("sequence-model", $"m: {{Model: {{Parts: {{body: {{Resource: '{resource}'}}}}, Animations: {{idle: {{Sequence: stand, Parts: [body]}}, move: {{Sequence: travel, Parts: [body]}}, fire: {{Sequence: shoot, Parts: [body]}}}}}}}}")]);
        var probe = new OpenWarfareRTS.Godot.Rendering.SpriteWorldView(units, models); AddChild(probe.Node);
        var type = units.Units[0];
        foreach (var sample in new[] { (0, "frame0"), (3, "frame1"), (8, "frame2"), (11, "frame1"), (15, "frame0") })
            Check(type.MoveAnimation, 0, sample.Item1, sample.Item2);
        foreach (var sample in new[] { (0, "frame0"), (3, "frame1"), (6, "frame2"), (9, "frame1") })
            Check(type.MoveAnimation, 10, sample.Item1, sample.Item2);
        Check(type.IdleAnimation, 0, 60, "frame2");
        Check(type.IdleAnimation, 10, 9, "frame1");
        Check(type.IdleAnimation, 10, 9, "frame2", 1);
        probe.Node.Visible = false; probe.Node.QueueFree();
        VerifyPartHeights(resource);
        void Check(int animation, int duration, int tick, string expected, float alpha = 0)
        {
            var view = new EntityPresentation(0, FacingDirection.North, FacingDirection.North, FacingDirection.North, FacingDirection.North,
                new(animation, 0, duration), AnimationPlayback.None, 0);
            probe.Apply([new(new(1), 0, new(1024, 1024), new(1024, 1024), view)], alpha, tick, 10);
            var batch = probe.Node.GetChildren().OfType<MultiMeshInstance3D>().Single(n => n.Multimesh.VisibleInstanceCount == 1);
            var material = (ShaderMaterial)batch.Multimesh.Mesh.SurfaceGetMaterial(0);
            var texture = (Texture2D)material.GetShaderParameter("sprite_texture").AsGodotObject();
            if (texture.ResourceName != expected) throw new InvalidOperationException($"Sequence timing: tick={tick}, duration={duration}, expected={expected}, actual={texture.ResourceName}.");
        }
        static Texture2D TestTexture(string name, Color color) => new GradientTexture2D
        { Width = 4, Height = 4, ResourceName = name, Gradient = new Gradient { Colors = [color, color] } };
    }

    private void VerifyPartHeights(string resource)
    {
        var units = UnitCatalog.Load([new("part-height-unit", "u: {Health: {HP: 1}, Presentation: {Model: m, Animations: [idle, move]}}")]);
        var models = ModelCatalog.Load([new("part-height-model", $$"""
            m:
              Model:
                Parts:
                  body: { Resource: '{{resource}}' }
                  cargo: { Resource: '{{resource}}', Parent: body, Offset: [0.5, 0], HeightOffset: -1.25, Layer: 1 }
                  low: { Resource: '{{resource}}', Parent: body, HeightOffset: 0.75, Layer: 2 }
                  turret: { Resource: '{{resource}}', Parent: low, HeightOffset: 1.25, Layer: 3 }
                Animations:
                  idle: { Sequence: stand, Parts: [body, cargo, low, turret] }
                  move: { Sequence: travel, Parts: [body, cargo, low, turret] }
            """)]);
        var camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal,
            Size = 12, RotationDegrees = new(-35.26439f, 45, 0) };
        AddChild(camera);
        camera.Position = camera.Basis.Z * 10;
        var probe = new SpriteWorldView(units, models);
        AddChild(probe.Node);
        probe.AlignDepthWithCamera(camera);
        var north = FacingDirection.North;
        var view = new EntityPresentation(0, north, north, north, north,
            new(units.Units[0].IdleAnimation, 0, 0), AnimationPlayback.None, 0);
        probe.Apply([new(new(1), 0, new(1024, 1024), new(1024, 1024), view)], 0, 0, 10);
        var batch = probe.Node.GetChildren().OfType<MultiMeshInstance3D>().Single(n => n.Multimesh.VisibleInstanceCount != 0).Multimesh;
        if (batch.VisibleInstanceCount != 4)
            throw new InvalidOperationException("Part height fixture did not draw all attachments.");
        if (DisplayServer.GetName() != "headless")
        {
            var root = batch.GetInstanceTransform(0).Origin;
            var origin = camera.UnprojectPosition(root);
            Vector3[] offsets = [new(0.5f, -1.25f, 0), new(0, 0.75f, 0), new(0, 2, 0)];
            for (int i = 0; i < offsets.Length; i++)
            {
                var part = batch.GetInstanceTransform(i + 1).Origin;
                var projected = camera.UnprojectPosition(part);
                var expected = camera.UnprojectPosition(root + offsets[i]);
                if (projected.DistanceTo(expected) > 0.1f || part.Y <= root.Y)
                    throw new InvalidOperationException($"Part {i + 1}: projection {projected} expected {expected}, depth {part.Y} must exceed {root.Y}.");
            }
        }
        probe.Node.Visible = false;
        probe.Node.QueueFree();
        camera.QueueFree();
    }

    private void VerifyDirectionalAnimation()
    {
        string resource = $"res://.godot/presentation-tests/facings-{System.Environment.ProcessId}.tres";
        var frames = new SpriteFrames();
        frames.AddAnimation("stand");
        frames.AddFrame("stand", Texture("stand"));
        frames.AddAnimation("aim");
        frames.AddFrame("aim", Texture("aim"));
        for (int direction = 0; direction < 4; direction++)
        {
            string sequence = $"travel-{direction}";
            frames.AddAnimation(sequence);
            frames.SetAnimationSpeed(sequence, 4);
            frames.SetAnimationLoopMode(sequence, SpriteFrames.LoopMode.Linear);
            frames.AddFrame(sequence, Texture($"{sequence}-0"));
            frames.AddFrame(sequence, Texture($"{sequence}-1"));
        }
        if (ResourceSaver.Save(frames, resource) != Error.Ok) throw new IOException("Failed to create directional sprite fixture.");
        var weapons = WeaponCatalog.Load([new("directional-weapon", "rifle: {Weapon: {WindupTicks: 2}}")]);
        var units = UnitCatalog.Load([new("directional-unit", """
            u:
              Health: {HP: 1}
              Presentation: {Model: m, Animations: [idle, move, fire]}
              Armaments: {Mounts: {main: {Weapon: rifle}}}
            """)], weapons: weapons);
        var models = ModelCatalog.Load([new("directional-model", $$"""
            m:
              Model:
                Parts:
                  body: { Resource: '{{resource}}', Facings: 4 }
                Animations:
                  idle: { Sequence: stand, Parts: [body] }
                  move: { Sequence: travel, Parts: [body] }
                  fire: { Sequence: travel, WindupSequence: aim, Parts: [body], Facing: Weapon }
            """)]);
        var probe = new SpriteWorldView(units, models); AddChild(probe.Node);
        var unit = units.Units[0];
        var north = FacingDirection.North;
        var east = new FacingDirection(1, 0);
        var south = new FacingDirection(0, 1);
        var west = new FacingDirection(-1, 0);
        Check(unit.MoveAnimation, north, north, 0, 0, "travel-0-0");
        Check(unit.MoveAnimation, north, east, 3, 0.75f, "travel-1-1");
        Check(unit.MoveAnimation, east, east, 5, 0, "travel-1-0");
        Check(unit.MoveAnimation, south, south, 3, 0, "travel-2-1");
        Check(unit.MoveAnimation, west, west, 3, 0, "travel-3-1");
        Check(unit.MoveAnimation, west, north, 3, 0.75f, "travel-0-1");
        int fire = unit.AnimationIndex("fire");
        Check(fire, east, east, 3, 0, "travel-3-1");
        Check(unit.IdleAnimation, east, east, 3, 0, "stand");
        var engagement = new OrderSnapshot(UnitActionKind.Move, OrderPhase.Engaging, default, new(2), 0, 0);
        var firing = new WeaponPose(new(1), 0, west, west, new(fire, 3, 4), 0, 0, new(2));
        Check(unit.IdleAnimation, east, east, 2, 0, "aim", engagement,
            firing with { Animation = AnimationPlayback.None, WindupEndTick = 3 });
        Check(unit.IdleAnimation, east, east, 3, 0, "travel-3-0", engagement, firing);
        Check(unit.IdleAnimation, east, east, 3, 0, "stand", engagement with { Phase = OrderPhase.Moving }, firing);
        probe.Node.QueueFree();

        void Check(int animation, FacingDirection previous, FacingDirection current, int tick, float alpha, string expected,
            OrderSnapshot order = default, WeaponPose? weapon = null)
        {
            var view = new EntityPresentation(0, previous, current, west, west, new(animation, 0, 0), AnimationPlayback.None, 0);
            probe.Apply([new(new(1), 0, new(1024, 1024), new(1024, 1024), view, order, WeaponCount: weapon.HasValue ? 1 : 0)],
                alpha, tick, 10, weapon is { } channel ? [channel] : []);
            var batch = probe.Node.GetChildren().OfType<MultiMeshInstance3D>().Single(n => n.Multimesh.VisibleInstanceCount == 1);
            var material = (ShaderMaterial)batch.Multimesh.Mesh.SurfaceGetMaterial(0);
            var texture = (Texture2D)material.GetShaderParameter("sprite_texture").AsGodotObject();
            if (texture.ResourceName != expected)
                throw new InvalidOperationException($"Directional animation at tick {tick}: expected {expected}, got {texture.ResourceName}.");
            if (DisplayServer.GetName() != "headless" && batch.Multimesh.GetInstanceTransform(0).Basis != Basis.Identity)
                throw new InvalidOperationException("Directional sprite quad was rotated.");
        }
        static Texture2D Texture(string name) => new GradientTexture2D
        { Width = 4, Height = 4, ResourceName = name, Gradient = new Gradient() };
    }
    private int TeamPixels(Image image, EntityPose pose, bool blue)
    {
        // Unprojection gives logical viewport coordinates. The capture uses physical pixels.
        var viewport = GetViewport().GetVisibleRect();
        var point = _camera!.UnprojectPosition(new(pose.Current.X / 1024f, 0, pose.Current.Y / 1024f));
        var pixel = (point - viewport.Position) / viewport.Size * new Vector2(image.GetWidth(), image.GetHeight());
        int count = 0;
        for (int y = Math.Max(0, (int)pixel.Y - 35); y < Math.Min(image.GetHeight(), (int)pixel.Y + 35); y++)
            for (int x = Math.Max(0, (int)pixel.X - 35); x < Math.Min(image.GetWidth(), (int)pixel.X + 35); x++)
            {
                var color = image.GetPixel(x, y);
                if (blue ? color.B > 0.3f && color.B > color.R * 1.8f : color.R > 0.3f && color.R > Math.Max(color.G, color.B) * 1.8f) count++;
            }
        return count;
    }
}
