using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Missing local keys follow the current game's presentation settings.</summary>
internal sealed class AlertPreferences
{
    internal PresentationSettings Defaults { get; set; } = new();
    private int? _events, _sound;
    internal int EventSeconds => _events ?? Defaults.EventIntervalSeconds;
    internal int SoundSeconds => _sound ?? Defaults.SoundIntervalSeconds;

    internal void Load(ConfigFile file)
    {
        int? Read(string key, int min)
        {
            long value = file.GetValue("alerts", key, -1).AsInt64();
            return value >= min && value <= 60 ? (int)value : null;
        }
        _events = Read("event_seconds", 1);
        _sound = Read("sound_seconds", 0);
    }

    internal void Save(ConfigFile file)
    {
        void Write(string key, int? value)
        {
            if (value.HasValue) file.SetValue("alerts", key, value.Value);
            else if (file.HasSectionKey("alerts", key)) file.EraseSectionKey("alerts", key);
        }
        Write("event_seconds", _events);
        Write("sound_seconds", _sound);
    }

    internal void AddSettings(VBoxContainer controls, Action save)
    {
        void Choice(string label, string name, int fallback, int? current, bool mute, Action<int?> set)
        {
            static string Format(int n) => n == 0 ? Loc.Text("settings.muted") : Loc.Format("settings.seconds", n);
            int[] seconds = [1, 2, 3, 4, 5, 8, 10, 15, 20, 30, 60];
            if (mute) seconds = [0, .. seconds];
            if (current is int value && !seconds.Contains(value)) seconds = seconds.Append(value).Order().ToArray();
            MatchMenu.AddChoice(controls, label, name,
                [Loc.Format("settings.default", Format(fallback)), .. seconds.Select(Format)],
                current is int n ? Array.IndexOf(seconds, n) + 1 : 0,
                index => { set(index == 0 ? null : seconds[index - 1]); save(); });
        }
        Choice(Loc.Text("settings.group-nearby-events-within"), "EventInterval", Defaults.EventIntervalSeconds, _events, false, n => _events = n);
        Choice(Loc.Text("settings.time-between-announcements"), "SoundInterval", Defaults.SoundIntervalSeconds, _sound, true, n => _sound = n);
    }
}
