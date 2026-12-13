using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System;
using Godot;
using OpenWarfareRTS.Content;

public partial class Sandbox
{
    private enum RangeMode { Hidden, Selected, Always }
    [Flags]
    private enum RangeOwners { Own = 1, Allies = 2, Neutral = 4, Enemies = 8 }
    private sealed class RangeStyle(string id, string label, Color fallback, SensorRangeStyleSettings defaults)
    {
        public readonly string Id = id, Label = label;
        public readonly Color DefaultColor = defaults.Color is null ? fallback : new(defaults.Color);
        public readonly RangeMode DefaultMode = (RangeMode)defaults.Mode;
        public Color? ColorOverride;
        public RangeMode? ModeOverride;
        public Color Color { get => ColorOverride ?? DefaultColor; set => ColorOverride = value; }
        public RangeMode Mode { get => ModeOverride ?? DefaultMode; set => ModeOverride = value; }
        public readonly RangeOwners Owners = defaults.Owners.Aggregate((RangeOwners)0, (mask, owner) => mask | (RangeOwners)owner);
        public bool Shows(bool selected, RangeOwners owner) => Mode != RangeMode.Hidden &&
            (Mode == RangeMode.Always || selected) && (Owners & owner) != 0;
    }
    private RangeStyle[] _rangeStyles = [];
    private void LoadRangeDefaults(SensorRangeSettings defaults)
    {
        var styles = new Dictionary<string, RangeStyle>(StringComparer.Ordinal)
        {
            ["jam"] = new("jam", "Глушение", new(1f, 0.72f, 0.25f, 0.65f), defaults.Jam),
            ["stealth"] = new("stealth", "Невидимость", new(0.2f, 0.95f, 1f, 0.75f), defaults.Stealth),
            ["radar"] = new("radar", "Радар", new(0.45f, 1f, 0.4f, 0.65f), defaults.Radar)
        };
        foreach (var (id, style) in defaults.Types.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            styles[id] = new(id, style.Label ?? id, styles.TryGetValue(id, out var previous) ? previous.DefaultColor : Colors.White, style);
        _rangeStyles = [.. styles.Values];
    }

    private void LoadRangeSettings(ConfigFile settings)
    {
        foreach (var style in _rangeStyles)
        {
            string section = "range_" + style.Id;
            if (settings.HasSectionKey(section, "mode")) style.Mode = (RangeMode)Math.Clamp((int)settings.GetValue(section, "mode"), 0, 2);
            if (settings.HasSectionKey(section, "color")) style.Color = (Color)settings.GetValue(section, "color");
        }
    }

    private void SaveRangeSettings(ConfigFile settings)
    {
        foreach (var style in _rangeStyles)
        {
            string section = "range_" + style.Id;
            if (style.ModeOverride is { } mode) settings.SetValue(section, "mode", (int)mode);
            if (style.ColorOverride is { } color) settings.SetValue(section, "color", color);
        }
    }

    private void AddRangeSettings(VBoxContainer menu)
    {
        var grid = new GridContainer { Name = "SensorRangeSettings", Columns = 3, Visible = false };
        menu.AddChild(TerminalButton("Радиусы действия…", "Цвета и режим показа", () => grid.Visible = !grid.Visible));
        menu.AddChild(grid);
        foreach (var style in _rangeStyles)
        {
            grid.AddChild(new Label { Text = style.Label });
            var mode = new OptionButton { FocusMode = Control.FocusModeEnum.None };
            foreach (string label in new[] { "Скрыты", "Выбранные", "Всегда" }) mode.AddItem(label);
            mode.Select((int)style.Mode);
            mode.ItemSelected += value => { style.Mode = (RangeMode)value; SaveTerminalSettings(); };
            grid.AddChild(mode);
            var color = new ColorPickerButton { Color = style.Color, CustomMinimumSize = new(44, 28) };
            color.ColorChanged += value => { style.Color = value; SaveTerminalSettings(); };
            grid.AddChild(color);
        }
    }
}
