using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Godot;

internal sealed record GodotCursor(string Id, Action<Control, TargetChoice> Draw) : CursorBinding(Id);

public static class CursorExtensions
{
    /// <summary>Draw relative to the pointer on one non-interactive control owned by the view.</summary>
    public static void AddCursor(this GameRegistration game, string id, Action<Control, TargetChoice> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        game.AddCursor(new GodotCursor(id, draw));
    }
}

/// <summary>Bridges a UnitActionBar to the local player. The host owns picking, HUD priority and camera controls.</summary>
public sealed class GodotActionInput : IDisposable
{
    private readonly ActionInput _input;
    private readonly Action<uint, WorldCommand> _submit;
    private readonly UnitActionMenu _menu;
    private CursorBinding? _contextCursor;
    private readonly Control _cursor = new()
    {
        Name = "ActionCursor", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 100
    };

    public GodotActionInput(PreparedMatch match, Control overlay, Action<uint, WorldCommand> submit)
    {
        ArgumentNullException.ThrowIfNull(submit);
        _input = new(match);
        _menu = match.Actions;
        _submit = submit;
        _cursor.Draw += Draw;
        overlay.AddChild(_cursor);
    }

    public Func<string, string>? LocalizeHint { get; init; }
    public bool Active => _input.Active;
    public bool HasContextOrders => _menu.HasContextOrders;
    public bool HasHotkeys => _menu.HasHotkeys;
    public bool ShowingContext => _contextCursor != null;

    public static InputModifiers Modifiers(InputEventWithModifiers? input = null) =>
        ((input?.ShiftPressed ?? Input.IsKeyPressed(Key.Shift)) ? InputModifiers.Shift : 0) |
        ((input?.CtrlPressed ?? Input.IsKeyPressed(Key.Ctrl)) ? InputModifiers.Ctrl : 0) |
        ((input?.AltPressed ?? Input.IsKeyPressed(Key.Alt)) ? InputModifiers.Alt : 0) |
        ((input?.MetaPressed ?? Input.IsKeyPressed(Key.Meta)) ? InputModifiers.Meta : 0);

    public bool HandleShortcut(FrameExchange.FrameLease frame, uint player, ReadOnlySpan<EntityId> selected,
        string id, InputModifiers modifiers, TargetHit hit = default)
    {
        if (!HasHotkeys || Active || _input.ResolveShortcut(frame, player, selected, id, modifiers, hit) is not { } command)
            return false;
        HideCursor();
        _submit(player, command);
        return true;
    }

    public bool HandleHotkey(FrameExchange.FrameLease frame, uint player, ReadOnlySpan<EntityId> selected,
        InputEventKey key, TargetHit hit = default)
    {
        if (!HasHotkeys || Active || !key.Pressed || key.Echo) return false;
        var code = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        if (code == Key.None || Enum.GetName(code) is not { } name) return false;
        if (_input.ResolveHotkey(frame, player, selected, new(name, Modifiers(key)), hit) is not { } command)
            return false;
        HideCursor();
        _submit(player, command);
        return true;
    }

    /// <summary>Return true only when the host should replace its default pointer.</summary>
    public bool HoverContext(FrameExchange.FrameLease frame, uint player, ReadOnlySpan<EntityId> selected,
        TargetHit hit, Vector2 pixel, InputModifiers modifiers = InputModifiers.None)
    {
        if (Active) return false;
        if (_input.ResolveContextOrder(frame, player, selected, hit, modifiers) is not { Cursor: { } cursor } order)
        {
            if (ShowingContext) HideCursor();
            return false;
        }
        _contextCursor = cursor;
        Choice = order.Choice;
        ShowCursor(pixel);
        return true;
    }

    /// <summary>Resolve again on this observation. False leaves the right click to the host.</summary>
    public bool TryContextOrder(FrameExchange.FrameLease frame, uint player, ReadOnlySpan<EntityId> selected,
        TargetHit hit, InputModifiers modifiers = InputModifiers.None)
    {
        if (Active) return false;
        if (ShowingContext) HideCursor();
        if (_input.ResolveContextOrder(frame, player, selected, hit, modifiers) is not { } order) return false;
        _submit(player, order.Command);
        return true;
    }
    public string? Label => _input.Button?.Binding.Label;
    public TargetChoice Choice { get; private set; }

    public void Activate(uint player, UnitActionRequest request)
    {
        HideCursor();
        if (_input.Begin(player, request.Button, request.Recipients, request.Queued) is { } command)
            _submit(player, command);
    }

    public void Refresh(FrameExchange.FrameLease frame, uint player, ReadOnlySpan<EntityId> selected)
    {
        if (Active && !_input.Refresh(frame, player, selected)) HideCursor();
    }

    public void Hover(FrameExchange.FrameLease frame, uint player, TargetHit hit, Vector2 pixel, bool shift = false)
    {
        Choice = _input.Preview(frame, player, hit, shift);
        if (!Active) { HideCursor(); return; }
        ShowCursor(pixel);
    }

    private void ShowCursor(Vector2 pixel)
    {
        _cursor.Position = _cursor.GetParent<Control>().GetGlobalTransformWithCanvas().AffineInverse() * pixel;
        _cursor.Show();
        _cursor.QueueRedraw();
    }

    /// <summary>A rejected click consumes input but leaves the tool armed. Re-pick on the current frame.</summary>
    public void Confirm(FrameExchange.FrameLease frame, uint player, TargetHit hit, bool shift = false)
    {
        var command = _input.Confirm(frame, player, hit, shift);
        HideCursor();
        if (command.HasValue) _submit(player, command.Value);
    }

    private void Draw()
    {
        if (!Active && !ShowingContext) return;
        if ((_contextCursor ?? _input.Cursor) is GodotCursor cursor) cursor.Draw(_cursor, Choice);
        else _cursor.DrawArc(Vector2.Zero, 12, 0, Mathf.Tau, 32, Choice.Valid ? Colors.White : Colors.OrangeRed, 2, true);
        if (!string.IsNullOrEmpty(Choice.Hint))
        {
            var font = ThemeDB.FallbackFont;
            string hint = LocalizeHint?.Invoke(Choice.Hint) ?? Choice.Hint;
            var size = font.GetStringSize(hint, fontSize: 14);
            var view = _cursor.GetViewportRect().Size;
            var at = new Vector2(Math.Min(18, view.X - _cursor.GlobalPosition.X - size.X - 12),
                _cursor.GlobalPosition.Y < view.Y - 48 ? 28 : -24);
            _cursor.DrawStringOutline(font, at, hint, fontSize: 14, size: 4, modulate: Colors.Black);
            _cursor.DrawString(font, at, hint, fontSize: 14);
        }
    }

    public void HideCursor()
    {
        _contextCursor = null;
        _cursor.Hide();
        Choice = default;
    }

    public bool Cancel()
    {
        HideCursor();
        return _input.Cancel();
    }

    public void Dispose()
    {
        _input.Dispose();
        if (!GodotObject.IsInstanceValid(_cursor) || _cursor.IsQueuedForDeletion()) return;
        _cursor.Draw -= Draw;
        _cursor.QueueFree();
    }
}
