using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Samples;

public partial class Sandbox
{
    private long _bridgeCheckTick;
    private int _bridgeCheckPhase;
    private bool _sawBridgeDamage;
    private bool _bridgeCapturePending;

    private void VerifyBridges(FrameExchange.FrameLease frame)
    {
        if (frame.Tick < _bridgeCheckTick) return;
        var session = _session!;
        EntityId tank = new(2), rifle = new(3), otherRifle = new(4), engineer = new(5);
        var bridge = _selectionPoses[BridgeId];
        var middle = BridgePoint((BridgeWest + BridgeEast) / 2f, BridgeNorth + 1f);
        var bridgePixel = Pixel(middle);
        var cross = LabCrossDeck;
        var crossPixel = Pixel(BridgePoint(cross.X + 1f, cross.Y + 2f));
        int east = BridgeEast * WorldPosition.UnitsPerCell;
        var stopOnDeck = BridgePoint(BridgeEast - 1.5f, BridgeNorth + 0.65f);
        if (_bridgeCheckPhase == 0)
        {
            Require(BridgeOpen && _bridgeArtRow == 0 && _bridgeViews[BridgeId].States[0].GetChildCount() == _bridgeSections &&
                IsBridgeOpen(CrossBridgeId) && _bridgeViews[CrossBridgeId].States[0].GetChildCount() == 2,
                "The bridge deck or its modular drawing did not load.");
            Require(PickBridge(CommandPoint(bridgePixel)!.Value)?.Id == BridgeId, "The bridge deck is not clickable.");
            Require(PickBridge(CommandPoint(crossPixel)!.Value)?.Id == CrossBridgeId, "The perpendicular deck is not clickable.");
            if (CaptureBridgeNextFrame("intact")) return;
            Vector2 a = Screen(_selectionPoses[rifle]), b = Screen(_selectionPoses[otherRifle]);
            Click(MouseButton.Left, new(Mathf.Min(a.X, b.X) - 5, Mathf.Min(a.Y, b.Y) - 5));
            Click(MouseButton.Left, new(Mathf.Max(a.X, b.X) + 5, Mathf.Max(a.Y, b.Y) + 5), pressed: false);
            Require(_selection.Count == 2 && _selection.Contains(rifle) && _selection.Contains(otherRifle),
                "Marquee selection did not pick both infantry.");
            Click(MouseButton.Right, Pixel(BridgePoint(BridgeEast + 3, BridgeNorth + 1)));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 1 && _selectionPoses[rifle].Current.X > east && _selectionPoses[otherRifle].Current.X > east)
        {
            Select(rifle);
            Click(MouseButton.Right, Pixel(stopOnDeck));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 2 && _selectionPoses[rifle].Current == stopOnDeck)
        {
            _UnhandledInput(new InputEventKey { Keycode = Key.H, Pressed = true });
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 3)
        {
            var held = _selectionPoses[rifle];
            Require(held.Current == stopOnDeck && held.Order.Kind == UnitActionKind.HoldPosition,
                "The right click or Hold command did not leave the infantry on the bridge.");
            Click(MouseButton.Right, Pixel(BridgePoint(BridgeEast + 2, BridgeNorth + 1.8f)));
            Select(tank);
            Click(MouseButton.Right, Pixel(BridgePoint(BridgeEast + 2, BridgeNorth + 0.5f)));
            Select(engineer);
            Click(MouseButton.Right, Pixel(BridgePoint(BridgeEast + 1.5f, BridgeNorth + 3f)));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 4 && new[] { rifle, tank, engineer }.All(id => _selectionPoses[id].Current.X > east + 512))
        {
            Select(tank);
            _UnhandledInput(new InputEventKey { Keycode = Key.A, Pressed = true });
            Click(MouseButton.Left, bridgePixel);
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 5)
        {
            if (BridgeOpen && _bridgeArtRow == 1 && !_sawBridgeDamage)
            {
                if (CaptureBridgeNextFrame("damaged")) return;
                _sawBridgeDamage = true;
            }
            if (!BridgeOpen)
            {
                Require(_sawBridgeDamage && _bridgeArtRow == 2 && bridge.Health == 0 &&
                    IsBridgeOpen(CrossBridgeId) &&
                    session.GetCommandLog().Any(c => c.Kind == CommandKind.AttackTarget && c.TargetEntity == BridgeId),
                    "The tank did not take the bridge through damage and collapse.");
                if (CaptureBridgeNextFrame("ruins")) return;
                Select(engineer);
                Click(MouseButton.Right, bridgePixel);
                _bridgeCheckPhase++;
            }
        }
        else if (_bridgeCheckPhase == 6 && BridgeOpen)
        {
            Require(_bridgeArtRow == 0 && bridge.Health == _catalog!.Units[bridge.UnitType].MaxHealth &&
                _selectionPoses[engineer].Current.X >= east &&
                session.GetCommandLog().Any(c => c.Kind == CommandKind.RepairTarget && c.TargetEntity == BridgeId),
                "The engineer did not restore the playable deck and art.");
            Select(rifle);
            Click(MouseButton.Right, Pixel(BridgePoint(BridgeWest - 2, BridgeNorth + 1)));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 7 && _selectionPoses[rifle].Current.X < BridgeWest * WorldPosition.UnitsPerCell)
        {
            Select(otherRifle);
            Click(MouseButton.Right, Pixel(BridgePoint(cross.X + 1f, cross.Y - 1.25f)));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 8 && _selectionPoses[otherRifle].Current.Y < cross.Y * WorldPosition.UnitsPerCell)
        {
            GD.Print($"OPENRTS_BRIDGE: sections={_bridgeSections} tick={frame.Tick} crossed=2 perpendicular=1 held=1 damage=1 collapse=1 repair_far_bank=1 returned=1");
            _verificationDone = true;
            GetTree().Quit();
            return;
        }

        Require(frame.Tick < 1100, $"Bridge verification timed out in phase {_bridgeCheckPhase}. HP={bridge.Health}, art={_bridgeArtRow}.");
        _bridgeCheckTick = frame.Tick + 1;
        session.StepOnce();

        Vector2 Pixel(WorldPosition point) => _camera!.UnprojectPosition(new Vector3(point.X, point.Elevation, point.Y) / 1024);
        void Click(MouseButton button, Vector2 point, bool pressed = true) =>
            _UnhandledInput(new InputEventMouseButton { ButtonIndex = button, Position = point, Pressed = pressed });
        void Select(EntityId id)
        {
            var pixel = Screen(_selectionPoses[id]);
            Click(MouseButton.Left, pixel);
            Click(MouseButton.Left, pixel, pressed: false);
            Require(_selection.Count == 1 && _selection.Contains(id),
                $"Could not select unit {id.Value} at {pixel}. Panel: {OverRtsPanel(pixel)}. Picked: {_selected.Value}.");
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private bool CaptureBridgeNextFrame(string state)
    {
        if (_capturePath is null || DisplayServer.GetName() == "headless") return false;
        if (!_bridgeCapturePending) { _bridgeCapturePending = true; return true; }
        _bridgeCapturePending = false;
        var prefix = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_capturePath))!, Path.GetFileNameWithoutExtension(_capturePath));
        Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
        RenderingServer.ForceDraw(false);
        using var image = GetViewport().GetTexture().GetImage();
        if (image.SavePng($"{prefix}-{state}.png") != Error.Ok)
            throw new IOException("Could not save the bridge capture.");
        return false;
    }
    private void VerifyUnderpass(FrameExchange.FrameLease frame)
    {
        if (frame.Tick < _bridgeCheckTick) return;
        EntityId above = new(2), below = new(3);
        var top = UnderpassScenario.Point(10.5f, 8.5f, UnderpassScenario.DeckLevel);
        var floor = top with { Elevation = 0 };
        var exit = UnderpassScenario.Point(10.5f, 11.5f);
        if (_bridgeCheckPhase == 0)
        {
            Select(above);
            Click(MouseButton.Right, Pixel(top));
            _UnhandledInput(new InputEventKey { Keycode = Key.U, Pressed = true });
            Select(below);
            Click(MouseButton.Right, Pixel(floor));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 1 && _selectionPoses[above].Current == top && _selectionPoses[below].Current == floor)
        {
            if (!_selectionPoses[below].UnderBridge || _selectionPoses[above].UnderBridge)
                throw new InvalidOperationException("Only the lower unit should be shown as under the bridge.");
            if (CaptureBridgeNextFrame("stacked")) return;
            Click(MouseButton.Right, Pixel(exit));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 2 && AtExit(_selectionPoses[below].Current))
        {
            if (_selectionPoses[below].UnderBridge) throw new InvalidOperationException("The lower unit kept its state after leaving.");
            EntityId builder = new(5);
            Select(builder);
            var recipe = _catalog!.Units[_selectionPoses[builder].UnitType].Products.Single(product => product.Id == "site-power");
            ActivateProduction(recipe, right: false, shift: false);
            int plant = _catalog!.Units.ToList().FindIndex(unit => unit.Id == "power-plant");
            if (CanPlanSite(plant, PlacementPoint(top, plant)) || CanPlanSite(plant, PlacementPoint(floor, plant)) ||
                !CanPlanSite(plant, PlacementPoint(UnderpassScenario.Point(10.5f, 5), plant)))
                throw new InvalidOperationException("The construction preview should reject both bridge levels and accept the adjacent site.");
            VerifyUnitOcclusion(frame, _selectionPoses[below]);
            GD.Print("OPENRTS_UNDERPASS:PASS independent layers, floor picking, under-bridge state and building preview");
            _verificationDone = true;
            GetTree().Quit();
            return;
        }
        if (frame.Tick >= 220) throw new InvalidOperationException(
            $"Underpass verification timed out in phase {_bridgeCheckPhase}. Lower unit at {_selectionPoses[below].Current}. {_notice}");
        _bridgeCheckTick = frame.Tick + 1;
        _session!.StepOnce();

        // Projection and picking round the requested fixed-point position independently.
        bool AtExit(WorldPosition point) => point.Elevation == exit.Elevation &&
            Math.Abs(point.X - exit.X) <= 2 && Math.Abs(point.Y - exit.Y) <= 2;
        Vector2 Pixel(WorldPosition point) => _camera!.UnprojectPosition(new Vector3(point.X, point.Elevation, point.Y) / 1024);
        void Click(MouseButton button, Vector2 point, bool pressed = true) =>
            _UnhandledInput(new InputEventMouseButton { ButtonIndex = button, Position = point, Pressed = pressed });
        void Select(EntityId id)
        {
            var pixel = Screen(_selectionPoses[id]);
            Click(MouseButton.Left, pixel);
            Click(MouseButton.Left, pixel, pressed: false);
            if (!_selection.Contains(id)) throw new InvalidOperationException($"Could not pick underpass unit {id.Value}.");
        }
    }

    private void VerifyUnitOcclusion(FrameExchange.FrameLease frame, EntityPose infantry)
    {
        if (DisplayServer.GetName() == "headless" || _manifest.Settings.Presentation.Camera != OpenWarfareRTS.Content.GameCamera.Isometric) return;
        int plantType = _catalog!.Units.ToList().FindIndex(unit => unit.Id == "power-plant");
        int idle = _catalog.Units[plantType].AnimationIndex("idle");
        var plantPoint = UnderpassScenario.Point(10.25f, 4.75f);
        var plant = new EntityPose(new(100), plantType, plantPoint, plantPoint,
            new(1, default, default, default, default, new(idle, 0, 0), AnimationPlayback.None, 0), Health: 100);
        // Fixed world poses isolate depth from the moving simulation, fog timers and input.
        var hidden = At(infantry, 10.5f, 6.25f, underBridge: false);
        var exposed = At(infantry, 10.5f, 9.75f, underBridge: true);
        var rear = At(infantry, 9.5f, 4, underBridge: false);
        var enemy = hidden with { Presentation = hidden.Presentation with { Owner = 2 } };
        var rearPlant = plant with { Id = new(101), Current = rear.Current, Previous = rear.Current };
        long tick = frame.Tick;
        int rate = frame.TickRate;
        if (SilhouettePixels([hidden]) < 12 || SilhouettePixels([exposed]) != 0 ||
            SilhouettePixels([enemy]) != 0 || SilhouettePixels([rearPlant, plant]) != 0)
            throw new InvalidOperationException("Bridge silhouettes must follow pixel coverage and belong only to friendly units.");
        var background = Render([], 0);
        if (!new[] { 7.5f, 7.75f, 8, 8.25f, 8.5f }.Any(y => PartlyCovered(At(infantry, 10.5f, y, underBridge: true))))
            throw new InvalidOperationException("A partially covered unit should have both visible sprite and silhouette pixels.");
        if (SilhouettePixels([rear, plant]) < 12 || SilhouettePixels([rear]) != 0)
            throw new InvalidOperationException("A building should reveal the covered part of a friendly unit behind it.");
        var cliffEdge = UnderpassScenario.Point(15.25f, 11.5f, UnderpassScenario.DeckLevel);
        if (SilhouettePixels([infantry with { Current = cliffEdge, Previous = cliffEdge }]) < 12)
            throw new InvalidOperationException("A cliff should reveal the covered part of a friendly unit behind it.");
        if (SilhouettePixels([frame.Poses.ToArray().Single(pose => pose.Id == new EntityId(4))]) != 0)
            throw new InvalidOperationException("An exposed tank should not show its hull through its own turret.");
        GD.Print("OPENRTS_OCCLUSION:PASS deck edges, partial overlap, building, cliff, friendly units only");

        bool PartlyCovered(EntityPose pose)
        {
            var normal = Render([pose], 0);
            return CountChanged(background, normal) >= 12 && CountChanged(normal, Render([pose], 1)) >= 12;
        }
        int SilhouettePixels(EntityPose[] poses) => CountChanged(Render(poses, 0), Render(poses, 1));
        byte[] Render(EntityPose[] poses, uint owner)
        {
            _sprites!.Apply(poses, 1, tick, rate, silhouetteOwner: owner);
            RenderingServer.ForceDraw(false);
            using var image = GetViewport().GetTexture().GetImage();
            image.Convert(Image.Format.Rgba8);
            return image.GetData();
        }
        static int CountChanged(byte[] first, byte[] second)
        {
            int count = 0;
            for (int i = 0; i < first.Length; i += 4)
                if (Math.Abs(first[i] - second[i]) + Math.Abs(first[i + 1] - second[i + 1]) +
                    Math.Abs(first[i + 2] - second[i + 2]) > 9) count++;
            return count;
        }
        static EntityPose At(EntityPose pose, float x, float y, bool underBridge)
        {
            var point = UnderpassScenario.Point(x, y);
            return pose with { Current = point, Previous = point, UnderBridge = underBridge };
        }
    }
}
