using Godot;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Godot;

/// <summary>Scene-thread overlay. Hosts own submission, playback and creation of a fresh session.</summary>
public sealed class MatchResults
{
    private readonly CanvasLayer _layer = new() { Name = "MatchResults", Layer = 80 };
    private readonly Button _entry = new() { Name = "MatchAction", Visible = false };
    private bool _english;
    private readonly Func<string, string>? _formatReason;
    private readonly Action<uint>? _surrender;
    private readonly Action? _rematch, _watch, _exit;
    private readonly bool _network;
    private Control? _dialog;
    private MatchProgress? _shown;
    private uint _player;
    private int _rate;

    /// <summary>Campaign hosts advance intermediate victories before Update. Keep failed loads retryable.</summary>
    public LocalSaveControls? CampaignSaves { get; init; }

    public bool Modal => _dialog != null && _layer.Visible;
    private string T(string ru, string en) => _english ? en : ru;

    public MatchResults(Node parent, Action<uint>? surrender, Action? rematch, Action? watch = null,
        Action? exit = null, bool network = false, bool english = false, Func<string, string>? formatReason = null)
    {
        (_surrender, _rematch, _watch, _exit, _network, _english) = (surrender, rematch, watch, exit, network, english);
        _formatReason = formatReason;
        parent.AddChild(_layer);
        _layer.AddChild(_entry);
        _entry.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        _entry.OffsetLeft = -148;
        _entry.OffsetRight = -12;
        _entry.OffsetTop = 64;
        _entry.OffsetBottom = 100;
        _entry.Pressed += Open;
    }

    public void Reset()
    {
        Close();
        _entry.Hide();
        _shown = null;
    }

    public void Update(MatchProgress? progress, uint player, int tickRate, bool enabled = true, bool? english = null)
    {
        _layer.Visible = enabled;
        bool changedLanguage = english.HasValue && _english != english.Value;
        if (!changedLanguage && _shown == progress && (_player == player || progress?.Outcome != null)) return;
        _english = english ?? _english;
        bool finished = _shown?.Outcome != progress?.Outcome && progress?.Outcome != null;
        Close();
        (_shown, _player, _rate) = (progress, player, tickRate);
        _entry.Text = progress?.Outcome != null ? T("Итоги", "Results") : T("Сдаться", "Surrender");
        var seat = progress?.Players.FirstOrDefault(p => p.PlayerId == player);
        _entry.Disabled = progress?.Outcome == null && seat?.EliminatedAt != null;
        if (_entry.Disabled)
            _entry.Text = seat?.Surrendered == true ? T("Вы сдались", "Surrendered") : T("Вы выбыли", "Eliminated");
        _entry.Visible = progress?.Outcome != null ||
            (_surrender != null && progress is { CanSurrender: true } && player != 0 && seat?.PlayerId == player);
        if (finished) Open();
    }

    private void Close()
    {
        _dialog?.Hide();
        _dialog?.QueueFree();
        _dialog = null;
    }

