using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

public partial class Sandbox
{
    private bool _verifyFog, _fogCaptureStarted;

    private async void VerifySensors(FrameExchange.FrameLease frame)
    {
        if (_verificationDone || !_session!.Completion.IsCompleted || frame.Tick != _ticks) return;
        _verificationDone = true;
        try
        {
            CheckRadarFrame(frame);
            if (_capturePath is not null && DisplayServer.GetName() != "headless")
            {
                _camera!.Size = 30;
                CenterCamera(new(17, 17));
                UpdateTerminal(frame, _displayAlpha);
                UpdateRadarContacts(frame);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var picture = GetViewport().GetTexture().GetImage();
                if (picture.SavePng(Path.GetFullPath(_capturePath)) != Error.Ok) throw new IOException("Radar capture failed.");
            }
            GD.Print("OPENRTS_SENSORS:PASS three radar levels and a shot at a contact");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private void CheckRadarFrame(FrameExchange.FrameLease frame)
    {
        if (frame.Viewer != 1 || frame.Poses.Length != 3 || frame.Contacts.Length != 3 || _rtsOverlay?.RadarAtlas is null)
            throw new InvalidOperationException($"Expected a loaded atlas, three models and three radar contacts for player 1. Got {frame.Poses.Length} models and {frame.Contacts.Length} contacts for player {frame.Viewer}.");
        int levels = 0;
        foreach (var contact in frame.Contacts)
        {
            if (contact.Health.HasValue || contact.States.HasValue) throw new InvalidOperationException("Radar contacts disclosed live fields.");
            levels |= 1 << (int)contact.Knowledge.Level;
        }
        const int expected = (1 << (int)SensorDisplay.Contact) | (1 << (int)SensorDisplay.Classified) |
            (1 << (int)SensorDisplay.Identified);
        if (levels != expected) throw new InvalidOperationException("Expected anonymous, classified and identified radar contacts.");
        var building = new ContactKnowledge(1, default, 0, 0, 0, ContactClass.Building);
        var vehicle = building with { Class = ContactClass.Vehicle, Team = 2 };
        var recognized = vehicle with { RadarStyle = ContactDisplayStyle.IdentifiedModels };
        if (!building.ShowsModel || vehicle.ShowsModel || (building with { RadarStyle = ContactDisplayStyle.Icons }).ShowsModel ||
            !recognized.ShowsModel || recognized.Level != SensorDisplay.Identified || vehicle.Level != SensorDisplay.Affiliated)
            throw new InvalidOperationException("Contact display preferences chose an incorrect representation.");
        using var truth = _session!.Frames.AcquireLatest()!;
        if (truth.Projectiles.Length != 1) throw new InvalidOperationException("The cannon should fire at the radar contact.");
    }

    private void SwitchFogViewer()
    {
        using var frame = _session?.Frames.AcquireLatest();
        if (frame is null || frame.Players.Length < 2) return;
        var players = frame.Players[1..];
        uint next = players[0].Id;
        foreach (var player in players)
            if (player.Id > _fogViewer) { next = player.Id; break; }
        _fogViewer = _constructionViewer = next;
        _eventLog?.Clear();
        _mapPings?.Clear();
        _rtsOverlay?.RadarContacts.Clear();
        _knownModels.Clear();
        _selection.Reset(); _focusStartingBase = true; _combatEffects?.Clear(); _sprites?.ClearWrecks();
    }
    private static void VerifySoftFogTransitions()
    {
        var mask = new SoftFogMask();
        foreach (int fps in new[] { 30, 60, 120 })
        {
            mask.SetTargets([CellVisibility.Unknown, CellVisibility.Visible], [], reset: true);
            if (mask.Animating || mask.Pixels[1] != 0 || mask.Pixels[3] != 255)
                throw new InvalidOperationException("The viewer inherited an earlier fog transition.");

            mask.SetTargets([CellVisibility.Visible, CellVisibility.Explored], [], reset: false);
            for (int i = 0; i < fps / 10; i++)
            {
                int opening = mask.Pixels[1], closing = mask.Pixels[3];
                if (!mask.Advance(1.0 / fps) || mask.Pixels[1] <= opening || mask.Pixels[3] >= closing)
                    throw new InvalidOperationException("Fog stopped between simulation frames.");
            }
            if (mask.Pixels[0] != mask.Pixels[1] || mask.Pixels[2] != 255 ||
                mask.Pixels[1] is < 158 or > 160 || mask.Pixels[3] is < 169 or > 171)
                throw new InvalidOperationException($"Unexpected fog interpolation after 100 ms at {fps} FPS.");

            // Reverse both edges before they settle. The ground remains explored.
            int before = mask.Pixels[1];
            mask.SetTargets([CellVisibility.Explored, CellVisibility.Visible], [], reset: false);
            if (mask.Pixels[1] != before || !mask.Advance(0.01) || mask.Pixels[1] >= before || mask.Pixels[3] <= 171)
                throw new InvalidOperationException("A change of direction snapped the fog edge.");
            mask.Advance(0.3);
            if (mask.Animating || mask.Advance(0.1) || mask.Pixels[0] != 255 || mask.Pixels[1] != 0 || mask.Pixels[3] != 255)
                throw new InvalidOperationException("Settled fog should remain cached.");
            mask.SetTargets([CellVisibility.Visible, CellVisibility.Visible], [128, 210], reset: false);
            mask.Advance(0.04);
        }
        mask.Advance(0.3);
        if (mask.Pixels[1] != 128 || mask.Pixels[3] != 210)
            throw new InvalidOperationException("The visual transition ignored retained sight strength.");
    }

    private async void VerifyFog(FrameExchange.FrameLease frame)
    {
        if (_fogCaptureStarted || !_session!.Completion.IsCompleted || frame.Tick != _ticks) return;
        _fogCaptureStarted = true;
        try
        {
            VerifySoftFogTransitions();
            if (frame.Viewer != 1 || !frame.FogStates.Contains(CellVisibility.Unknown) || !frame.FogStates.Contains(CellVisibility.Visible) || !frame.FogStates.Contains(CellVisibility.Explored))
                throw new Exception("Fog frame must contain all three states for player one.");
            using (var other = _session.Frames.AcquireLatest(2)!)
                if (other.Viewer != 2 || other.Poses.Length == 0 || other.Poses[0].Presentation.Owner == 1 && other.Poses[0].Id.Value == 3)
                    throw new Exception("Other viewer received a hidden base.");
            await VerifyBunkerSidebar();
            if (_label is not null) _label.Text = "Туман войны F1 · F8 сменить наблюдателя · три состояния карты";
            if (_capturePath is not null && DisplayServer.GetName() != "headless")
            {
                string path = Path.GetFullPath(_capturePath); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                foreach (var style in Enum.GetValues<OpenWarfareRTS.Godot.Rendering.FogDisplayStyle>())
                {
                    _fogStyle = style;
                    using (var current = _session.Frames.AcquireLatest(_fogViewer)!)
                    {
                        _fogView!.Apply(current, style);
                        _minimap?.UpdateFog(current, _fogView.Texture);
                    }
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    using var picture = GetViewport().GetTexture().GetImage();
                    string variant = Path.Combine(Path.GetDirectoryName(path)!, "fog-" + style.ToString().ToLowerInvariant() + ".png");
                    if (picture.SavePng(variant) != Error.Ok || style == FogDisplayStyle.Soft && picture.SavePng(path) != Error.Ok)
                        throw new IOException("Fog capture failed.");
                }
            }
            SwitchFogViewer();
            if (Controls(1) || !Controls(2)) throw new Exception("Viewer control policy failed.");
            GD.Print("OPENRTS_FOG:PASS three map states, filtered players, hidden buildings and viewer controls");
            _verificationDone = true; GetTree().Quit();
        }
        catch(Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private async Task VerifyBunkerSidebar()
    {
        int type = Array.FindIndex(_catalog!.Units.ToArray(), unit => unit.Id == "bunker");
        var fixture = _selectionPoses.Values.First(pose => pose.Presentation.Owner == 1) with
        { Id = new(uint.MaxValue), UnitType = type };
        var previous = _selection.Snapshot();
        bool right = _rightHud;
        try
        {
            _selectionPoses.Add(fixture.Id, fixture);
            _selected = fixture.Id;
            _rightHud = true;
            ConfigureTerminalLayout();
            RefreshCommandSelection();
            var model = _modelCatalog!.Models[_catalog.Presentations[type].Model!];
            var part = model.Parts.Single(part => part.Id == "body");
            var frames = GD.Load<SpriteFrames>(part.Resource);
            var texture = frames.GetFrameTexture(frames.HasAnimation("icon") ? "icon" : "stand", 0);
            if (DisplayServer.GetName() != "headless") texture = TerminalIcon(texture);
            using var expected = texture.GetImage();
            using var actual = UnitIcon(type)?.GetImage();
            if (actual is null || !actual.GetData().AsSpan().SequenceEqual(expected.GetData()) ||
                _upgradeButtons.Count != 5 || !_upgradeButtons.TryGetValue("air-defense", out var button) || !button.Visible)
                throw new InvalidOperationException("The selected bunker must display its hull icon and all four upgrades.");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (button.GetGlobalRect().End.X > _terminal!.GetGlobalRect().End.X)
                throw new InvalidOperationException("The anti-air upgrade lies outside the sidebar.");
            GD.Print("OPENRTS_BUNKER_PANEL:PASS hull icon and complete upgrade list fit the sidebar");
        }
        finally
        {
            _rightHud = right;
            ConfigureTerminalLayout();
            _selectionPoses.Remove(fixture.Id);
            _selection.Change(previous, OpenWarfareRTS.Godot.Controls.SelectionChange.Replace);
            RefreshCommandSelection();
        }
    }
}
