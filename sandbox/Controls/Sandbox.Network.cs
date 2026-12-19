using OpenWarfareRTS.Godot.Controls;
using System;
using System.IO;
using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Network;
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private int _networkMode;
    private MatchResumeCredential? _networkResume;
    private string _networkAddress = "127.0.0.1", _networkPin = "";
    private int _networkPort = 17771;
    private uint _networkPlayer = 2;
    private int _networkCapacity = MapScenario.MaximumPlayers;
    private Label? _networkLabel;
    private static string NetworkStatusText(StarSession network)
    {
        var latencies = network.Latencies;
        string status = network.Status;
        if (network.Waiting is { } wait)
            status = Loc.Format("network.wait", string.Join(", ", wait.Players), wait.Tick, (int)wait.Milliseconds);
        else if (network.State.Phase == MatchPhase.Lobby && status.StartsWith("Лобби · ", StringComparison.Ordinal))
        {
            static string Slot(MatchSlot slot) => Loc.Text(slot.Controller == SlotController.Ai ? "lobby.ai" :
                slot.Controller == SlotController.None ? "lobby.no-input" : !slot.Connected ? "lobby.waiting" :
                slot.Ready ? "lobby.ready" : "lobby.connected");
            status = Loc.Text("menu.lobby") + " · " + string.Join(" · ", network.State.Slots.Select(slot =>
                $"{(slot.Connected ? Loc.Player(slot.Player, slot.Name) : slot.Player.ToString())}: {Slot(slot)}"));
        }
        else if (network.State.Phase == MatchPhase.Paused)
            status = Loc.Text("lobby.paused") + " · " + Loc.Text(network.State.Reason);
        else status = Loc.Text(status);
        return status + (latencies.Count == 0 ? " · RTT —" : Loc.Format("network.latency", (latencies.Count > 1 ? " max" : ""), latencies.Max(p => p.RoundTripMilliseconds)));
    }
    private int MapPingElevation(WorldPosition point) =>
        _rampTerrain == null ? 0 : _displayGrid?.SurfaceElevationAt(point) ?? 0;

    private void UpdateNetworkChat(StarSession network)
    {
        while (network.TryReadChat(out var message))
        {
            if (_verifyNetwork && message.Text == "verify-menu-seen") { _networkMenuSeen.Add(message.Player); continue; }
            if (_verifyNetwork && _networkVerifyReconnect && message.Player == 2 && message.Text == "verify-rejoined") { _networkReconnectConfirmed = true; continue; }
            if (_verifyNetwork && _networkVerifyNet3 && message.Text == "verify-pause-seen") { _networkPauseSeen.Add(message.Player); continue; }
            _matchChat!.Receive(message.Player, message.Name, message.Text, message.AlliesOnly);
        }
        _matchChat?.Update();
        while (network.TryReadMapPing(out var ping))
        {
            var point = new WorldPosition(ping.X, ping.Y);
            _mapPings?.Show(ping.Player, point with { Elevation = MapPingElevation(point) });
        }
    }
    private LanGames? _networkAdvertiser;
    private LanRegistry? _lanRegistry;
    private readonly List<(MatchDirectoryClient Client, DirectoryListing Publication)> _publications = [];
    private void ClosePublications()
    {
        foreach (var item in _publications) item.Publication.Stop();
        foreach (var (client, publication) in _publications) { publication.Dispose(); client.Dispose(); }
        _publications.Clear();
    }
    private sealed record NetworkLobby(string Name, string? PublicAddress, string Password,
        (string Url, string? Peer)[] Sources, MatchEndpoint[]? Endpoints, bool RequestSeat)
    {
        public override string ToString() => Name;
    }
    private Func<LanGame?>? _advertisement;
    private NetworkLobby? _networkLobby;
    private MatchDocument? _networkDocument;
    // Only the UI thread reads Godot files. The network owner gets already bound, map-specific profiles.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Map, string Set), MatchInputs> _networkInputs = new();

    private MatchDocument PrepareLobby(MatchSetupOptions options)
    {
        MatchSetupOptions.Validate(options);
        var (projection, path) = _setupMaps[options.Map];
        var set = _setupSets[options.Mode];
        options.ValidateMap(projection.Map, set, legacy: false);
        var inputs = _game.FromCompiled(projection, set, path);
        if (_networkMode == 1)
        {
            // Standby bots are optional for a human lobby. Validate each selected bot in Prepare below.
            try { inputs = BotInputs(projection.Map, set); }
            catch (Exception error) when (!options.Seats.Any(s => s.Controller == SlotController.Ai) &&
                error is DeclarativeContent.ContentException or IOException or ArgumentException or InvalidDataException)
            {
                // No compatible planner available for takeover.
            }
            _networkInputs[(options.Map, options.Mode)] = inputs;
        }
        // A guest's placeholder is replaced by the host document before Ready.
        var request = MatchDocument.Request(options, inputs.Map, commandsOnly: _networkMode != 1);
        var prepared = _game.Prepare(inputs, SkirmishRules(inputs, request)).Require();
        if (_networkMode != 1)
            options = options with { Seats = options.Seats.Select((s, i) =>
                s with { Controller = MatchDocument.Controller(prepared.Recipe.Seats[i]) }).ToArray() };
        return new(options, prepared.Recipe);
    }

    private PreparedMatch BindLobby(MatchDocument document)
    {
        var options = document.Options;
        if (options.Local || options.Seats.Length != _networkCapacity ||
            !_setupMaps.TryGetValue(options.Map, out var map) || !_setupSets.TryGetValue(options.Mode, out var set))
            throw new InvalidDataException(Loc.Text("network.incompatible-map-starting-set-or-lobby"));
        var inputs = _networkInputs.TryGetValue((options.Map, options.Mode), out var cached)
            ? cached : _game.FromCompiled(map.Projection, set, map.Path);
        return document.Bind(_game, inputs);
    }

    private PreparedMatch? Standby(MatchSetupOptions options)
    {
        if (!_networkInputs.TryGetValue((options.Map, options.Mode), out var inputs)) return null;
        return _game.Prepare(inputs, SkirmishRules(inputs, MatchDocument.Request(options, inputs.Map, standby: true))).Value;
    }

    private sealed class HostBots(PreparedMatch match, PreparedMatch? standby)
    {
        private readonly Dictionary<uint, (ISkirmishPlanner Ai, long Tick, WorldCommand[] Commands)> _policies = new();

        public WorldCommand[] Plan(SimulationWorld world, uint player)
        {
            _policies.TryGetValue(player, out var previous);
            if (previous.Ai is not null && previous.Tick == world.Tick) return previous.Commands;
            var plan = match.Recipe.Seats[(int)player - 1].Bot != null ? match : standby
                ?? throw new InvalidDataException("No compatible AI for this seat.");
            var ai = previous.Ai is not null && previous.Tick + 1 == world.Tick ? previous.Ai :
                plan.CreateBot(player, world.Tick);
            var commands = ai.Plan(world);
            _policies[player] = (ai, world.Tick, commands);
            return commands;
        }
    }

    private void StartNetworkSession()
    {
        var path = _networkSmokeOutput is { } output ? Path.Combine(output, _networkVerifyRole + ".journal") : NewJournalPath();
        var initial = _networkDocument!;
        bool host = _networkMode == 1;
        var seats = initial.Recipe!.Seats;
        var policies = new System.Runtime.CompilerServices.ConditionalWeakTable<SimulationWorld, HostBots>();
        SimulationWorld Create(MatchDocument document)
        {
            var match = BindLobby(document);
            var bots = host ? new HostBots(match, Standby(document.Options)) : null;
            var world = match.CreateWorld(_workers);
            if (bots != null) policies.Add(world, bots);
            return world;
        }
        (MatchDescriptor, SimulationWorld) Prepare(string data)
        {
            var document = MatchDocument.Read(data);
            try { return (document.Describe(), Create(document)); }
            catch (DeclarativeContent.ContentException error) { throw new InvalidDataException(error.Message, error); }
        }
        IReadOnlyList<WorldCommand> Plan(SimulationWorld world, uint player) =>
            policies.TryGetValue(world, out var bots) ? bots.Plan(world, player) :
                throw new InvalidOperationException("No host plan for this world.");
        string? Select(string data, uint player, LobbyChoice choice)
        {
            var current = MatchDocument.Read(data).Options;
            if (!_networkInputs.TryGetValue((current.Map, current.Mode), out var inputs)) return null;
            var options = current.WithPlayerChoice(player, choice, inputs.Map, _game.Lobby);
            if (options == null) return null;
            // Recompute AI objectives and seat assignments on the network owner with preloaded inputs.
            var result = _game.Prepare(inputs, SkirmishRules(inputs, MatchDocument.Request(options, inputs.Map)));
            return result.Value is { } match ? new MatchDocument(options, match.Recipe).Write() : null;
        }
        if (_matchSetup is { } setup)
            _networkLobby = new(setup.NetworkGameName, setup.AdvertiseHost, setup.MatchPassword,
                setup.NetworkMode == 1 ? setup.PublicationSources() : [], setup.SelectedEndpoints, setup.RequestSeat);
        var lobby = _networkLobby ?? throw new InvalidOperationException(Loc.Text("network.missing-connection-settings"));
        if (_networkSmokeOutput is not null && _networkDebugLanRun is null && (_networkAddress != "127.0.0.1" || _networkPort != _networkVerifyPort ||
            !host && (lobby.Endpoints is null || lobby.Endpoints.Any(endpoint =>
                endpoint.Kind != MatchEndpointKind.Direct || endpoint.Address != "127.0.0.1" || endpoint.Port != _networkVerifyPort))))
            throw new InvalidDataException("Debug network smoke can only use its assigned loopback match endpoint.");
        if (_networkDebugLanRun is not null && (_networkPort != _networkVerifyPort || host && _networkAddress != _networkDebugLanBind))
            throw new InvalidDataException("Debug LAN smoke can only use its assigned match port and host bind address.");
        var network = new StarSession(_networkDebugLanRun is null ? StarSessionProfile.Standard : StarSessionProfile.DebugLan,
            host, _networkAddress, _networkPort, _networkPin, initial.Describe(),
            () => Create(initial), path, playerCount: _networkCapacity, player: _networkPlayer,
            aiPlayers: host ? seats.Where(s => s.Bot != null).Select(s => s.PlayerId).ToArray() : null,
            planAi: host ? Plan : null, lobbySettings: initial.Write(), prepareSettings: Prepare,
            closedPlayers: host ? seats.Where(s => s.StartId == null).Select(s => s.PlayerId).ToArray() : null,
            resumeCredential: _networkResume,
            endpoints: lobby.Endpoints, password: lobby.Password, requestSeat: _networkResume is null && lobby.RequestSeat,
            applyLobbyChoice: host ? Select : null, playerName: _playerName);
        _session = new SandboxSession(network);
        ClosePublications();
        string Map() => MatchDocument.Read(network.LobbySettings).Options.Map;
        System.Threading.Volatile.Write(ref _advertisement, network.IsHost ? () => LanGames.Advertisement(network, _networkPort, lobby.Name, Map) : null);
        if (network.IsHost && _networkDebugLanRun is null)
        {
            var sources = lobby.Sources.AsEnumerable();
            if (_lanRegistry is null && _networkSmokeOutput is null) sources = sources.Append(("http://127.0.0.1:17773", "127.0.0.1"));
            foreach (var (url, peer) in sources.Distinct())
            {
                var client = new MatchDirectoryClient(url, Loc.Text("lobby.player"));
                var listing = new DirectoryListing(client, network, lobby.Name, lobby.PublicAddress, _networkPort, Map, peerAddress: peer);
                _publications.Add((client, listing));
            }
        }
    }
    private void ShowNetworkFailure(string reason, string? heading = null)
    {
        var layer = new CanvasLayer { Layer = 40 }; AddChild(layer);
        var backdrop = new ColorRect { Color = new(0, 0, 0, 0.85f), Theme = TerminalTheme() };
        layer.AddChild(backdrop); backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer(); backdrop.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var panel = new VBoxContainer { CustomMinimumSize = new(460, 0) }; center.AddChild(panel);
        panel.AddChild(new Label { Text = heading ?? Loc.Text("network.connection-interrupted"), HorizontalAlignment = HorizontalAlignment.Center });
        panel.AddChild(new Label { Text = Loc.Text(reason), AutowrapMode = TextServer.AutowrapMode.WordSmart });
        if (_networkResume is not null && _mapMatch is not null && _catalog is not null)
        {
            var reconnect = new Button { Text = Loc.Text("network.return-to-match") };
            reconnect.Pressed += () => {
                layer.QueueFree(); _networkMode = 2;
                try { StartSession(); } catch (Exception error) { ShowNetworkFailure(error.Message); }
            };
            panel.AddChild(reconnect);
            VerifyReconnectButton(reconnect);
        }
        var retry = new Button { Text = Loc.Text("network.main-menu") };
        retry.Pressed += () => GetTree().CallDeferred(SceneTree.MethodName.ReloadCurrentScene); panel.AddChild(retry);
        var quit = new Button { Text = Loc.Text("network.quit") }; quit.Pressed += () => GetTree().Quit(); panel.AddChild(quit);
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }
    private void AddNetworkStatus()
    {
        if (_networkMode == 0 || _networkLabel is not null) return;
        var layer = new CanvasLayer { Layer = 20 }; AddChild(layer);
        _networkLabel = new Label { Position = new(18, 8), Text = Loc.Text("network.direct-match-tls"), MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(_networkLabel);
    }
}
