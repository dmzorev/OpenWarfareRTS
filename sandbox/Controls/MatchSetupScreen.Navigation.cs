using OpenWarfareRTS.Godot.Controls;
using System;
using Godot;
using OpenWarfareRTS.Network;

public sealed partial class MatchSetupScreen
{
    private readonly Label _lobbyMessages = new() { Name = "LobbyMessages", AutowrapMode = TextServer.AutowrapMode.WordSmart,
        MaxLinesVisible = 4, VerticalAlignment = VerticalAlignment.Bottom, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
    private readonly LineEdit _lobbyChat = new() { Name = "LobbyChat", MaxLength = 64, PlaceholderText = Loc.Text("menu.lobby-chat-enter-to-send") };
    private readonly OptionButton _joinRole = new() { Name = "JoinRole" };
    private readonly LineEdit _gameName = new() { Text = Loc.Text("menu.openwarfare-rts-match"), MaxLength = 64, PlaceholderText = Loc.Text("menu.game-name"), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    public string NetworkGameName => _gameName.Text.Trim().Length == 0 ? Loc.Text("menu.openwarfare-rts-match") : _gameName.Text.Trim();
    private LanGames? _browser;
    private VBoxContainer _gameRows = null!;
    private Label _gameStatus = null!;
    private double _refreshAt;
    private readonly LineEdit _roomPassword = new() { Name = "CreatePassword", Secret = true, MaxLength = 64, PlaceholderText = Loc.Text("menu.password-optional") };
    private readonly LineEdit _passwordEntry = new() { Name = "JoinPassword", Secret = true, MaxLength = 64, PlaceholderText = Loc.Text("menu.match-password") };
    private readonly ConfirmationDialog _passwordDialog = new() { Name = "JoinPasswordDialog", Title = Loc.Text("menu.join-game"), OkButtonText = Loc.Text("menu.join") };
    private Action? _afterPassword;
    private string _joinPassword = "";
    public string MatchPassword => _joinPassword;
    private readonly LineEdit _mapFilter = new() { Name = "MapFilter", PlaceholderText = Loc.Text("menu.find-a-map") };
    private GridContainer _mapTiles = null!;

    private VBoxContainer Page(string key, string heading)
    {
        var scroll = new ScrollContainer { Name = key + "Page", FollowFocus = true }; _root.AddChild(scroll); scroll.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect, margin: 28);
        var center = new CenterContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill }; scroll.AddChild(center);
        var panel = new PanelContainer { CustomMinimumSize = new(840, 0) }; center.AddChild(panel);
        panel.AddThemeStyleboxOverride("panel", Sandbox.TerminalBox(new("#101712ee"), new("#697657"), 20));
        var box = new VBoxContainer(); box.AddThemeConstantOverride("separation", 14); panel.AddChild(box);
        var top = new HBoxContainer(); box.AddChild(top);
        top.AddChild(Button(Loc.Text("settings.back"), () => Back(key)));
        var label = new Label { Text = heading, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; label.AddThemeFontSizeOverride("font_size", 25); top.AddChild(label);
        top.AddChild(new Label { Text = "OPENWARFARE RTS", Modulate = new("#b5bc93") });
        box.AddChild(new HSeparator()); _pages[key] = scroll; return box;
    }
    private static Button Button(string text, Action pressed, string? name = null)
    {
        var button = new Button { Text = text, CustomMinimumSize = new(0, 36) }; if (name is not null) button.Name = name;
        button.Pressed += pressed; return button;
    }
    private static void Field(VBoxContainer parent, string label, Control control)
    { parent.AddChild(new Label { Text = label, Modulate = new("#b6c2a2") }); parent.AddChild(control); }
    private void ShowPage(string key)
    {
        _page = key;
        UpdateBackground();
        foreach (var pair in _pages) pair.Value.Visible = pair.Key == key;
        if (key == "replays") RefreshReplays();
        if (key == "browser")
        {
            try
            {
                if (IsolatedDirectory is null)
                    _browser ??= new LanGames(DebugLanTitle is null ? StarSessionProfile.Standard : StarSessionProfile.DebugLan);
                BrowseDirectory();
            }
            catch (System.Net.Sockets.SocketException error) { _gameStatus.Text = Loc.Text("menu.search-unavailable") + error.Message; }
        }
    }
    private void Back(string key)
    {
        if (key == "missions") { if (!_busy) ShowPage("campaigns"); return; }
        if (key == "settings" && !HotkeyEditor.ConfirmLeave(() => Back(key))) return;
        if (key == "create") { _pendingBrowserAction = null; _directoryCancellation?.Cancel(); ShowPage("browser"); return; }
        if (key == "maps" || key == "advanced") { ShowPage("lobby"); return; }
        if (key == "lobby") { if (NetworkMode != 0 && (_busy || _networkSession is not null)) { CancelNetwork?.Invoke(); _networkSession = null; _busy = false; } ShowPage(NetworkMode == 0 ? "main" : "browser"); return; }
        if (key == "replays" && _busy) CancelNetwork?.Invoke();
        _pendingBrowserAction = null; _directoryCancellation?.Cancel();
        ShowPage("main");
    }
    private void BuildMain()
    {
        var layer = new MarginContainer { Name = "MainMenu" }; _root.AddChild(layer); layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect, margin: 58);
        var body = new HBoxContainer(); layer.AddChild(body);
        var column = new VBoxContainer { CustomMinimumSize = new(300, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter }; body.AddChild(column);
        column.AddThemeConstantOverride("separation", 9);
        var title = new Label { Text = "OPENWARFARE\nRTS" }; title.AddThemeFontSizeOverride("font_size", 47); column.AddChild(title);
        column.AddChild(new HSeparator());
        if (CampaignPaths.Count > 0)
        {
            column.AddChild(Button(Loc.Text("campaign.heading"), () => ShowPage("campaigns"), "MainCampaigns"));
            BuildCampaigns();
        }
        column.AddChild(Button(Loc.Text("lobby.skirmish"), OpenSkirmish, "MainSkirmish"));
        column.AddChild(Button(Loc.Text("menu.multiplayer"), () => ShowPage("browser"), "MainMultiplayer"));
        column.AddChild(Button(Loc.Text("menu.replays"), () => ShowPage("replays"), "MainReplays"));
        column.AddChild(Button(Loc.Text("settings.open-settings"), () => ShowPage("settings"), "MainSettings"));
        column.AddChild(Button(Loc.Text("menu.quit"), () => GetTree().Quit(), "MainExit"));
        _pages["main"] = layer;
    }
    private void BuildLobby()
    {
        var box = Page("lobby", Loc.Text("menu.lobby"));
        var heading = new HBoxContainer(); box.AddChild(heading); _title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; heading.AddChild(_title); heading.AddChild(_viewers);
        var body = new HBoxContainer(); body.AddThemeConstantOverride("separation", 20); box.AddChild(body);
        box.AddChild(_publicationStatus);
        var left = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; body.AddChild(left);
        left.AddChild(_playerCountRow);
        _playerCountRow.AddChild(new Label { Text = Loc.Text("menu.player-count") });
        _playerCountRow.AddChild(_count);
        left.AddChild(_players);
        var fill = new VBoxContainer { CustomMinimumSize = new(0, 150), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        left.AddChild(fill);
        fill.AddChild(_lobbyMessages);
        fill.AddChild(_lobbyChat);
        _lobbyChat.TextSubmitted += text =>
        {
            if (_networkSession == null || string.IsNullOrWhiteSpace(text)) return;
            try { _networkSession.SendChat(text); _lobbyChat.Clear(); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { _lobbyMessages.Text = Loc.Text(e.Message); }
        };
        left.AddChild(new Label { Text = Loc.Text("menu.team-help"), Modulate = new("#9ba98e") });
        left.AddChild(_aiHint); left.AddChild(_status);
        var right = new VBoxContainer { CustomMinimumSize = new(260, 0) }; body.AddChild(right);
        right.AddChild(_preview);
        _preview.TooltipText = Loc.Text("lobby.click-a-number-to-choose-a");
        _preview.StartSelected += start =>
        {
            int row = _networkSession == null ? 0 : (int)_networkSession.Player - 1;
            if (row >= 0 && row < Capacity && CanEditSeat(row)) SelectStart(row, start);
        };
        _mapButton = Button(Loc.Text("lobby.choose-map"), () => ShowPage("maps"), "ChooseMap"); right.AddChild(_mapButton); right.AddChild(_details);
        Field(right, Loc.Text("lobby.starting-set"), _modes); Field(right, Loc.Text("lobby.map-visibility"), _fog); Field(right, Loc.Text("lobby.game-speed"), _speed);
        right.AddChild(Button(Loc.Text("lobby.advanced-link"), () => ShowPage("advanced"), "AdvancedOptions"));
        box.AddChild(new HSeparator());
        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End }; box.AddChild(footer);
        footer.AddChild(_readyNetwork); footer.AddChild(_startNetwork); footer.AddChild(_launch);
        _launch.AddThemeStyleboxOverride("normal", Sandbox.TerminalBox(new("#423b24"), new("#bdac73"), 9));
        _advanced = Page("advanced", Loc.Text("lobby.match-settings"));
        _advanced.AddChild(_coloredRadar);
        _radarStyle = OpenWarfareRTS.Godot.Controls.MatchMenu.AddRadarStyle(_advanced,
            OpenWarfareRTS.Core.Visibility.ContactDisplayStyle.BuildingModels, _ => Changed());
        Field(_advanced, Loc.Text("lobby.network-input-buffer-ticks"), _delay);
        _advanced.AddChild(new Label { Text = Loc.Text("lobby.a-larger-buffer-improves-stability-but"), Modulate = new("#9ba98e") });
        _advanced.AddChild(Button(Loc.Text("lobby.return-to-lobby"), () => ShowPage("lobby")));
    }
    private void BuildBrowser()
    {
        LoadSources();
        var box = Page("browser", Loc.Text("network.multiplayer"));
        var address = new HBoxContainer(); box.AddChild(address); address.AddChild(_source);
        address.AddChild(Button(Loc.Text("network.connect"), BrowseDirectory, "ConnectSource"));
        _source.TextSubmitted += _ => BrowseDirectory();
        box.AddChild(_directoryStatus);
        var scroll = new ScrollContainer { CustomMinimumSize = new(0, 220) }; box.AddChild(scroll);
        _gameRows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; scroll.AddChild(_gameRows);
        _gameStatus = new Label { Modulate = new("#b5bc93") }; box.AddChild(_gameStatus);
        var actions = new HBoxContainer(); box.AddChild(actions);
        actions.AddChild(Button(Loc.Text("network.refresh"), BrowseDirectory, "RefreshGames"));
        if (IsolatedDirectory is null) actions.AddChild(Button(Loc.Text("network.find-lan-games"), FindLocalGames, "FindLan"));
        actions.AddChild(Button(Loc.Text("network.host-game"), () => { _roomPassword.Clear(); ShowPage("create"); }, "CreateGame"));

        var create = Page("create", Loc.Text("network.host-game")); Field(create, Loc.Text("network.name"), _gameName);
        if (DebugLanTitle is { } title) { _gameName.Text = title; _gameName.Editable = false; }
        Field(create, Loc.Text("network.password"), _roomPassword); create.AddChild(Button(Loc.Text("network.create"), CreateNetworkGame, "ConfirmCreate"));
        _root.AddChild(_passwordDialog); _passwordDialog.AddChild(_passwordEntry);
        _passwordDialog.Confirmed += () => { _joinPassword = _passwordEntry.Text; _passwordEntry.Clear(); var action = _afterPassword; _afterPassword = null; action?.Invoke(); };
        _passwordDialog.Canceled += () => { _afterPassword = null; _passwordEntry.Clear(); };
    }
    private string? _rematchSettings;

    internal void OpenRematch(string? settings)
    {
        _rematchSettings = settings;
        ShowPage(settings == null ? "browser" : "create");
    }

    private void BeginNetworkLobby(bool host)
    {
        _network.Select(host ? 1 : 2); _busy = false; _networkSession = null; _shownState = null; _lastSettings = "";
        if (host)
        {
            _address.Text = DebugLanBind ?? (IsolatedDirectory is null ? "0.0.0.0" : "127.0.0.1");
            NetworkCapacity = MapScenario.MaximumPlayers;
        }
        ConfigureLobby();
        if (host && _rematchSettings != null) ApplyOptions(_rematchSettings);
        _rematchSettings = null;
        ShowPage("lobby");
        LaunchMatch();
    }
    private void EnterLobby(string address, int port, string pin, uint player, int capacity)
    {
        _pendingBrowserAction = null; _directoryCancellation?.Cancel();
        NetworkCapacity = capacity;
        RequestSeat = player != 0;
        _address.Text = address; _port.Value = port; _pin.Text = pin; _joinRole.Select(player == 0 ? 1 : 0);
        if (player != 0) _networkPlayer.Value = player;
        BeginNetworkLobby(false);
    }
    private void AddGameRow(string title, string map, int players, int open, int spectators, bool locked, string status,
        bool joinable, bool watchable, Action<bool> enter, string? joinName = null, string? watchName = null)
    {
        var row = new HBoxContainer(); _gameRows.AddChild(row);
        string mapName = _mapChoices.FirstOrDefault(m => m.Map.Id == map).Title ?? map;
        row.AddChild(new Label { Text = Loc.Format("network.match-summary", title, (locked ? Loc.Text("network.password-suffix") : ""), mapName, status, players, Math.Max(0, open), spectators),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        void Join(bool watch)
        {
            if (!locked) { _joinPassword = ""; enter(watch); return; }
            _afterPassword = () => enter(watch); _passwordEntry.Clear(); _passwordDialog.PopupCentered(new(330, 110)); _passwordEntry.GrabFocus();
        }
        var join = Button(Loc.Text("menu.join"), () => Join(false), joinName); join.Disabled = !joinable || open <= 0; row.AddChild(join);
        var watch = Button(Loc.Text("network.watch"), () => Join(true), watchName); watch.Disabled = !watchable; row.AddChild(watch);
    }
    private static string PhaseLabel(MatchPhase phase) => phase switch { MatchPhase.Lobby => Loc.Text("network.in-lobby"), MatchPhase.Paused => Loc.Text("network.paused"), _ => Loc.Text("network.in-progress") };
    private void RefreshGames()
    {
        foreach (var child in _gameRows.GetChildren()) { _gameRows.RemoveChild(child); child.QueueFree(); }
        if (_browser is not null) LocalRegistry?.Remember(_browser.Entries);
        AddDirectoryGames();
        var listed = _results.SelectMany(r => r.Games).Where(m => m.Expires > DateTimeOffset.UtcNow).Select(m => m.Game.Match).ToHashSet();
        var fromAddress = _results.SelectMany(r => r.LiveEntries).Select(e => e.Game).ToArray();
        var lan = fromAddress.Concat(_nearby.SelectMany(r => r.LiveEntries).Select(e => e.Game)).Concat(_browser?.Games ?? []).Concat(LocalRegistry?.LocalGames ?? [])
            .DistinctBy(g => (g.Fingerprint, g.Port)).Where(g => !listed.Contains(g.Match));
        foreach (var game in lan)
        {
            if (DebugLanTitle is { } title && game.Title != title) continue;
            int protocol = DebugLanTitle is null ? StarSession.ProtocolVersion : StarSession.DebugLanProtocolVersion;
            bool compatible = MatchSetupOptions.SupportsSeatCount(game.Capacity) && game.Protocol == protocol &&
                (game.Rules is null || game.Rules == MatchDocument.Rules) && (game.Content is null || game.Content == _directoryContent);
            AddGameRow(game.Title, game.Map, game.Players, game.OpenSlots, game.Spectators, game.PasswordRequired, compatible ? PhaseLabel(game.Phase) : Loc.Text("network.incompatible-game-or-content-version"),
                compatible && game.Phase == MatchPhase.Lobby, compatible && game.Spectators < 8 && game.Phase is MatchPhase.Lobby or MatchPhase.Paused, watch => {
                    SelectedEndpoints = null;
                    EnterLobby(game.Address, game.Port, game.Fingerprint, watch ? 0u : 2u, game.Capacity);
                }, fromAddress.Contains(game) ? "AddressJoin" : "LanJoin", "LanWatch");
        }
        int count = _gameRows.GetChildCount();
        var idle = _browser?.IdlePeers ?? [];
        _gameStatus.Text = count > 0 ? Loc.Format("network.games-found", count) : idle.Length == 0 ? Loc.Text("network.no-games-yet") : Loc.Format("network.clients-online-no-games", string.Join(", ", idle.Take(4)));
    }
    private void BuildMaps()
    {
        var box = Page("maps", Loc.Text("maps.select-map")); box.AddChild(_mapFilter); _mapTiles = new GridContainer { Columns = 3 }; _mapTiles.AddThemeConstantOverride("h_separation", 16); _mapTiles.AddThemeConstantOverride("v_separation", 14); box.AddChild(_mapTiles);
        _mapFilter.TextChanged += _ => PopulateMaps(); PopulateMaps();
    }
    private void PopulateMaps()
    {
        foreach (var child in _mapTiles.GetChildren()) { _mapTiles.RemoveChild(child); child.QueueFree(); }
        for (int i = 0; i < _mapChoices.Length; i++)
        {
            int index = i; var map = _mapChoices[i]; if (!(map.Title + " " + map.Description).Contains(_mapFilter.Text, StringComparison.OrdinalIgnoreCase)) continue;
            var panel = new PanelContainer { CustomMinimumSize = new(310, 0) }; panel.AddThemeStyleboxOverride("panel", Sandbox.TerminalBox(new("#172018"), new("#647453"), 9)); _mapTiles.AddChild(panel);
            var tile = new VBoxContainer(); panel.AddChild(tile);
            var preview = new MatchSetupPreview { CustomMinimumSize = new(280, 180), MouseFilter = Control.MouseFilterEnum.Ignore }; tile.AddChild(preview); preview.SetMap(map.Map, _terrain);
            tile.AddChild(new Label { Text = Loc.Format("maps.starts", map.Title, map.Map.Slots.Count, map.Map.Grid.Width, map.Map.Grid.Height) });
            tile.AddChild(new Label { Text = map.Description, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new(260, 48) });
            var select = Button(Loc.Text("maps.select"), () => { if (!Editable) return; _maps.Select(index); _maps.EmitSignal(OptionButton.SignalName.ItemSelected, index); ShowPage("lobby"); }, "SelectMap" + index); select.Disabled = !Editable || _networkSession?.State.Slots.Any(s => s.Connected && s.Player > map.Map.Slots.Count) == true; tile.AddChild(select);
        }
    }
    private void BuildSettings(Action<VBoxContainer> buildSettings)
    {
        var box = Page("settings", Loc.Text("settings.open-settings"));
        buildSettings(box);
        _fogStyle = box.FindChild("FogStyle", owned: false) as OptionButton;
    }
    public override void _Process(double delta)
    {
        if (_page == "browser" && !_working && _results.Length != 0 && (_directoryRefresh -= delta) <= 0) BrowseDirectory();
        if (_mapTiles is not null) _mapTiles.Columns = GetViewport().GetVisibleRect().Size.X < 1100 ? 2 : 3;
        if (_page == "browser" && (_refreshAt -= delta) <= 0) { _refreshAt = 1; RefreshGames(); }
    }
    public override void _ExitTree() { _pendingBrowserAction = null; _directoryCancellation?.Cancel(); _browser?.Dispose(); }
}