    private void Open()
    {
        if (_shown == null || _dialog != null) return;
        var shade = new ColorRect { Color = new Color("06121bd9"), Name = "MatchDialog" };
        _dialog = shade;
        _layer.AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer();
        shade.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer();
        center.AddChild(panel);
        var style = new StyleBoxFlat { BgColor = new("112631"), BorderColor = new("57c4ba"), BorderWidthTop = 3 };
        style.SetContentMarginAll(24);
        panel.AddThemeStyleboxOverride("panel", style);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        panel.AddChild(box);
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        actions.AddThemeConstantOverride("separation", 10);
        void Button(string name, string text, Action? action = null, bool close = true)
        {
            var button = new Button { Name = name, Text = text, CustomMinimumSize = new(110, 38) };
            actions.AddChild(button);
            button.Pressed += () => { if (close) Close(); action?.Invoke(); };
        }
        void Text(Control parent, string text, int size = 16, bool accent = false)
        {
            var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
            label.AddThemeColorOverride("font_color", new Color(accent ? "89ead8" : "dfebf0"));
            label.AddThemeFontSizeOverride("font_size", size);
            parent.AddChild(label);
        }

        if (_shown.Outcome is not { } result)
        {
            uint seat = _player;
            Text(box, T($"Сдаться за игрока {seat}?", $"Surrender as player {seat}?"), 24, true);
            Text(box, T("Все ваши объекты станут нейтральными.", "Your units and buildings will become neutral."));
            Button("CancelSurrender", T("Отмена", "Cancel"));
            Button("ConfirmSurrender", T("Сдаться", "Surrender"), () => _surrender?.Invoke(seat));
        }
        else
        {
            var winner = result.WinningTeam != 0 ? T($"Команда {result.WinningTeam}", $"Team {result.WinningTeam}")
                : T($"Игрок {result.WinningPlayer}", $"Player {result.WinningPlayer}");
            var me = _shown.Players.FirstOrDefault(p => p.PlayerId == _player);
            var title = result.IsDraw ? T("Ничья", "Draw") :
                (me.PlayerId == 0 ? T("Победитель", "Winner") : result.Won(_player, me.Team)
                    ? T("Победа", "Victory") : T("Поражение", "Defeat")) + "  ·  " + winner;
            bool completed = CampaignSaves != null && result.Won(_player, me.Team);
            if (completed) title = T("Кампания завершена", "Campaign complete");
            Text(box, title, 26, true);
            long seconds = result.Tick / _rate;
            string reason = result.Reason switch
            {
                "surrender" => T("Сдача", "Surrender"),
                "last-headquarters" when CampaignSaves != null => T("Цель уничтожена", "Objective destroyed"),
                "last-headquarters" => T("Потеря штаба", "Headquarters lost"),
                _ => _formatReason?.Invoke(result.Reason) ?? result.Reason
            };
            Text(box, $"{reason}  ·  {seconds / 60:00}:{seconds % 60:00}  ·  {T("тик", "tick")} {result.Tick}");
            if (_shown.Statistics is { } stats)
            {
                var table = new GridContainer { Columns = 6, Name = "MatchStatistics" };
                table.AddThemeConstantOverride("h_separation", 18);
                box.AddChild(table);
                foreach (string heading in new[] { T("Игрок", "Player"), T("Приказы", "Orders"), T("Создано", "Built"),
                    T("Потери", "Lost"), T("Захваты", "Captured"), T("Итог", "Result") })
                    Text(table, heading, 15, true);
                foreach (var row in stats.Players)
                {
                    Text(table, row.Team == 0 ? $"{row.PlayerId}" : $"{row.PlayerId}  ·  T{row.Team}", 16, _player == row.PlayerId);
                    Text(table, row.Commands.ToString());
                    Text(table, row.Produced.ToString());
                    Text(table, row.Lost.ToString());
                    Text(table, row.Captured.ToString());
                    Text(table, row.Surrendered ? T("Сдался", "Surrendered") : row.EliminatedAt != null ? T("Выбыл", "Eliminated") :
                        result.IsDraw ? "—" : result.Won(row.PlayerId, row.Team) ? T("Победа", "Won") : T("Поражение", "Lost"));
                }
            }
            if (CampaignSaves is { } saves)
            {
                if (!completed)
                {
                    if (_rematch != null) Button("RestartMission", T("Заново", "Restart"), _rematch);
                    Button("LoadMission", T("Загрузить", "Load save"), () => saves.Load(), close: false);
                    Button("LoadMissionAuto", T("Автосохранение", "Load autosave"), () => saves.Load(true), close: false);
                }
            }
            else
            {
                if (_rematch != null) Button("Rematch", _network ? T("Реванш в лобби", "Rematch lobby") : T("Реванш", "Rematch"), _rematch);
                if (_watch != null) Button("WatchJournal", T("Повтор", "Replay"), _watch);
                Button("ReviewMap", T("Карта", "Map"));
            }
            if (_exit != null) Button("ReturnToMenu", T("В меню", "Menu"), _exit);
        }
        box.AddChild(actions);
    }
}
