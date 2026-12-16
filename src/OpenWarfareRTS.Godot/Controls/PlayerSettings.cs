using Godot;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>Local preferences only. Switching pages keeps the controls and their pending edits alive.</summary>
internal sealed class PlayerSettings
{
    internal VBoxContainer General { get; }
    internal VBoxContainer Camera { get; }
    internal VBoxContainer Graphics { get; }
    internal VBoxContainer Interface { get; }
    internal VBoxContainer Ranges { get; }
    internal VBoxContainer Alerts { get; }

    internal PlayerSettings(VBoxContainer parent, Action saveLanguage, Action refreshLanguage, Action? refreshKeys = null,
        Action<VBoxContainer>? addControls = null)
    {
        var layout = new HBoxContainer { Name = "PlayerSettings", CustomMinimumSize = new(0, 316) };
        layout.AddThemeConstantOverride("separation", 20);
        parent.AddChild(layout);
        var categories = new VBoxContainer { Name = "SettingsCategories", CustomMinimumSize = new(170, 0) };
        categories.AddThemeConstantOverride("separation", 7);
        layout.AddChild(categories);
        layout.AddChild(new VSeparator());
        var content = new VBoxContainer { CustomMinimumSize = new(410, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        layout.AddChild(content);

        var group = new ButtonGroup();
        var active = TerminalStyle.Box(new("#104654"), new("#67dacc"), 12);
        active.BorderWidthLeft = 4;
        var normal = TerminalStyle.Box(new("#10252f"), new("#284550"), 12);
        var hover = TerminalStyle.Box(new("#1a3b46"), new("#588c96"), 12);
        foreach (var style in new[] { normal, hover, active })
            style.ContentMarginTop = style.ContentMarginBottom = 7;
        General = Page("General", Loc.Text("settings.general"));
        addControls?.Invoke(Page("Controls", Loc.Text("settings.controls")));
        Camera = Page("Camera", Loc.Text("settings.camera"));
        var keys = Page("Hotkeys", Loc.Text("hotkeys.title"));
        _ = new HotkeyEditor(keys, () => { saveLanguage(); refreshKeys?.Invoke(); });
        Graphics = Page("Graphics", Loc.Text("settings.graphics"));
        Interface = Page("Interface", Loc.Text("settings.interface"));
        Ranges = Page("Ranges", Loc.Text("settings.ranges"));
        Alerts = Page("Alerts", Loc.Text("settings.alerts"));
        Loc.AddSettings(this, saveLanguage, refreshLanguage);

        VBoxContainer Page(string id, string title)
        {
            bool first = categories.GetChildCount() == 0;
            var button = new Button
            {
                Name = "Settings" + id, Text = title, Alignment = HorizontalAlignment.Left,
                ToggleMode = true, ButtonGroup = group, ButtonPressed = first,
                CustomMinimumSize = new(0, 38)
            };
            button.AddThemeStyleboxOverride("normal", normal);
            button.AddThemeStyleboxOverride("hover", hover);
            button.AddThemeStyleboxOverride("pressed", active);
            button.AddThemeStyleboxOverride("hover_pressed", active);
            button.AddThemeColorOverride("font_pressed_color", new("#90f5e5"));
            categories.AddChild(button);
            var page = new VBoxContainer { Name = id + "Preferences", Visible = first };
            page.AddThemeConstantOverride("separation", 10);
            content.AddChild(page);
            button.Pressed += () =>
            {
                void SelectPage()
                {
                    button.ButtonPressed = true;
                    foreach (Control child in content.GetChildren()) child.Visible = child == page;
                }
                if (page.Visible || HotkeyEditor.ConfirmLeave(SelectPage)) SelectPage();
                else categories.GetNode<Button>("SettingsHotkeys").ButtonPressed = true;
            };
            return page;
        }
    }
}
