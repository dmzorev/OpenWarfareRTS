using static OpenWarfareRTS.Godot.Controls.HudTiles;
using Godot;
using OpenWarfareRTS.Content;

namespace OpenWarfareRTS.Godot.Controls;

internal class RangePreferences
{
    internal sealed class RangeStyle(string id, string label, Color fallback, SensorRangeStyleSettings defaults)
    {
        public readonly string Id = id, Label = label;
        public readonly Color DefaultColor = defaults.Color is null ? fallback : new(defaults.Color);
        public readonly SensorRangeMode DefaultMode = defaults.Mode;
        public Color? ColorOverride;
        public SensorRangeMode? ModeOverride;
        public Color Color { get => ColorOverride ?? DefaultColor; set => ColorOverride = value; }
        public SensorRangeMode Mode { get => ModeOverride ?? DefaultMode; set => ModeOverride = value; }
        public readonly SensorRangeOwner Owners = defaults.Owners.Aggregate((SensorRangeOwner)0, (mask, owner) => mask | owner);
        public bool Shows(bool selected, SensorRangeOwner owner) => Mode != SensorRangeMode.Hidden &&
            (Mode == SensorRangeMode.Always || selected) && (Owners & owner) != 0;
    }
    internal RangeStyle[] Styles { get; private set; } = [];

    internal void LoadDefaults(SensorRangeSettings defaults)
    {
        var styles = new Dictionary<string, RangeStyle>(StringComparer.Ordinal)
        {
            ["jam"] = new("jam", "settings.jamming", new(1f, 0.72f, 0.25f, 0.65f), defaults.Jam),
            ["stealth"] = new("stealth", "settings.stealth", new(0.2f, 0.95f, 1f, 0.75f), defaults.Stealth),
            ["radar"] = new("radar", defaults.Radar.Label ?? "settings.radar", new(0.45f, 1f, 0.4f, 0.65f), defaults.Radar)
        };
        foreach (var (id, style) in defaults.Types.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            styles[id] = new(id, style.Label ?? id, styles.TryGetValue(id, out var previous) ? previous.DefaultColor : Colors.White, style);
        Styles = [.. styles.Values];
    }

    internal void Load(ConfigFile settings)
    {
        foreach (var style in Styles)
        {
            string section = "range_" + style.Id;
            if (settings.HasSectionKey(section, "mode")) style.Mode = (SensorRangeMode)Math.Clamp((int)settings.GetValue(section, "mode"), 0, 2);
            if (settings.HasSectionKey(section, "color")) style.Color = (Color)settings.GetValue(section, "color");
        }
    }

    internal void Save(ConfigFile settings)
    {
        foreach (var style in Styles)
        {
            string section = "range_" + style.Id;
            if (style.ModeOverride is { } mode) settings.SetValue(section, "mode", (int)mode);
            if (style.ColorOverride is { } color) settings.SetValue(section, "color", color);
        }
    }

    internal void AddSettings(VBoxContainer menu, Action save, UnitCatalog catalog)
    {
        var grid = BuildGrid(save, catalog);
        grid.Hide();
        var toggle = TerminalButton(Loc.Text("settings.range-indicators"), Loc.Text("settings.colors-and-visibility"), () => grid.Visible = !grid.Visible);
        toggle.Name = "ToggleRanges";
        menu.AddChild(toggle);
        menu.AddChild(grid);
    }

    internal GridContainer BuildGrid(Action save, UnitCatalog? catalog)
    {
        var grid = new GridContainer { Name = "SensorRangeSettings", Columns = 3 };
        foreach (var style in Styles)
        {
            if (catalog != null && style.Id is "jam" or "stealth" && !catalog.Units.Any(unit =>
                style.Id == "jam" ? unit.Sensors?.JamRange > 0 : unit.Sensors?.StealthRange > 0) &&
                !catalog.Presentations.Any(p => p.Ranges?.Any(r => r.Type == style.Id) == true)) continue;
            grid.AddChild(new Label { Text = Loc.Text(style.Label), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var mode = new OptionButton { Name = "Mode_" + style.Id, FocusMode = Control.FocusModeEnum.None };
            foreach (string label in new[] { Loc.Text("settings.hidden"), Loc.Text("settings.selected"), Loc.Text("settings.always") }) mode.AddItem(label);
            mode.Select((int)style.Mode);
            mode.ItemSelected += value => { style.Mode = (SensorRangeMode)value; save(); };
            grid.AddChild(mode);
            var color = new ColorPickerButton { Name = "Color_" + style.Id, Color = style.Color, CustomMinimumSize = new(44, 28) };
            color.ColorChanged += value => { style.Color = value; save(); };
            grid.AddChild(color);
        }
        return grid;
    }
}
