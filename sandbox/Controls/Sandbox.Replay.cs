using OpenWarfareRTS.Godot.Controls;
using System;
using System.IO;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Network;

public partial class Sandbox
{
    private Label? _replayLabel;
    private HSlider? _replayTimeline;
    private Button? _replayPause;
    private long _replayGeneration;
    private bool _replayDragging;
    private string? _openReplayPath, _replayMapPath, _replaySetPath;
    private bool _recordPlaytest;
    private string? _localJournalPath;

    private static string NewJournalPath()
    {
        string directory = ProjectSettings.GlobalizePath("user://network");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.journal");
    }

    private void PreparePlaytest(LocalMapPlaytest receipt, CompiledMap compiled)
    {
        var map = compiled.Map;
        var set = receipt.ReadStartingSet(_manifest);
        if (_recordPlaytest && receipt.Slots.Length == 0) throw new ArgumentException(Loc.Text("replays.recording-requires-at-least-one-active"));
        string[] slots = map.Slots.ToArray();
        int seatCount = receipt.Slots.Length > MatchSetupOptions.LegacySeatCount ? MapScenario.MaximumPlayers : MatchSetupOptions.LegacySeatCount;
        var seats = Enumerable.Range(0, seatCount).Select(i => i < receipt.Slots.Length
            ? new MatchSeat(SlotController.Human, Array.IndexOf(slots, receipt.Slots[i]))
            : new MatchSeat(SlotController.None, 0)).ToArray();
        if (seats.Any(s => s.Start < 0)) throw new InvalidDataException("Unknown playtest start.");
        var options = new MatchSetupOptions(map.Id, set?.Id ?? "", (int)_matchFogMode,
            1, receipt.TickRate, seats, receipt.SpeedPerTick, _fogHoldTicks, Local: true).Bind(map, set);
        _localMatch = _game.Prepare(_game.FromCompiled(compiled, set), MatchDocument.Request(options, map,
            authority: _recordPlaytest ? CommandAuthority.Players : CommandAuthority.LocalSandbox)).Require();
        _mapMatch = _localMatch.Placement;
        if (_recordPlaytest) _configuredOptions = options;
    }

    private LocalReplayRecorder CreateLocalRecorder()
    {
        var options = _configuredOptions!;
        _localJournalPath = NewJournalPath();
        var document = new MatchDocument(options, _localMatch!.Recipe);
        return new(_localJournalPath, document.Describe(), document.Write(), options.Seats.Select(seat => seat.Controller).ToArray());
    }

    private void SaveLocalReplay()
    {
        if (_session?.Recorder is not { } recorder || _session.Completion.IsFaulted || _session.Completion.IsCanceled)
            throw new InvalidOperationException(Loc.Text("replays.match-recording-interrupted"));
        var report = recorder.Complete();
        GD.Print("OPENRTS_LOCAL_JOURNAL:" + _localJournalPath);
        GD.Print("OPENRTS_LOCAL_REPLAY_HASH:" + report.StateHash);
    }

