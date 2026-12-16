using OpenWarfareRTS.Godot.Controls;
using System;
using System.IO;
using Godot;
using OpenWarfareRTS.Network;

public sealed partial class MatchSetupScreen
{
    public event Action<string>? ReplayRequested;
    private VBoxContainer _replayRows = null!;
    private readonly Label _replayMessage = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    internal void OpenReplayPage() => ShowPage("replays");
    private void BuildReplays()
    {
        var box = Page("replays", Loc.Text("replays.match-replays"));
        box.AddChild(new Label { Text = Loc.Text("replays.watch-recorded-matches-and-local-tests"), Modulate = new("#aab89b") });
        var scroll = new ScrollContainer { CustomMinimumSize = new(0, 300) }; box.AddChild(scroll);
        _replayRows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; scroll.AddChild(_replayRows);
        box.AddChild(_replayMessage); box.AddChild(Button(Loc.Text("network.refresh"), RefreshReplays));
    }
    private void RefreshReplays()
    {
        foreach (var child in _replayRows.GetChildren()) { _replayRows.RemoveChild(child); child.QueueFree(); }
        string directory = ProjectSettings.GlobalizePath("user://network"); Directory.CreateDirectory(directory);
        var files = Directory.EnumerateFiles(directory, "*.journal").Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc).Take(100).ToArray();
        _replayMessage.Text = files.Length == 0 ? Loc.Text("replays.no-replays-yet-completed-recordings-will") : Loc.Text("replays.install-the-original-map-and-content");
        foreach (var file in files)
        {
            string title = file.Name, detail = "", error = "";
            try
            {
                if (file.Length > 64 * 1024 * 1024) throw new InvalidDataException(Loc.Text("replays.size-limit-exceeded"));
                using var input = file.OpenRead(); var info = StarJournal.ReadInfo(input);
                if (info.Recipe.Length == 0) throw new InvalidDataException(Loc.Text("replays.original-scenario-settings-missing"));
                var options = MatchDocument.ReadReplay(info, info.Descriptor.ContentHash).Options;
                title = _mapChoices.FirstOrDefault(m => m.Map.Id == options.Map).Title ?? options.Map;
                detail = Loc.Format("replays.replay-time", file.LastWriteTime, info.Descriptor.TickRate, info.InitialState.Slots.Count(s => s.Controller != SlotController.None));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or System.Text.Json.JsonException) { error = e.Message; }
            var row = new HBoxContainer(); row.SetMeta("ReplayPath", file.FullName); _replayRows.AddChild(row);
            row.AddChild(new Label { Text = title + "\n" + (error == "" ? detail : Loc.Text("replays.unavailable") + error), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new(600, 46), ClipText = true, TooltipText = file.Name });
            var open = Button(Loc.Text("network.watch"), () => ReplayRequested?.Invoke(file.FullName)); open.Disabled = error != ""; row.AddChild(open);
        }
    }
}
