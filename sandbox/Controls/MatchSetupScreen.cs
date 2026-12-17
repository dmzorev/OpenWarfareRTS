using OpenWarfareRTS.Godot.Controls;
using System;
using System.Collections.Generic;
using Godot;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Network;

public sealed partial class MatchSetupScreen : CanvasLayer
{
    public LobbySettings Lobby { get; init; } = new();
    private readonly List<OptionButton> _factions = [];
    public event Action? CancelNetwork;
    public event Action<string>? ConfigurationChanged;
    public event Action? Launch;
    private Func<GameMap, StartingSet, MatchSeat, MatchSeat, string?> _localAiUnavailable = null!;
    private readonly string?[] _aiUnavailable = new string?[MapScenario.MaximumPlayers];
    private readonly Label _aiHint = new() { Name = "AiHint", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private int _localTickRate;
    private readonly OptionButton _network = new() { Name = "NetworkMode" };
    private readonly LineEdit _address = new() { Name = "NetworkAddress", Text = "127.0.0.1", PlaceholderText = Loc.Text("lobby.host-address") };
    private readonly SpinBox _port = new() { Name = "NetworkPort", MinValue = 1, MaxValue = 65535, Value = 17771 };
    private readonly LineEdit _pin = new() { Name = "NetworkPin", PlaceholderText = Loc.Text("lobby.host-sha-256-fingerprint") };
    private readonly SpinBox _networkPlayer = new() { Name = "NetworkPlayer", MinValue = 2, MaxValue = MapScenario.MaximumPlayers, Value = 2, CustomMinimumSize = new(110, 36), Prefix = Loc.Text("lobby.slot") };
    private readonly SpinBox _networkAi = new() { Name = "NetworkAi", MinValue = 0, MaxValue = MapScenario.MaximumPlayers - 1, Value = 0 };
    private readonly SpinBox _delay = new() { Name = "NetworkDelay", MinValue = 1, MaxValue = 16, Value = 6 };
    private readonly OptionButton _maps = new() { Name = "Maps" }, _modes = new() { Name = "Modes" }, _count = new() { Name = "PlayerCount" };
    private readonly OptionButton _fog = new() { Name = "Fog" };
    private OptionButton _radarStyle = null!;
    private readonly CheckButton _coloredRadar = OpenWarfareRTS.Godot.Controls.MatchMenu.RadarOption();
    private OptionButton? _fogStyle;
    private readonly OptionButton _speed = new() { Name = "GameSpeed" };
    private readonly CheckButton _opponent = new() { Name = "AiOpponent", Text = Loc.Text("lobby.play-against-ai") };
    private readonly HBoxContainer _playerCountRow = new();
    private readonly GridContainer _players = new() { Name = "Players", Columns = 6, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly List<OptionButton> _starts = [], _roles = [], _teams = [], _colors = [];
    private readonly List<Label> _readyLabels = [];
    private readonly MatchSeat[] _seats = Enumerable.Range(0, MapScenario.MaximumPlayers)
        .Select(i => new MatchSeat(i < 2 ? SlotController.Human : SlotController.None, i, Color: MatchSeat.RandomColor)).ToArray();
    private readonly Label _details = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart }, _status = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _title = new(), _viewers = new();
    private readonly Button _launch = new() { Name = "Launch", Text = Loc.Text("lobby.start-match") }, _readyNetwork = new() { Name = "NetworkReady", Text = Loc.Text("lobby.ready") }, _startNetwork = new() { Name = "NetworkStart", Text = Loc.Text("lobby.launch-match") };
    private readonly MatchSetupPreview _preview = new() { Name = "SelectedMap", CustomMinimumSize = new(260, 180), TextureFilter = Control.TextureFilterEnum.Nearest, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
    private readonly MatchSetupPreview _background = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Modulate = new Color(0.85f, 0.9f, 0.8f) };
    private readonly ColorRect _shade = new() { Color = new(0.025f, 0.04f, 0.035f, 0.55f), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly TextureRect _battleShade = new() { MouseFilter = Control.MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
    private bool _liveBackground;
    private readonly Dictionary<string, Control> _pages = new();
    private Control _root = null!;
    private VBoxContainer _advanced = null!;
    private Button _mapButton = null!;
    private string _page = "main", _lastSettings = "";
    private bool _applying, _busy;
    private int _simulationSpeed = 128, _retentionTicks;
    private ulong _colorSeed = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    private StarSession? _networkSession;
    private MatchState? _shownState;
    private int _rejectedChanges;
    private (string Title, string Description, GameMap Map)[] _mapChoices = [];
    private (string Title, StartingSet Set)[] _modeChoices = [];
    private LocomotionCatalog _terrain = null!;
    public int NetworkMode => _network.Selected;
    public string NetworkAddress => _address.Text.Trim();
    public int NetworkPort => (int)_port.Value;
    public string NetworkPin => _pin.Text;
    public uint NetworkPlayer => _networkSession?.Player ?? (_joinRole.Selected == 1 ? 0 : (uint)_networkPlayer.Value);
    public int NetworkCapacity { get; private set; } = MapScenario.MaximumPlayers;
    public OpenWarfareRTS.Core.Visibility.FogMode SelectedFog => (OpenWarfareRTS.Core.Visibility.FogMode)_fog.Selected;
    public MatchSetupOptions Options => new MatchSetupOptions(CurrentMap.Id, _modeChoices[_modes.Selected].Set.Id, _fog.Selected, (int)_delay.Value,
        _speed.GetSelectedId(), _seats.Take(RecipeSeatCount).ToArray(), _simulationSpeed, _retentionTicks, ColorSeed: _colorSeed, ColoredRadar: _coloredRadar.ButtonPressed,
        RadarStyle: (ContactDisplayStyle)_radarStyle.Selected)
        .Bind(CurrentMap, _modeChoices[_modes.Selected].Set);
    private GameMap CurrentMap => _mapChoices[_maps.Selected].Map;
    private int Capacity => Math.Min(NetworkMode == 0 ? MapScenario.MaximumPlayers : NetworkCapacity, CurrentMap.Slots.Count);
    private int RecipeSeatCount => NetworkMode == 0
        ? (Capacity > MatchSetupOptions.LegacySeatCount ? MapScenario.MaximumPlayers : MatchSetupOptions.LegacySeatCount)
        : NetworkCapacity;
    private bool Editable => NetworkMode != 2 && (!_busy || NetworkMode == 1 && _networkSession?.State.Phase == MatchPhase.Lobby);
    internal bool MainPageVisible => _page == "main";

    internal void UseLiveBackground(bool enabled)
    {
        if (_liveBackground == enabled) return;
        _liveBackground = enabled;
        UpdateBackground();
    }

    private void UpdateBackground()
    {
        _battleShade.Visible = _liveBackground && MainPageVisible;
        _background.Visible = _shade.Visible = !_battleShade.Visible;
    }

    public void Build(Theme theme, LocomotionCatalog terrain, (string Title, string Description, GameMap Map)[] maps,
        (string Title, StartingSet Set)[] modes, Action<VBoxContainer> buildSettings,
        Func<GameMap, StartingSet, MatchSeat, MatchSeat, string?> localAiUnavailable, int tickRate, int defaultMap = 0, int defaultMode = 0, int speedPerTick = 128, int fogHoldTicks = 0, string contentFingerprint = "")
    {
        _directoryContent = contentFingerprint;
        _localAiUnavailable = localAiUnavailable;
        _localTickRate = tickRate;
        Name = "MatchSetup"; Layer = 10; _simulationSpeed = speedPerTick; _retentionTicks = fogHoldTicks; _mapChoices = maps; _modeChoices = modes; _terrain = terrain;
        _root = new Control { Theme = theme }; AddChild(_root); _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(_background); _background.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); _background.SetMap(maps[Math.Min(1, maps.Length - 1)].Map, terrain);
        _root.AddChild(_shade); _shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _battleShade.Texture = new GradientTexture2D
        {
            Width = 256, Height = 1, FillTo = Vector2.Right,
            Gradient = new Gradient
            {
                Offsets = [0, 0.28f, 0.58f, 1],
                Colors = [new("#0b110ef9"), new("#0b110edb"), new("#0b110e24"), new("#0b110e00")]
            }
        };
        _root.AddChild(_battleShade); _battleShade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _network.AddItem(Loc.Text("lobby.skirmish")); _network.AddItem(Loc.Text("lobby.host")); _network.AddItem(Loc.Text("menu.join"));
        foreach (var item in maps) _maps.AddItem(item.Title); foreach (var item in modes) _modes.AddItem(item.Title);
        _maps.Select(Math.Max(0, defaultMap)); _modes.Select(Math.Max(0, defaultMode));
        foreach (string s in new[] { Loc.Text("lobby.hidden"), Loc.Text("lobby.explored"), Loc.Text("lobby.visible") }) _fog.AddItem(s);
        _fog.Select((int)Lobby.Fog);
        _delay.Value = Lobby.InputDelay;
        _coloredRadar.SetPressedNoSignal(Lobby.ColoredRadar);
        for (int i = 0; i < _seats.Length; i++)
            _seats[i] = _seats[i] with { FactionId = Lobby.FactionFor(i) };
        _speed.AddItem(Loc.Text("lobby.slow-15"), 15); _speed.AddItem(Loc.Text("lobby.normal-25"), 25); _speed.AddItem(Loc.Text("lobby.fast-40"), 40);
        if (tickRate is not (15 or 25 or 40)) _speed.AddItem(Loc.Format("lobby.from-settings", tickRate), tickRate);
        _speed.Select(_speed.GetItemIndex(tickRate));
        _joinRole.AddItem(Loc.Text("lobby.player")); _joinRole.AddItem(Loc.Text("lobby.spectator"));
        // Hidden selectors keep diagnostic scenarios on the same public controls as the shell.
        foreach (Control c in new Control[] { _network, _maps, _networkAi, _opponent, _port, _pin, _networkPlayer, _joinRole, _address }) { _root.AddChild(c); c.Hide(); }
        BuildMain(); BuildBrowser(); BuildLobby(); BuildMaps(); BuildSettings(buildSettings); BuildReplays();
        _maps.ItemSelected += _ => { SelectMap(); Changed(); };
        _count.ItemSelected += _ => {
            bool addAi = NetworkMode == 0 && Capacity > MatchSetupOptions.LegacySeatCount;
            int last = Math.Min(_count.Selected, Capacity - 1);
            for (int i = 1; i < _seats.Length; i++)
            {
                var controller = SlotController.None;
                if (i <= last)
                {
                    controller = _seats[i].Controller;
                    if (!addAi) controller = SlotController.Human;
                    else if (controller == SlotController.None) controller = SlotController.Ai;
                }
                SetSeatController(i, controller);
            }
            RebuildPlayers(); Changed();
        };
        _network.ItemSelected += _ => { ConfigureLobby(); ShowPage("lobby"); };
        _modes.ItemSelected += _ => { RefreshAiAvailability(); RebuildPlayers(); Changed(); };
        _coloredRadar.Toggled += _ => Changed();
        _fog.ItemSelected += _ => { RefreshControls(); Changed(); }; _speed.ItemSelected += _ => { if (NetworkMode == 0) _localTickRate = _speed.GetSelectedId(); Changed(); }; _delay.ValueChanged += _ => Changed();
        _networkAi.ValueChanged += value => { for (int i = 1; i < Capacity; i++) SetSeatController(i, i >= Capacity - (int)value ? SlotController.Ai : SlotController.Human); RebuildPlayers(); Changed(); };
        _opponent.Toggled += enabled => { SetSeatController(1, enabled ? SlotController.Ai : SlotController.Human); RebuildPlayers(); };
        _launch.Pressed += LaunchMatch; _readyNetwork.Pressed += () => _networkSession?.Ready(_networkSession.State.Revision); _startNetwork.Pressed += () => _networkSession?.Start();
        SelectMap(); ShowPage("main");
    }
    private void LaunchMatch() => Launch?.Invoke();

    private void RefreshAiAvailability()
    {
        var set = _modeChoices[_modes.Selected].Set;
        Array.Clear(_aiUnavailable);
        if (NetworkMode != 2)
            for (int i = 1; i < Capacity; i++)
            {
                _aiUnavailable[i] = _localAiUnavailable(CurrentMap, set, _seats[0], _seats[i]);
                if (_aiUnavailable[i] != null && _seats[i].Controller == SlotController.Ai)
                    SetSeatController(i, SlotController.Human);
            }
        var hint = _aiUnavailable.FirstOrDefault(issue => issue != null);
        _aiHint.Visible = hint != null;
        _aiHint.Text = hint ?? "";
    }

    private void ConfigureLobby()
    {
        // Network recipes only support the three standard rates.
        if (_speed.ItemCount > 3) _speed.SetItemDisabled(3, NetworkMode != 0);
        int rate = NetworkMode == 0 || _localTickRate is 15 or 25 or 40 ? _localTickRate : 25;
        _speed.Select(_speed.GetItemIndex(rate));
        RefreshAiAvailability();
        if (Lobby.LocalAi && NetworkMode == 0 && Capacity >= 2 && _aiUnavailable[1] is null) SetSeatController(1, SlotController.Ai);
        RebuildPlayers();
    }

    internal void OpenSettings() => ShowPage("settings");

    public void OpenSkirmish()
    {
        _network.Select(0); _busy = false;
        ConfigureLobby(); ShowPage("lobby");
    }

    private void SelectMap()
    {
        int capacity = Capacity;
        _count.Clear(); for (int i = 1; i <= capacity; i++) _count.AddItem(i.ToString());
        for (int i = 0; i < _seats.Length; i++) _seats[i] = _seats[i] with { Start = i % capacity, Controller = i >= capacity ? SlotController.None : _seats[i].Controller };
        _details.Text = $"{_mapChoices[_maps.Selected].Title}   ·   {CurrentMap.Grid.Width} × {CurrentMap.Grid.Height}\n{_mapChoices[_maps.Selected].Description}";
        _mapButton.Text = NetworkMode == 2 ? _mapChoices[_maps.Selected].Title : Loc.Text("lobby.map-picker");
        _preview.SetMap(CurrentMap, _terrain); RefreshAiAvailability(); RebuildPlayers();
    }
    private void Changed() { if (!_applying && Editable && _networkSession is { IsHost: true }) ConfigurationChanged?.Invoke(_lastSettings); }

    private void SetSeatController(int row, SlotController controller)
    {
        if (controller == SlotController.Ai && _aiUnavailable[row] is not null) controller = SlotController.Human;
        var seat = _seats[row];
        int color = seat.ColorFor(row);
        if (controller != SlotController.None && !MatchSeat.ColorAvailable(_seats, row, color))
            color = MatchSeat.RandomColor;
        _seats[row] = seat with { Controller = controller, Color = color == row + 1 ? 0 : color };
    }

    private bool CanEditSeat(int row) => _seats[row].Controller != SlotController.None &&
        (Editable || _networkSession is { IsHost: false, Player: > 0 } guest && guest.Player == row + 1 &&
            guest.State is { Phase: MatchPhase.Lobby } state && state.Match != Guid.Empty && state.Slots[row].Connected);

    private bool SubmitGuestChoice(int row, LobbyChoice choice)
    {
        if (!CanEditSeat(row)) return true;
        if (_networkSession is not { IsHost: false } guest) return false;
        try { guest.SelectLobby(choice); }
        catch (InvalidOperationException error) { _status.Text = Loc.Text(error.Message); }
        return true;
    }

    private void SelectStart(int row, int start)
    {
        int old = _seats[row].Start;
        if (old == start || SubmitGuestChoice(row, new(LobbyField.Start, start)))
        {
            _starts[row].Select(old);
            return;
        }
        int other = Array.FindIndex(_seats, 0, Capacity, s => s.Start == start);
        if (other >= 0)
        {
            _seats[other] = _seats[other] with { Start = old };
            _starts[other].Select(old);
        }
        _seats[row] = _seats[row] with { Start = start };
        _starts[row].Select(start);
        _preview.SetAssignments(_seats, Capacity);
        RefreshAiAvailability();
        RefreshControls();
        Changed();
    }

    private void SelectColor(int row, int color)
    {
        int previous = _seats[row].ColorFor(row);
        var option = _colors[row];
        if (!MatchSeat.ColorAvailable(_seats, row, color) || SubmitGuestChoice(row, new(LobbyField.Color, color)))
        { option.Select(option.GetItemIndex(previous)); return; }
        _seats[row] = _seats[row] with { Color = color == row + 1 ? 0 : color };
        RefreshColors(); Changed();
    }

    private void RefreshColors()
    {
        for (int row = 0; row < _colors.Count; row++)
        {
            var option = _colors[row];
            option.Select(option.GetItemIndex(_seats[row].ColorFor(row)));
            for (int item = 0; item < option.ItemCount; item++)
            {
                int color = option.GetItemId(item);
                bool occupied = !MatchSeat.ColorAvailable(_seats, row, color);
                option.SetItemDisabled(item, occupied);
                option.SetItemIcon(item, PlayerPalette.Swatch(color, muted: occupied));
            }
        }
        _preview.SetAssignments(_seats, Capacity);
    }

    private void RebuildPlayers()
    {
        foreach (var child in _players.GetChildren()) { _players.RemoveChild(child); child.QueueFree(); }
        _starts.Clear(); _roles.Clear(); _teams.Clear(); _colors.Clear(); _readyLabels.Clear();
        _factions.Clear();
        bool factions = Lobby.Factions.Length != 0;
        _players.Columns = factions ? 7 : 6;
        foreach (string key in new[] { "lobby.side", "lobby.player-heading", "lobby.faction-heading", "lobby.color-heading",
            "lobby.team-heading", "lobby.start-heading", "lobby.ready-heading" })
            if (factions || key != "lobby.faction-heading") _players.AddChild(new Label { Text = Loc.Text(key) });
        for (int i = 0; i < Capacity; i++)
        {
            int row = i;
            var peer = _networkSession?.State.Slots[i];
            string side = peer is { Connected: true } ? Loc.Player(peer.Player, peer.Name) : NetworkMode == 0 ? Loc.Format("lobby.player-number", i + 1) : $"№ {i + 1}";
            var name = new Label { Name = "PlayerLabel" + (i + 1), Text = side, TooltipText = side, ClipText = true,
                CustomMinimumSize = new(NetworkMode == 0 ? 82 : 144, 36), VerticalAlignment = VerticalAlignment.Center };
            _players.AddChild(name);
            var role = new OptionButton { Name = "Role" + (i + 1), CustomMinimumSize = new(110, 36) };
            role.AddItem(NetworkMode == 0 ? Loc.Text("lobby.player-prefix") + (i + 1) : i == 0 ? Loc.Text("lobby.host") : peer?.Connected != true ? Loc.Text("lobby.open") :
                NetworkPlayer == i + 1 ? Loc.Text("lobby.you") : Loc.Text("lobby.player"), (int)SlotController.Human);
            role.AddItem(Loc.Text("lobby.skirmish-ai"), (int)SlotController.Ai); role.AddItem(Loc.Text("lobby.closed"), (int)SlotController.None);
            role.Select((int)_seats[i].Controller); _players.AddChild(role); _roles.Add(role);
            if (factions)
            {
                var faction = new OptionButton { Name = "Faction" + (row + 1), CustomMinimumSize = new(115, 36) };
                foreach (var choice in Lobby.Factions)
                {
                    faction.AddItem(Loc.Text(choice.Name));
                    faction.GetPopup().SetItemTooltip(faction.ItemCount - 1, Loc.Text(choice.Description));
                }
                faction.AddItem(Loc.English ? "Random" : "Случайная");
                int Index(string? value) => value == LobbySettings.RandomFaction
                    ? Lobby.Factions.Length : Array.FindIndex(Lobby.Factions, f => f.Id == value);
                var id = _seats[row].FactionId ?? Lobby.FactionFor(row);
                _seats[row] = _seats[row] with { FactionId = id };
                faction.Select(Index(id));
                faction.ItemSelected += index =>
                {
                    string selected = index == Lobby.Factions.Length
                        ? Lobby.RollFaction((ulong)Random.Shared.NextInt64(), (uint)row + 1) : Lobby.Factions[index].Id;
                    faction.Select(Index(selected));
                    if (SubmitGuestChoice(row, new(LobbyField.Faction, FactionId: selected)))
                    {
                        faction.Select(Index(_seats[row].FactionId));
                        return;
                    }
                    _seats[row] = _seats[row] with { FactionId = selected };
                    RefreshAiAvailability();
                    RefreshControls();
                    Changed();
                };
                _players.AddChild(faction);
                _factions.Add(faction);
            }
            var color = new OptionButton { Name = "Color" + (i + 1), CustomMinimumSize = new(64, 36), TooltipText = Loc.Text("lobby.color-of-the-player-s-buildings") };
            color.AddIconItem(PlayerPalette.Swatch(MatchSeat.RandomColor), "", MatchSeat.RandomColor);
            for (int id = 1; id <= MatchSeat.ColorCount; id++) color.AddIconItem(PlayerPalette.Swatch(id), "", id);
            var popup = color.GetPopup();
            popup.AddThemeColorOverride("font_disabled_color", new("#a3a89d"));
            for (int item = 0; item < color.ItemCount; item++)
            {
                popup.SetItemAsRadioCheckable(item, false);
                popup.SetItemTooltip(item, PlayerPalette.Name(color.GetItemId(item)));
            }
            _players.AddChild(color); _colors.Add(color);
            var team = new OptionButton { Name = "Team" + (i + 1), CustomMinimumSize = new(64, 36), TooltipText = Loc.Text("lobby.teammates-cannot-attack-each-other-vision") };
            team.AddItem(Loc.Text("lobby.none")); for (int t = 1; t <= MapScenario.MaximumPlayers; t++) team.AddItem(t.ToString()); team.Select((int)_seats[i].Team); _players.AddChild(team); _teams.Add(team);
            var start = new OptionButton { Name = "Start" + (i + 1), CustomMinimumSize = new(58, 36) };
            for (int t = 0; t < CurrentMap.Slots.Count; t++) start.AddItem((t + 1).ToString("00")); start.Select(_seats[i].Start); _players.AddChild(start); _starts.Add(start);
            var ready = new Label { HorizontalAlignment = HorizontalAlignment.Center }; _players.AddChild(ready); _readyLabels.Add(ready);
            role.ItemSelected += value => { SetSeatController(row, (SlotController)value); RebuildPlayers(); Changed(); };
            color.ItemSelected += value => SelectColor(row, color.GetItemId((int)value));
            team.ItemSelected += value =>
            {
                if (SubmitGuestChoice(row, new(LobbyField.Team, (int)value)))
                { team.Select((int)_seats[row].Team); return; }
                _seats[row] = _seats[row] with { Team = (uint)value };
                Changed();
            };
            start.ItemSelected += value => SelectStart(row, (int)value);
        }
        _count.Select(_seats.Take(Capacity).Count(s => s.Controller != SlotController.None) - 1);
        RefreshColors(); RefreshControls();
    }
    private void RefreshControls()
    {
        _lobbyMessages.Visible = _lobbyChat.Visible = NetworkMode != 0;
        _lobbyChat.Editable = _networkSession != null && _networkSession.State.Match != Guid.Empty;
        _publicationStatus.Visible = NetworkMode == 1;
        _playerCountRow.Visible = NetworkMode == 0 && Capacity > MatchSetupOptions.LegacySeatCount;
        _opponent.Disabled = NetworkMode != 0 || Capacity < 2 || _aiUnavailable[1] is not null;
        _opponent.SetPressedNoSignal(_seats[1].Controller == SlotController.Ai);
        _title.Text = NetworkMode == 0 ? Loc.Text("lobby.skirmish") : NetworkMode == 1 ? Loc.Text("lobby.host-title") : NetworkPlayer == 0 ? Loc.Text("lobby.spectator-title") :
            Loc.Text("lobby.title-prefix") + (Loc.Player(NetworkPlayer, _networkSession?.State.Slots[(int)NetworkPlayer - 1].Name ?? ""));
        _maps.Disabled = _modes.Disabled = _count.Disabled = _fog.Disabled = _coloredRadar.Disabled = _radarStyle.Disabled = _speed.Disabled = _mapButton.Disabled = !Editable;
        _delay.Editable = Editable;
        if (_fogStyle is not null) _fogStyle.Disabled = _fog.Selected == 2;
        for (int i = 0; i < _roles.Count; i++)
        {
            bool connected = _networkSession?.State.Slots[i].Connected == true;
            _roles[i].Disabled = !Editable || i == 0 || connected;
            _roles[i].Select((int)_seats[i].Controller);
            _roles[i].SetItemDisabled(1, _aiUnavailable[i] != null);
            _roles[i].GetPopup().SetItemTooltip(1, _aiUnavailable[i] ?? "");
            if (_factions.Count != 0) _factions[i].Disabled = !CanEditSeat(i);
            _starts[i].Disabled = _teams[i].Disabled = !CanEditSeat(i);
            _colors[i].Disabled = !CanEditSeat(i);
            _readyLabels[i].Text = _seats[i].Controller == SlotController.None ? "—" : _seats[i].Controller == SlotController.Ai ? "✓" : NetworkMode == 0 ? "•" : _networkSession?.State.Slots[i].Ready == true ? "✓" : "…";
        }
        _launch.Visible = NetworkMode == 0 || _networkSession is null;
        _launch.Disabled = _busy;
        _readyNetwork.Visible = NetworkMode != 0 && _networkSession is not null && NetworkPlayer != 0 || NetworkMode == 1 && _networkSession is not null;
        _startNetwork.Visible = _networkSession?.IsHost == true;
        if (_networkSession is { } network)
        {
            _readyNetwork.Disabled = network.State.Match == Guid.Empty || network.State.Slots[(int)network.Player - 1 < 0 ? 0 : (int)network.Player - 1].Ready;
            _startNetwork.Disabled = network.State.Slots.Any(s => s.Controller == SlotController.Human && (!s.Connected || !s.Ready));
        }
    }
    public void ApplyOptions(string data)
    {
        var options = MatchDocument.Read(data).Options; _simulationSpeed = options.SpeedPerTick; _retentionTicks = options.FogHoldTicks; _colorSeed = options.ColorSeed; _applying = true;
        try
        {
            int map = Array.FindIndex(_mapChoices, m => m.Map.Id == options.Map), mode = Array.FindIndex(_modeChoices, m => m.Set.Id == options.Mode);
            if (map < 0 || mode < 0) throw new ArgumentException(Loc.Text("lobby.map-or-starting-set-is-missing"));
            bool changedMap = _maps.Selected != map; _maps.Select(map); _modes.Select(mode);
            if (changedMap) SelectMap(); else RefreshAiAvailability();
            _coloredRadar.SetPressedNoSignal(options.ColoredRadar);
            _radarStyle.Select((int)(options.RadarStyle ?? ContactDisplayStyle.BuildingModels));
            _fog.Select(options.Fog); _delay.Value = options.Delay; _speed.Select(_speed.GetItemIndex(options.TickRate));
            Array.Copy(options.Seats, _seats, options.Seats.Length);
            for (int i = options.Seats.Length; i < _seats.Length; i++)
                _seats[i] = _seats[i] with { Controller = SlotController.None };
            RebuildPlayers();
        }
        finally { _applying = false; }
    }
    public void SetNetworkStatus(string status, string fingerprint) { if (NetworkMode == 1) _pin.Text = fingerprint; _status.Text = status; }
    public void UpdateNetworkLobby(StarSession network)
    {
        if (_networkSession != network)
        {
            _lobbyMessages.Text = "";
            _lobbyChat.Clear();
        }
        _networkSession = network;
        if (network.State.Phase == MatchPhase.Lobby)
            while (network.TryReadChat(out var message))
                _lobbyMessages.Text = string.Join("\n", _lobbyMessages.Text.Split('\n').TakeLast(3).Append($"{Loc.Player(message.Player, message.Name)}: {message.Text}"));
        var settings = network.LobbySettings;
        int rejected = network.RejectedLobbyChanges;
        if (settings != "" && (settings != _lastSettings || rejected != _rejectedChanges))
        {
            _lastSettings = settings;
            _rejectedChanges = rejected;
            ApplyOptions(settings);
        }
        if (!ReferenceEquals(_shownState, network.State))
        {
            _shownState = network.State;
            for (int i = 0; i < network.State.Slots.Count; i++) _seats[i] = _seats[i] with { Controller = network.State.Slots[i].Controller };
            _viewers.Text = Loc.Format("network.spectators", network.State.Spectators); RebuildPlayers();
        }
        RefreshControls();
    }
    public void SetLaunching(bool busy, string message)
    {
        _busy = busy;
        _status.Text = message;
        if (_page == "replays") _replayMessage.Text = message;
        if (_page == "missions") { _missionStatus!.Text = message; _startMission!.Disabled = busy; }
        RefreshControls();
    }
}
