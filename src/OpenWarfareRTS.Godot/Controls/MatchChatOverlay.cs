using Godot;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class MatchChatOverlay
{
    private readonly Action<string, bool> _send;
    private readonly Func<bool>? _hasAllies;
    private readonly record struct Message(uint Player, string Name, string Body, bool Allies, ulong Expires)
    {
        internal string Text => (Allies ? Loc.Text("chat.allies-prefix") : "") + Loc.Player(Player, Name) + ": " + Body;
    }

    private readonly Queue<Message> _history = new();
    private readonly Label _menuHistory = new() { Name = "MatchMessages", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label[] _lines = new Label[4];
    private readonly VBoxContainer _composer = new() { Visible = false };
    private readonly Button _channel = new() { Name = "MatchChatChannel", FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new(108, 0) };
    private readonly LineEdit _input = new()
    {
        Name = "MatchChatInput", MaxLength = 256, PlaceholderText = Loc.Text("chat.message"),
        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
    };
    private readonly Label _hint = new();
    private bool _allies;
    private ulong _nextExpiry = ulong.MaxValue;
    internal bool Editing => _composer.Visible;
    internal VBoxContainer Stack { get; }

    internal MatchChatOverlay(MatchText text, Node parent, VBoxContainer menu, Action closeMenu, Action<string, bool> send, Func<bool>? hasAllies)
    {
        _send = send;
        _hasAllies = hasAllies;
        var layer = new CanvasLayer { Layer = 16 };
        parent.AddChild(layer);
        var stack = Stack = new VBoxContainer
        {
            Position = new(18, 54), Size = new(460, 0), Theme = TerminalStyle.CreateTheme(),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        layer.AddChild(stack);
        for (int i = 0; i < _lines.Length; i++)
        {
            var line = new Label
            {
                AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            line.AddThemeStyleboxOverride("normal", TerminalStyle.Box(new("#091820d9"), Colors.Transparent, 5));
            stack.AddChild(line);
            _lines[i] = line;
        }
        stack.AddChild(_composer);
        var row = new HBoxContainer();
        _composer.AddChild(row);
        _channel.Disabled = hasAllies == null;
        _channel.Pressed += ToggleChannel;
        row.AddChild(_channel);
        row.AddChild(_input);
        _hint.AddThemeConstantOverride("outline_size", 4);
        _composer.AddChild(_hint);
        menu.AddChild(_menuHistory);
        menu.AddChild(text.Button("chat.match-chat-enter",
            hasAllies == null ? "chat.all-chat" : "chat.enter-for-everyone-shift-enter-for",
            () => { closeMenu(); Open(false); }));
    }

    internal void Receive(uint player, string name, string text, bool allies)
    {
        if (_history.Count == _lines.Length) _history.Dequeue();
        _history.Enqueue(new(player, name, text, allies, Time.GetTicksMsec() + 9000));
        RefreshHistory();
    }

    internal void RefreshLanguage()
    {
        _input.PlaceholderText = Loc.Text("chat.message");
        UpdateChannel();
        RefreshHistory();
    }

    private void RefreshHistory()
    {
        _menuHistory.Text = string.Join("\n", _history.Select(m => m.Text));
        Refresh();
    }

    internal void Update()
    {
        if (!Editing && _history.Count != 0 && Time.GetTicksMsec() >= _nextExpiry) Refresh();
    }

    private void Refresh()
    {
        ulong now = Time.GetTicksMsec();
        _nextExpiry = ulong.MaxValue;
        int i = 0;
        foreach (var message in _history)
        {
            if (!Editing && message.Expires <= now) continue;
            var line = _lines[i++];
            line.Text = message.Text;
            line.Modulate = message.Allies ? new("#8affc5") : Colors.White;
            line.Show();
            _nextExpiry = Math.Min(_nextExpiry, message.Expires);
        }
        while (i < _lines.Length) _lines[i++].Hide();
    }

    private void Open(bool allies)
    {
        _composer.Show();
        _allies = allies && _hasAllies != null;
        UpdateChannel();
        Refresh();
        _input.GrabFocus();
    }

    private void ToggleChannel()
    {
        if (_hasAllies == null) return;
        _allies = !_allies;
        UpdateChannel();
        _input.GrabFocus();
    }

    private void UpdateChannel()
    {
        _channel.Text = _allies ? Loc.Text("chat.allies-channel") : Loc.Text("chat.everyone");
        _channel.Modulate = _allies ? new("#8affc5") : Colors.White;
        _hint.Text = _allies && !_hasAllies!() ? Loc.Text("chat.no-allies-online-tab-to-switch") :
            Loc.Text("chat.enter-to-send-esc-to-cancel") + (_hasAllies == null ? "" : Loc.Text("chat.tab-to-switch-channels"));
    }

    private void Close()
    {
        _input.ReleaseFocus();
        _input.Clear();
        _composer.Hide();
        Refresh();
    }

    private void Submit()
    {
        var text = _input.Text.Trim();
        if (text.Length != 0)
        {
            if (_allies && !_hasAllies!()) { UpdateChannel(); return; }
            if (System.Text.Encoding.UTF8.GetByteCount(text) > 256)
            {
                _hint.Text = Loc.Text("chat.shorten-your-message-to-256-utf");
                return;
            }
            try { _send(text, _allies); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                _hint.Text = e.Message;
                return;
            }
        }
        Close();
    }

    // Route editing keys to LineEdit through Godot's GUI phase, never to the RTS hotkeys.
    internal bool HandleInput(InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: true } mouse && Editing &&
            !_composer.GetGlobalRect().HasPoint(mouse.Position))
        {
            Close();
            _input.GetViewport().SetInputAsHandled();
            return true;
        }
        if (input is not InputEventKey { Pressed: true } key) return Editing;
        var code = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        bool enter = code is Key.Enter or Key.KpEnter;
        if (!Editing)
        {
            string action = Hotkeys.Resolve(key, code, network: true);
            if (action is not ("chat-all" or "chat-allies")) return false;
            if (!key.Echo) Open(action == "chat-allies");
        }
        else if (enter || code is Key.Tab or Key.Escape)
        {
            if (!key.Echo)
            {
                if (enter) Submit();
                else if (code == Key.Tab) ToggleChannel();
                else Close();
            }
        }
        else return true;
        _input.GetViewport().SetInputAsHandled();
        return true;
    }
}
