using Godot;

namespace OpenWarfareRTS.Godot.Controls;

public static class TerminalStyle
{
    private static readonly Color TerminalInk = new("#e2f1f3");
    private static readonly Color TerminalCyan = new("#72e5f4");
    private static readonly Color TerminalBorder = new("#426970");

    public static string AmmoStatus(Core.AmmoSnapshot ammo)
    {
        string result = "";
        for (int i = 0; i < ammo.Count; i++)
        {
            var pool = ammo[i];
            string label = pool.Id switch
            {
                "main" => ammo.Count == 1 ? Loc.Text("hud.ammo") : Loc.Text("hud.missiles"),
                "cannon" => Loc.Text("hud.cannon"),
                _ => pool.Id
            };
            result += $" · {label} {pool.Remaining}/{pool.Capacity}";
        }
        return ammo.SupplyRequested ? result + Loc.Text("hud.waiting-for-supplies") : result;
    }

    public static StyleBoxFlat Box(Color background, Color border, int padding = 6) => new()
    {
        BgColor = background, BorderColor = border,
        BorderWidthTop = 1, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1,
        CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
        ContentMarginLeft = padding, ContentMarginRight = padding, ContentMarginTop = padding, ContentMarginBottom = padding
    };

    public static Color TeamColor(uint owner) => owner switch
    {
        1 => new(0.14f, 0.52f, 1),
        2 => new(1, 0.20f, 0.16f),
        3 => new("#66bf53"),
        4 => new("#ffc149"),
        5 => new("#39d4c5"),
        6 => new("#a688f4"),
        7 => new("#fa872d"),
        8 => new("#ee8cb9"),
        _ => new(0.72f, 0.78f, 0.80f)
    };

    public static Theme CreateTheme()
    {
        var theme = new Theme { DefaultFontSize = 13 };
        theme.SetStylebox("panel", "PanelContainer", Box(new(0.055f, 0.095f, 0.11f), TerminalBorder, 8));
        theme.SetStylebox("normal", "Button", Box(new(0.083f, 0.16f, 0.18f), TerminalBorder, 4));
        theme.SetStylebox("hover", "Button", Box(new("#20424a"), TerminalCyan, 4));
        theme.SetStylebox("pressed", "Button", Box(new("#105565"), TerminalCyan, 4));
        theme.SetStylebox("disabled", "Button", Box(new("#142127"), new("#2c424a"), 4));
        theme.SetColor("font_color", "Button", TerminalInk);
        theme.SetColor("font_disabled_color", "Button", new("#788c93"));
        theme.SetColor("icon_disabled_color", "Button", new("#788c93"));
        theme.SetColor("font_color", "Label", TerminalInk);
        theme.SetStylebox("background", "ProgressBar", Box(new("#102128"), new("#355860"), 0));
        theme.SetStylebox("fill", "ProgressBar", Box(new("#4fc7da"), new("#4fc7da"), 0));
        return theme;
    }

    public static Label Heading(string text)
    {
        var heading = new Label { Text = text };
        heading.AddThemeColorOverride("font_color", TerminalCyan);
        heading.AddThemeFontSizeOverride("font_size", 13);
        return heading;
    }
}
