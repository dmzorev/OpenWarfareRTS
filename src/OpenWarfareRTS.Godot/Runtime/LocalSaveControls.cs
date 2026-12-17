using Godot;
using OpenWarfareRTS.Game;

namespace OpenWarfareRTS.Godot;

/// <summary>Scene-thread quick slots for the active recipe. The host takes ownership of a
/// replacement only after its first frame and planners are ready.</summary>
public sealed class LocalSaveControls
{
    private readonly Node _parent;
    private readonly Func<LocalMatchSession?> _current;
    private readonly Action<LocalMatchSession> _replace;
    private readonly string _directory;
    private readonly Label _notice = new()
    {
        Name = "SaveNotice", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore,
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private ulong _hideAt;
    private long _retryAt;
    private LocalMatchSession? _observed;
    public bool Busy { get; private set; }
    public bool English { get; set; }
    private string T(string ru, string en) => English ? en : ru;

    public LocalSaveControls(Node parent, Func<LocalMatchSession?> current, Action<LocalMatchSession> replace,
        bool english = false, string directory = "user://saves")
    {
        (_parent, _current, _replace, English) = (parent, current, replace, english);
        _directory = ProjectSettings.GlobalizePath(directory);
        var layer = new CanvasLayer { Name = "LocalSaves", Layer = 82 };
        parent.AddChild(layer);
        layer.AddChild(_notice);
        _notice.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        _notice.OffsetTop = 55;
        _notice.AddThemeConstantOverride("outline_size", 6);
        _notice.AddThemeColorOverride("font_outline_color", Colors.Black);
    }

    /// <summary>For hosts that reset their entire presentation when going back in time.</summary>
    public static void ReloadScene<T>(T current, Action<T> initialize) where T : Node
    {
        var next = GD.Load<PackedScene>(current.SceneFilePath).Instantiate<T>();
        try
        {
            initialize(next);
            if (current.GetTree().ChangeSceneToNode(next) != Error.Ok)
                throw new InvalidOperationException("Cannot restore match scene.");
        }
        catch { next.Free(); throw; }
    }

    public bool HandleKey(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: true, AltPressed: false, MetaPressed: false } key ||
            _current() == null) return false;
        var code = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        if (code == Key.F5 && !key.ShiftPressed) Save();
        else if (code == Key.F9) Load(key.ShiftPressed);
        else return false;
        _parent.GetViewport().SetInputAsHandled();
        return true;
    }

    public void Save() => Run(load: false, automatic: false);
    public void Load(bool automatic = false) => Run(load: true, automatic);

    public void Update(long publishedTick)
    {
        if (_notice.Visible && Time.GetTicksMsec() >= _hideAt) _notice.Hide();
        if (Busy || _current() is not { IsFinished: false } session) return;
        if (_observed != session) { _observed = session; _retryAt = 0; }
        long interval = 120L * session.Match.Recipe.TickRate;
        if (publishedTick >= _retryAt && publishedTick - session.LastAutosaveTick >= interval)
        {
            _retryAt = publishedTick + interval;
            Run(load: false, automatic: true, publishedTick, interval);
        }
    }

    private void Notice(string text)
    {
        _notice.Text = text;
        _notice.Show();
        _hideAt = Time.GetTicksMsec() + 3500;
    }

    private async void Run(bool load, bool automatic, long tick = 0, long interval = 0)
    {
        if (Busy || _current() is not { } session || (!load && session.IsFinished)) return;
        Busy = true;
        LocalMatchSession? replacement = null;
        bool Active() => GodotObject.IsInstanceValid(_parent) && _parent.IsInsideTree() && _current() == session;
        try
        {
            string path = Path.Combine(_directory, session.Match.Recipe.Digest + (automatic ? ".auto.owsv" : ".owsv"));
            if (load)
            {
                var save = await Task.Run(() => LocalMatchSave.ReadFile(path));
                if (!Active()) return;
                replacement = session.Match.ResumeLocal(save, session.Options with { StartPaused = true });
                await replacement.Ready;
                if (!Active()) return;
                replacement.SetPlayback(session.PlaybackSpeed, session.IsPaused);
                Notice(T($"Матч загружен · тик {save.Tick}", $"Match loaded · tick {save.Tick}"));
                _replace(replacement);
                replacement = null;
            }
            else
            {
                if (automatic)
                {
                    if (!await session.TryAutosaveAsync(path, tick, interval)) return;
                }
                else await session.SaveAsync(path);
                if (Active()) Notice(automatic ? T("Автосохранение", "Autosaved") : T("Матч сохранён", "Match saved"));
            }
        }
        catch (Exception error)
        {
            if (!Active()) return;
            GD.PushWarning(error.Message);
            Notice(error is NotSupportedException ? T("ИИ не поддерживает сохранения", "AI does not support saves")
                : error is FileNotFoundException or DirectoryNotFoundException
                ? T("Сохранение для этого матча не найдено", "No save for this match")
                : load ? T("Не удалось загрузить матч", "Could not load match") : T("Не удалось сохранить матч", "Could not save match"));
        }
        finally
        {
            replacement?.Dispose();
            Busy = false;
        }
    }
}
