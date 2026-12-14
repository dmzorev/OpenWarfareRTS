using Godot;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class FullscreenMode
{
    private bool _windowedBorderless;
    private Window.ModeEnum _windowedMode = Window.ModeEnum.Windowed;
    internal bool Enabled { get; private set; }

    internal bool Set(Window window, bool enabled)
    {
        if (Enabled == enabled || DisplayServer.GetName() == "headless") return false;
        if (enabled)
        {
            _windowedMode = window.Mode == Window.ModeEnum.Maximized ? Window.ModeEnum.Maximized : Window.ModeEnum.Windowed;
            _windowedBorderless = window.Mode == Window.ModeEnum.Windowed && window.Borderless;
            window.Mode = Window.ModeEnum.ExclusiveFullscreen;
        }
        else
        {
            window.Mode = _windowedMode;
            window.Borderless = _windowedBorderless;
        }
        Enabled = enabled;
        return true;
    }
}
