using System;
using System.IO;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private bool _networkVerifyReconnect, _networkBreakRequested, _networkReconnectAttempted, _networkReconnectConfirmed;
    private long _networkRejoinedTick = -1;
    private void VerifyReconnectButton(Button button)
    {
        if (!_verifyNetwork || !_networkVerifyReconnect || _networkVerifyRole != "join" || _networkReconnectAttempted) return;
        if (_matchSetup is not null) throw new InvalidOperationException("Reconnect did not use the in-game failure screen.");
        _networkReconnectAttempted = true; GD.Print("OPENRTS_NETWORK_RECONNECT_BUTTON:pressed");
        button.CallDeferred(GodotObject.MethodName.EmitSignal, Button.SignalName.Pressed);
    }
    private bool _verifyNetwork;
    private string? _networkVerifyDirectoryUrl, _networkVerifyLan;
    private string? _networkSmokeOutput, _networkSmokePassword;
    private string? _networkDebugLanRun, _networkDebugLanBind;
    private string? NetworkDebugLanTitle => _networkDebugLanRun is { } run ? "Warfare smoke " + run : null;
    private EntityId _networkSmokeProducer;
    private bool _networkSmokeApplied, _networkSmokeJoined;
    private System.Threading.Tasks.Task? _directoryCapacityFixtures;

    private void ValidateNetworkSmoke()
    {
        if (_networkSmokeOutput is null)
        {
            if (_networkDebugLanRun is not null || _networkDebugLanBind is not null)
                throw new ArgumentException("Debug LAN requires --debug-network-smoke.");
            return;
        }
        if (!_verifyNetwork || _networkVerifyRole is not ("host" or "join") ||
            _networkVerifyNet3 || _networkVerifyReconnect || _networkVerifySpectators != 0 ||
            !Path.IsPathFullyQualified(_networkSmokeOutput) || !Directory.Exists(_networkSmokeOutput))
            throw new ArgumentException("Debug network smoke requires a host or join role and an existing absolute artifact directory.");
        if (_networkDebugLanRun is not null)
        {
            if (!Guid.TryParseExact(_networkDebugLanRun, "N", out _) || _networkVerifyLan != "auto" ||
                _networkVerifyDirectoryUrl is not null || (_networkVerifyRole == "host") != (_networkDebugLanBind is not null))
                throw new ArgumentException("Debug LAN requires a run ID, broadcast search and an explicit host bind address.");
        }
        else if (_networkVerifyLan is not null || _networkDebugLanBind is not null ||
            !Uri.TryCreate(_networkVerifyDirectoryUrl, UriKind.Absolute, out var url) ||
            url.Scheme != "http" || url.Host != "127.0.0.1" || url.AbsolutePath != "/" ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new ArgumentException("Debug directory smoke requires a local HTTP directory.");
        _networkSmokePassword = System.Environment.GetEnvironmentVariable("OPENRTS_NETWORK_SMOKE_PASSWORD");
        if (_networkSmokePassword is not { Length: >= 24 and <= 64 } || _networkSmokePassword.Any(char.IsControl))
            throw new ArgumentException("Debug network smoke requires a password from the launcher.");
    }

    private void ReportNetworkSmoke(string stage, object details) => GD.Print("OPENRTS_NETWORK_SMOKE:" +
        System.Text.Json.JsonSerializer.Serialize(new { stage, details }));

    private void ObserveNetworkSmoke(WorldEvent value)
    {
        if (_networkSmokeProducer == default || _networkSmokeApplied || value.Kind != WorldEventKind.TaskAdded ||
            value.Entity != _networkSmokeProducer) return;
        _networkSmokeApplied = true;
        ReportNetworkSmoke("command_applied", new { player = _session!.Network!.Player, tick = value.Tick });
    }

    private void VerifyDirectoryCapacities(OpenWarfareRTS.Network.StarSession network)
    {
        if (_networkSmokeOutput is not null || _networkVerifyDirectoryUrl is null || !network.IsHost ||
            _publications.FirstOrDefault().Publication?.Status.StartsWith("Игра опубликована", StringComparison.Ordinal) != true) return;
        _directoryCapacityFixtures ??= Publish();
        if (_directoryCapacityFixtures.IsFaulted) { GD.PushError(_directoryCapacityFixtures.Exception!.ToString()); GetTree().Quit(1); }
        async System.Threading.Tasks.Task Publish()
        {
            await _publications[0].Client.RegisterAsync(new(Guid.NewGuid(), 1, OpenWarfareRTS.Network.StarSession.ProtocolVersion, 2,
                network.Descriptor.Rules, network.Descriptor.ContentHash, "Capacity fixture 2", MatchDocument.Read(network.LobbySettings).Options.Map,
                network.Fingerprint, OpenWarfareRTS.Network.MatchPhase.Lobby, [2], 1, 0, [new(OpenWarfareRTS.Network.MatchEndpointKind.Direct, "127.0.0.1", _networkPort)]));
        }
    }
    private bool _networkVerifyNet3, _networkVerifyPaused, _networkPauseRequested;
    private ulong _networkPauseBegan;
    private long _networkReadyRevision;
    private long _networkPauseTick;
    private readonly System.Collections.Generic.HashSet<uint> _networkPauseSeen = new();
    private readonly System.Collections.Generic.HashSet<uint> _networkMenuSeen = new();
    private int _networkVerifySpectators, _networkVerifyUiDelay;
    private ulong? _networkVerifyUiUntil;
    private bool _networkVerifyIssued, _networkVerifyMenu, _networkVerifyMenuClosed, _networkVerifyLeaving;
    private System.Threading.Tasks.Task? _networkCapture;
    private long _networkInputTick, _networkMenuTick;
    private string _networkVerifyRole = "", _networkVerifyPinFile = "";
    private string? _networkVerifyMapPath, _networkVerifyMapId;
    private int _networkVerifyPort = 17771;
    private double _networkVerifyElapsed;
    private bool _lobbyChatSent, _mapPingSent;
    private long _verifiedRosterRevision;
    private bool VerifyLobbyNames(OpenWarfareRTS.Network.StarSession network)
    {
        if (!network.State.Slots[1].Connected) return false;
        string Read(string id) => ((Label)_matchSetup!.FindChild(id, owned: false)).Text;
        if (_verifiedRosterRevision != network.State.Revision)
        {
            _verifiedRosterRevision = network.State.Revision;
            GD.Print($"OPENRTS_LOBBY_NAMES:{Read("PlayerLabel1")}/{Read("PlayerLabel2")} revision {_verifiedRosterRevision}");
        }
        if (Read("PlayerLabel1") != "Север" || Read("PlayerLabel2") != "Юг") return false;
        if (!_lobbyChatSent)
        {
            var field = (LineEdit)_matchSetup!.FindChild("LobbyChat", owned: false);
            field.EmitSignal(LineEdit.SignalName.TextSubmitted, network.IsHost ? "Привет" : "На связи");
            _lobbyChatSent = true;
            GD.Print("OPENRTS_LOBBY_CHAT:sent");
        }
        string messages = Read("LobbyMessages");
        return messages.Contains("Север: Привет") && messages.Contains("Юг: На связи");
    }

    private long _choiceRevision = -1;
    private ulong _choiceSentAt;
    private bool VerifyGuestChoices(OpenWarfareRTS.Network.StarSession network)
    {
        // A settings frame can arrive before the matching revision. Retry only a still-unmet choice.
        long revision = network.State.Revision;
        if (_choiceRevision == revision && Time.GetTicksMsec() - _choiceSentAt < 1000) return false;
        OptionButton Field(string name) => (OptionButton)_matchSetup!.FindChild(name, owned: false);
        foreach (var field in new[] { "Faction", "Team", "Color", "Start" })
            CheckSkirmish(Field(field + "1").Disabled && !Field(field + "2").Disabled, "Guest permissions for " + field);
        foreach (var (name, value) in new[] { ("Faction2", 0), ("Team2", 2), ("Color2", 6), ("Start2", 0) })
        {
            var option = Field(name);
            if (option.Selected == value) continue;
            _choiceRevision = revision;
            _choiceSentAt = Time.GetTicksMsec();
            GD.Print($"OPENRTS_LOBBY_CHOICE:{name}={value} revision {revision}");
            if (name == "Start2")
            {
                var preview = (MatchSetupPreview)_matchSetup!.FindChild("SelectedMap", owned: false);
                using var click = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = preview.StartCenter(value) };
                preview._GuiInput(click);
            }
            else
            {
                option.Select(value);
                option.EmitSignal(OptionButton.SignalName.ItemSelected, value);
            }
            return false;
        }
        CheckSkirmish(Field("Start1").Selected == 1, "Guest did not exchange positions with the host.");
        return true;
    }

    private void SelectNetworkVerificationMatch()
    {
        void Choose(string name, int value)
        {
            var button = (OptionButton)_matchSetup!.FindChild(name, owned: false);
            button.Select(value); button.EmitSignal(OptionButton.SignalName.ItemSelected, value);
        }
        if (_networkVerifyLan != null && _networkDebugLanRun is null)
        {
            var field = (LineEdit)_matchSetup!.FindChild("PlayerName", owned: false);
            field.Text = _networkVerifyRole == "host" ? "Север" : "Юг";
            field.EmitSignal(LineEdit.SignalName.TextSubmitted, field.Text);
        }
        Choose("NetworkMode", _networkVerifyRole == "host" ? 1 : 2);
        if (_networkVerifyMapId is { } mapId && _networkVerifyRole == "host")
        {
            Choose("Maps", Array.IndexOf(_setupMaps.Keys.ToArray(), mapId));
            Choose("Modes", Array.IndexOf(_setupSets.Keys.ToArray(), "infantry"));
        }
        else if (_networkVerifyNet3 && _networkVerifyRole == "host")
            Choose("Maps", Array.IndexOf(_setupMaps.Keys.ToArray(), "crossroads"));
        Choose("PlayerCount", _networkVerifyNet3 && _networkVerifyRole == "host" ? 3 : 1);
        ((SpinBox)_matchSetup!.FindChild("NetworkPlayer", owned: false)).Value = _networkVerifyRole == "join3" ? 3 : 2;
        if (_networkVerifyRole == "watch") Choose("JoinRole", 1);
        if (_networkVerifyNet3 && _networkVerifyRole == "host") ((SpinBox)_matchSetup.FindChild("NetworkAi", owned: false)).Value = 1;
        ((SpinBox)_matchSetup!.FindChild("NetworkPort", owned: false)).Value = _networkVerifyPort;
        if (_networkVerifyLan is not null)
        {
            ((Button)_matchSetup.FindChild("MainMultiplayer", owned: false)).EmitSignal(Button.SignalName.Pressed);
            if (_networkVerifyRole == "host")
            {
                ((Button)_matchSetup.FindChild("CreateGame", owned: false)).EmitSignal(Button.SignalName.Pressed);
                if (_networkDebugLanRun is null) Choose("Team1", 2);
                ((LineEdit)_matchSetup.FindChild("CreatePassword", owned: false)).Text = _networkSmokePassword ?? "verify-lan";
                ((Button)_matchSetup.FindChild("ConfirmCreate", owned: false)).EmitSignal(Button.SignalName.Pressed);
            }
            else _ = VerifyLanJoin();
            return;
        }
        if (_networkVerifyDirectoryUrl is not null)
        {
            ((LineEdit)_matchSetup.FindChild("ServerAddress", owned: false)).Text = _networkVerifyDirectoryUrl;
            if (_networkVerifyRole == "host")
            {
                ((Button)_matchSetup.FindChild("CreateGame", owned: false)).EmitSignal(Button.SignalName.Pressed);
                if (_networkSmokePassword is { } password)
                    ((LineEdit)_matchSetup.FindChild("CreatePassword", owned: false)).Text = password;
                ((Button)_matchSetup.FindChild("ConfirmCreate", owned: false)).EmitSignal(Button.SignalName.Pressed);
            }
            else _ = VerifyDirectoryJoin();
            return;
        }
        if (_networkVerifyRole != "host")
            ((LineEdit)_matchSetup.FindChild("NetworkPin", owned: false)).Text = File.ReadAllText(_networkVerifyPinFile).Trim();
        ((Button)_matchSetup.FindChild("Launch", owned: false)).EmitSignal(Button.SignalName.Pressed);
        if (_session?.Network is { } session && _networkVerifyRole == "host")
            File.WriteAllText(_networkVerifyPinFile, session.Fingerprint);
    }
    private async System.Threading.Tasks.Task VerifyLanJoin()
    {
        try
        {
            var screen = _matchSetup!;
            bool broadcast = _networkVerifyLan == "auto";
            if (!broadcast) ((LineEdit)screen.FindChild("ServerAddress", owned: false)).Text = _networkVerifyLan;
            ((Button)screen.FindChild(broadcast ? "FindLan" : "ConnectSource", owned: false)).EmitSignal(Button.SignalName.Pressed);
            string join = broadcast ? "LanJoin" : "AddressJoin";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (screen.FindChild(join, owned: false) is not Button { Disabled: false })
            {
                if (clock.Elapsed.TotalSeconds > 20) throw new TimeoutException("Не найден матч по адресу.");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            if (_networkDebugLanRun is not null) ReportNetworkSmoke("listed", new { source = "lan", title = NetworkDebugLanTitle });
            ((Button)screen.FindChild(join, owned: false)).EmitSignal(Button.SignalName.Pressed);
            var dialog = (ConfirmationDialog)screen.FindChild("JoinPasswordDialog", owned: false);
            if (!dialog.Visible) throw new InvalidOperationException("Не запрошен пароль.");
            ((LineEdit)screen.FindChild("JoinPassword", owned: false)).Text = _networkSmokePassword ?? "verify-lan";
            dialog.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
            GD.Print("OPENRTS_LAN_JOIN:" + screen.NetworkAddress);
            if (_networkDebugLanRun is not null) ReportNetworkSmoke("join_requested", new { port = screen.NetworkPort, address = screen.NetworkAddress });
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    private async System.Threading.Tasks.Task VerifyDirectoryJoin()
    {
        try
        {
            ((Button)_matchSetup!.FindChild("MainMultiplayer", owned: false)).EmitSignal(Button.SignalName.Pressed);
            ((Button)_matchSetup.FindChild("RefreshGames", owned: false)).EmitSignal(Button.SignalName.Pressed);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (clock.Elapsed.TotalSeconds > 20) throw new TimeoutException("Directory UI did not list the hosted game.");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (_networkSmokeOutput is null)
                {
                    var unsupported = new[] { "DirectoryUnsupportedJoin2", "DirectoryUnsupportedWatch2" }
                        .Select(name => _matchSetup.FindChild(name, owned: false) as Button).ToArray();
                    if (unsupported.Any(b => b is null)) continue;
                    if (unsupported.Any(b => !b!.Disabled)) throw new InvalidOperationException("Unsupported lobby capacity can be joined or watched.");
                }
                if (_matchSetup.FindChild("DirectoryJoinMatch", owned: false) is Button { Disabled: false } join)
                {
                    if (_networkSmokeOutput is null) GD.Print("OPENRTS_DIRECTORY_CAPACITY:2 disabled, 8 enabled");
                    else ReportNetworkSmoke("listed", new { source = _networkVerifyDirectoryUrl });
                    if (_capturePath is not null && DisplayServer.GetName() != "headless")
                    {
                        await CaptureNetworkFrame(_capturePath + ".directory.png");
                        join = (Button)_matchSetup.FindChild("DirectoryJoinMatch", owned: false);
                    }
                    join.EmitSignal(Button.SignalName.Pressed);
                    if (_networkSmokePassword is { } password)
                    {
                        var dialog = (ConfirmationDialog)_matchSetup.FindChild("JoinPasswordDialog", owned: false);
                        if (!dialog.Visible) throw new InvalidOperationException("The debug lobby did not request its run password.");
                        ((LineEdit)_matchSetup.FindChild("JoinPassword", owned: false)).Text = password;
                        dialog.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
                        ReportNetworkSmoke("join_requested", new { port = _matchSetup.NetworkPort });
                    }
                    GD.Print("OPENRTS_DIRECTORY_UI_JOIN:requested"); return;
                }
            }
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
    private void VerifyMatchChat(string text, bool allies = false)
    {
        void Press(Key code, bool shift = false)
        {
            using var key = new InputEventKey { Keycode = code, Pressed = true, ShiftPressed = shift };
            GetViewport().PushInput(key, true);
            key.Pressed = false;
            GetViewport().PushInput(key, true);
        }
        var input = (LineEdit)FindChild("MatchChatInput", owned: false);
        Press(Key.Enter);
        CheckSkirmish(input.HasFocus() && !_matchMenu!.Visible, "Enter did not open match chat.");
        Press(Key.Escape);
        CheckSkirmish(!input.IsVisibleInTree() && !_matchMenu!.Visible, "Esc did not cancel match chat.");
        Press(Key.Enter, shift: allies);
        input.Text = text;
        Press(Key.Enter);
        CheckSkirmish(!input.IsVisibleInTree(), "Chat submission failed.");
    }

    private void VerifyNetworkFrame(FrameExchange.FrameLease frame)
    {
        if (!_verifyNetwork) return;
        _networkVerifyUiUntil ??= Time.GetTicksMsec() + (ulong)_networkVerifyUiDelay;
        if (Time.GetTicksMsec() < _networkVerifyUiUntil.Value) return;
        var network = _session!.Network!;
        if (!_networkVerifyIssued && frame.Tick >= 2)
        {
            if (network.Player == 0)
            {
                if (Controls(1) || Controls(2)) throw new InvalidOperationException("Spectator can issue commands.");
                _networkInputTick = frame.Tick; _networkVerifyIssued = true; GD.Print("OPENRTS_NETWORK_INPUT:0");
            }
            else
            {
            if (Controls(network.Player == 1 ? 2u : 1u) || !Controls(network.Player) || CommandOwner != network.Player)
                throw new InvalidOperationException("Network ownership is not bound to local player.");
            var actor = frame.Poses.ToArray().First(p => p.Presentation.Owner == network.Player);
            _session.Submit(CommandKind.SetRally, actor.Current, actor.Id);
            _session.Submit(CommandKind.Stop, entity: actor.Id);
            var producer = frame.Poses.ToArray().FirstOrDefault(p => p.Presentation.Owner == network.Player && _catalog!.Units[p.UnitType].Products.Count > 0);
            if (_networkSmokeOutput is not null)
            {
                if (producer.Id == default) throw new InvalidOperationException("The smoke-test player has no producer.");
                _networkSmokeProducer = producer.Id;
                ReportNetworkSmoke("playing", new { match = network.State.Match, player = network.Player, tick = frame.Tick });
            }
            if (producer.Id.Value != 0)
                _session.Submit(CommandKind.EnqueueTask, entity: producer.Id, action: _catalog!.Units[producer.UnitType].Products[0].Id);
            _networkInputTick = frame.Tick;
            // Exercise the real panel with the local base selected.
            _selected = actor.Id; RefreshSelection(); UpdateCommandPanel(frame);
            _networkVerifyIssued = true;
            if (_networkVerifyLan != null && _networkDebugLanRun is null) VerifyMatchChat(network.IsHost ? "К мосту" : "На месте", network.IsHost);
            GD.Print($"OPENRTS_NETWORK_INPUT:{network.Player}");
            }
        }
        if (!_networkVerifyMenu && frame.Tick >= _networkInputTick + 4 && (_networkSmokeOutput is null || _networkSmokeApplied))
        {
            if (_networkVerifyLan != null && _networkDebugLanRun is null)
            {
                string messages = ((Label)FindChild("MatchMessages", owned: false)).Text;
                if (!messages.Contains("[Союзники] Север: К мосту") || !messages.Contains("Юг: На месте")) return;
                if (network.IsHost && !_mapPingSent)
                {
                    using var click = new InputEventMouseButton { ButtonIndex = MouseButton.Left, AltPressed = true,
                        Pressed = true, Position = _minimap!.Size / 2 };
                    _minimap._GuiInput(click);
                    _mapPingSent = true;
                }
                var sound = (AudioStreamPlayer)FindChild("MatchAnnouncement", owned: false);
                if (sound.Stream == null) return;
                CheckSkirmish(sound.Stream.GetLength() > 0.25 &&
                    ((Control)FindChild("WorldPings", owned: false)).Visible &&
                    ((Control)FindChild("MinimapPings", owned: false)).Visible, "Missing allied ping on map or minimap.");
                var row = (Button)FindChild("MatchEvent0", owned: false);
                CheckSkirmish(row.IsVisibleInTree() && row.Text.Contains(network.IsHost ? "Ваша метка" : "Метка союзника · Север"),
                    "Map ping missing from event history.");
                GD.Print("OPENRTS_MAP_PING:passed");
                GD.Print("OPENRTS_MATCH_CHAT:passed");
            }
            ToggleMatchMenu(); _networkVerifyMenu = true; _networkMenuTick = frame.Tick;
        }
        if (_networkVerifyMenu && _matchMenu!.Visible && frame.Tick >= _networkMenuTick + 4)
        {
            if (_capturePath is not null && DisplayServer.GetName() != "headless")
            {
                _networkCapture ??= CaptureNetworkFrame(_capturePath);
                if (!_networkCapture.IsCompleted) return;
                _networkCapture.GetAwaiter().GetResult();
            }
            _networkVerifyMenuClosed = true;
            ToggleMatchMenu(); // local menu must not stop synchronized time
            GD.Print($"OPENRTS_NETWORK_MENU:{frame.Tick}");
            network.SendChat("verify-menu-seen");
        }
        if (_networkVerifyNet3 && _networkVerifyMenuClosed)
        {
            if (network.IsHost && !_networkPauseRequested && _networkMenuSeen.Count == 3 + _networkVerifySpectators) { network.Pause(true); _networkPauseRequested = true; }
            if (network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Paused)
            {
                if (frame.Tick != network.State.Tick) throw new InvalidOperationException("Paused frame/control tick differs.");
                if (!_networkVerifyPaused)
                {
                    _networkVerifyPaused = true; _networkPauseBegan = Time.GetTicksMsec(); _networkPauseTick = frame.Tick;
                    network.SendChat("verify-pause-seen");
                    GD.Print($"OPENRTS_NETWORK_PAUSE:{frame.Tick}");
                }
                if (network.IsHost && _networkPauseSeen.Count == 3 + _networkVerifySpectators && Time.GetTicksMsec() - _networkPauseBegan >= 500) network.Pause(false);
            }
        }
        if (_networkVerifyReconnect)
        {
            if (!network.IsHost && !_networkBreakRequested && frame.Tick >= _networkInputTick + 12)
            { _networkBreakRequested = true; GD.Print("OPENRTS_NETWORK_BREAK:requested"); }
            if (network.IsHost && network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Paused && network.State.Slots[1].Connected) network.Pause(false);
            if (!network.IsHost && _networkReconnectAttempted && !_networkReconnectConfirmed && network.ResumeCredential?.Epoch > 1 &&
                network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Playing && frame.Tick > network.State.Tick)
            {
                _networkReconnectConfirmed = true; VerifyMatchChat("verify-rejoined");
                GD.Print("OPENRTS_NETWORK_REJOIN:" + network.ResumeCredential.Epoch);
            }
            if (_networkReconnectConfirmed && _networkRejoinedTick < 0) _networkRejoinedTick = frame.Tick;
        }
        if (!_networkVerifyLeaving && _networkVerifyMenuClosed && _networkMenuSeen.Count == (_networkVerifyNet3 ? 3 : 2) + _networkVerifySpectators && (!_networkVerifyReconnect || _networkRejoinedTick >= 0 && frame.Tick >= _networkRejoinedTick + 8) && (!_networkVerifyNet3 || _networkVerifyPaused &&
            network.State.Phase == OpenWarfareRTS.Network.MatchPhase.Playing && frame.Tick >= _networkPauseTick + 4) &&
            frame.Tick >= _networkInputTick + (_networkVerifyNet3 ? 30 : 16))
        {
            _networkVerifyLeaving = true;
            if (_networkVerifyRole == "host")
            {
                if (_networkVerifyReconnect)
                {
                    foreach (string action in new[] { "MatchAction", "ConfirmSurrender" })
                    {
                        if (FindChild(action, owned: false) is not Button button || !button.IsVisibleInTree())
                            throw new InvalidOperationException("Missing surrender control " + action);
                        button.EmitSignal(Button.SignalName.Pressed);
                    }
                }
                else network.Stop();
            }
        }
        if (network.Completion.IsCompletedSuccessfully)
        {
            if (_networkVerifyReconnect)
            {
                if (frame.Match?.Outcome == null && frame.Tick < network.Completion.Result.Tick) return;
                if (frame.Match?.Outcome is not { Reason: "surrender", WinningPlayer: 2 } ||
                    frame.Match.Statistics?.Players[0].Surrendered != true ||
                    FindChild("MatchStatistics", owned: false) == null)
                    throw new InvalidOperationException("Final match screen missing after reconnect.");
                GD.Print("OPENRTS_SURRENDER:passed");
            }
            if (_networkVerifyMapId is not null && _mapMatch?.Map.Id != _networkVerifyMapId)
                throw new InvalidOperationException("Verification did not play the requested map.");
            if (network.Latencies.Count == 0 || _networkLabel?.Text.Contains("RTT", StringComparison.Ordinal) != true)
                throw new InvalidOperationException("Measured RTT did not reach the native status label.");
            using var log = File.OpenRead(network.JournalPath);
            var replay = OpenWarfareRTS.Network.StarJournal.Replay(log, network.Descriptor, () => BindLobby(_networkDocument!).CreateWorld(_workers));
            if (replay != network.Completion.Result) throw new InvalidOperationException("Godot match replay differs.");
            if (_networkSmokeOutput is not null)
                ReportNetworkSmoke("finished", new { match = network.State.Match, player = network.Player, tick = replay.Tick, hash = replay.StateHash, map = _mapMatch!.Map.Id });
            GD.Print("OPENRTS_NETWORK_JOURNAL:" + network.JournalPath);
            GD.Print($"OPENRTS_NETWORK_MAP:{_mapMatch!.Map.Id}:{_mapMatch.Map.GameplayFingerprint}");
            GD.Print("OPENRTS_NETWORK_PASS:" + network.Completion.Result.StateHash);
            _verificationDone = true; GetTree().Quit();
        }
    }
    private async System.Threading.Tasks.Task CaptureNetworkFrame(string path)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        DisplayServer.WindowMoveToForeground();
        RenderingServer.ForceDraw(false);
        using var image = GetViewport().GetTexture().GetImage();
        if (image.SavePng(path) != Error.Ok) throw new IOException("Network screenshot failed.");
    }

}