    private void BeginReplay(string path)
    {
        if (_session is not null) return;
        GameMap? replayArtifact = null;
        try
        {
            using var input = File.OpenRead(path); var info = StarJournal.ReadInfo(input);
            var document = MatchDocument.ReadReplay(info, _installedCatalog.Summary.Fingerprint);
            var options = document.Options;
            CompiledMap map;
            if (_replayMapPath is { } artifact)
            {
                map = SceneMapBundle.IsPath(artifact)
                    ? LoadSceneProjection(artifact, _installedCatalog) : MapCompiler.Load(ReadMapSource(artifact), _installedCatalog);
                replayArtifact = map.Map;
            }
            else if (_setupMaps.TryGetValue(options.Map, out var installed)) map = installed.Projection;
            else
                throw new InvalidDataException(Loc.Format("replays.map-version-with-fingerprint-is-missing", options.Map, options.MapFingerprint));
            StartingSet? set = null;
            if (_replaySetPath is { } startSet) set = StartingSet.Load(ReadMapSource(startSet));
            else if (options.Mode.Length != 0 && !_setupSets.TryGetValue(options.Mode, out set))
                throw new InvalidDataException(Loc.Format("replays.starting-set-with-fingerprint-is-missing", options.Mode, options.StartingSetFingerprint));
            var prepared = document.Bind(_game, _game.FromCompiled(map, set));
            _configuredOptions = options; _mapMatch = prepared.Placement;
            _networkMode = 0; _fogViewer = 0; _constructionViewer = 0; _opponent = null;
            _matchFogMode = (OpenWarfareRTS.Core.Visibility.FogMode)_configuredOptions.Fog;
            _count = _mapMatch.UnitCount; _paused = true; _playbackSpeed = 1;
            _session = new SandboxSession(new ReplaySession(path, actual =>
            {
                if (actual.Descriptor != info.Descriptor || actual.Recipe != info.Recipe || actual.InitialHash != info.InitialHash ||
                    actual.InitialState.Match != info.InitialState.Match) throw new InvalidDataException(Loc.Text("replays.replay-file-changed"));
                return prepared.CreateWorld(_workers);
            }));
            _matchSetup!.SetLaunching(true, Loc.Text("replays.checking-and-loading-replay"));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or DeclarativeContent.ContentException or System.Text.Json.JsonException)
        {
            if (replayArtifact is not null) _sceneMaps.Remove(replayArtifact);
            _matchSetup!.SetLaunching(false, Loc.Text("replays.could-not-open-replay") + error.Message);
            if (_verifyReplayPath is not null) { GD.PushError(error.Message); GetTree().Quit(1); }
        }
    }
    private void AddReplayControls()
    {
        if (_session?.Replay is not { } replay) return;
        var layer = new CanvasLayer { Layer = 21 }; AddChild(layer);
        var panel = new PanelContainer { Position = new(12, 10), Theme = TerminalTheme() }; layer.AddChild(panel);
        _rtsPanels.Add(panel);
        panel.AddThemeStyleboxOverride("panel", TerminalBox(new("#101712ee"), new("#697657"), 8));
        var box = new VBoxContainer(); panel.AddChild(box);
        _replayLabel = new Label(); box.AddChild(_replayLabel);
        var controls = new HBoxContainer(); box.AddChild(controls);
        _replayPause = new Button { Name = "ReplayPause", Text = Loc.Text("replays.play") };
        _replayPause.Pressed += () => replay.SetPlayback(replay.PlaybackSpeed, !replay.IsPaused); controls.AddChild(_replayPause);
        var restart = new Button { Name = "ReplayRestart" };
        restart.Pressed += () => replay.Seek(0); controls.AddChild(restart);
        var step = new Button { Name = "ReplayStep" }; step.Pressed += replay.StepOnce; controls.AddChild(step);
        var speed = new OptionButton { Name = "ReplaySpeed" }; foreach (string value in new[] { "0.25×", "0.5×", "1×", "2×", "4×", "8×" }) speed.AddItem(value); speed.Select(2);
        speed.ItemSelected += value => replay.SetPlayback(new double[] { .25, .5, 1, 2, 4, 8 }[value], replay.IsPaused); controls.AddChild(speed);
        var viewer = new OptionButton { Name = "ReplayViewer" }; viewer.AddItem("", 0);
        foreach (var seat in replay.Info!.InitialState.Slots.Where(s => s.Controller != SlotController.None)) viewer.AddItem("", (int)seat.Player);
        viewer.ItemSelected += value => { _fogViewer = (uint)viewer.GetItemId((int)value); _constructionViewer = _fogViewer; ResetReplayPresentation(); _focusStartingBase = _fogViewer != 0; }; controls.AddChild(viewer);
        _replayTimeline = new HSlider { Name = "ReplayTimeline", MinValue = 0, MaxValue = replay.Info.EndTick, Step = 1, CustomMinimumSize = new(390, 20) };
        _replayTimeline.DragStarted += () => _replayDragging = true;
        _replayTimeline.DragEnded += changed => { _replayDragging = false; if (changed) replay.Seek((long)_replayTimeline.Value); }; box.AddChild(_replayTimeline);
        var seek = new Button { Name = "ReplaySeek" }; seek.Pressed += () => replay.Seek((long)_replayTimeline.Value); box.AddChild(seek);
        _matchText.Bind(() =>
        {
            restart.Text = Loc.Text("replays.from-start");
            step.Text = Loc.Text("replays.1-tick");
            seek.Text = Loc.Text("replays.jump-to-selected-tick");
            viewer.SetItemText(0, Loc.Text("replays.entire-map"));
            for (int i = 1; i < viewer.ItemCount; i++)
                viewer.SetItemText(i, Loc.Text("lobby.player-prefix") + viewer.GetItemId(i));
        });
        _replayGeneration = replay.Generation;
    }
    private void ResetReplayPresentation()
    {
        _eventLog?.Clear();
        _selection.Reset(); ResetQuickSelector(); _panelDirty = true; _panelTick = -1; _visibleProjectsTick = -1;
        _combatEffects?.Clear(); _sprites?.ClearWrecks(); _coastalWater?.Amphibious.Reset();
        ResetBridgeArtwork(); _rtsOverlay?.RadarContacts.Clear(); _fogView?.ResetTimeline();
        _productionPlacement = null; _sitePlacement = null; _armedAction = null; _armedCustom = null;
    }
    private void UpdateReplayControls()
    {
        if (_session?.Replay is not { } replay) return;
        _paused = replay.IsPaused; _playbackSpeed = replay.PlaybackSpeed;
        if (_replayGeneration != replay.Generation) { _replayGeneration = replay.Generation; ResetReplayPresentation(); }
        if (_replayLabel is not null) _replayLabel.Text = Loc.Format("replays.replay", replay.Position, replay.Info!.EndTick, Loc.Text(replay.Status));
        if (_replayPause is not null) _replayPause.Text = replay.IsPaused ? Loc.Text("replays.play") : Loc.Text("network.paused");
        if (_replayTimeline is not null && !_replayDragging && !_replayTimeline.HasFocus()) _replayTimeline.SetValueNoSignal(replay.Position);
    }
    private bool HandleReplayKey(Key key)
    {
        if (_session?.Replay is not { } replay) return false;
        if (key == Key.P) replay.SetPlayback(replay.PlaybackSpeed, !replay.IsPaused);
        else if (key == Key.N) replay.StepOnce();
        else if (key is Key.Equal or Key.Plus or Key.KpAdd or Key.Minus or Key.KpSubtract)
            replay.SetPlayback(Math.Clamp(replay.PlaybackSpeed * (key is Key.Minus or Key.KpSubtract ? .5 : 2), .125, 8), replay.IsPaused);
        else if (key is Key.Space or Key.Escape or Key.F10 or Key.F11 or Key.F12 or Key.F8 or Key.F9) return false;
        return true;
    }
}
