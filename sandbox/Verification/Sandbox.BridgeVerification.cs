using Godot;
using OpenRTS.Core;
using OpenRTS.Core.Orders;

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
            Select(tank);
            _UnhandledInput(new InputEventKey { Keycode = Key.A, Pressed = true });
            Click(MouseButton.Left, bridgePixel);
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 2)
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
        else if (_bridgeCheckPhase == 3 && BridgeOpen)
        {
            Require(_bridgeArtRow == 0 && bridge.Health == _catalog!.Units[bridge.UnitType].MaxHealth &&
                session.GetCommandLog().Any(c => c.Kind == CommandKind.RepairTarget && c.TargetEntity == BridgeId),
                "The engineer did not restore the playable deck and art.");
            Select(rifle);
            Click(MouseButton.Right, Pixel(BridgePoint(BridgeWest - 2, BridgeNorth + 1)));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 4 && _selectionPoses[rifle].Current.X < BridgeWest * WorldPosition.UnitsPerCell)
        {
            Select(otherRifle);
            Click(MouseButton.Right, Pixel(BridgePoint(cross.X + 1f, cross.Y - 1.25f)));
            _bridgeCheckPhase++;
        }
        else if (_bridgeCheckPhase == 5 && _selectionPoses[otherRifle].Current.Y < cross.Y * WorldPosition.UnitsPerCell)
        {
            GD.Print($"OPENRTS_BRIDGE: sections={_bridgeSections} tick={frame.Tick} crossed=2 perpendicular=1 damage=1 collapse=1 repair=1 returned=1");
            _verificationDone = true;
            GetTree().Quit();
            return;
        }

        Require(frame.Tick < 850, $"Bridge verification timed out in phase {_bridgeCheckPhase}. HP={bridge.Health}, art={_bridgeArtRow}.");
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
}
