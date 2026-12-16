using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class HudTiles
{
    private readonly Dictionary<string, Texture2D> _icons = [];

    internal static Texture2D RadarAtlas()
    {
        const string path = "res://resources/ui/radar-contacts.png";
        if (ResourceLoader.Exists(path)) return GD.Load<Texture2D>(path);
        using var stream = typeof(HudTiles).Assembly.GetManifestResourceStream("hud/radar-contacts.png")
            ?? throw new InvalidOperationException("Missing radar contact atlas.");
        using var image = new Image();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (image.LoadPngFromBuffer(bytes) != Error.Ok) throw new InvalidDataException(path);
        return ImageTexture.CreateFromImage(image);
    }

    internal Texture2D Glyph(string name)
    {
        if (_icons.TryGetValue(name, out var glyph)) return glyph;
        string path = $"res://resources/ui/hud/{name}.svg";
        if (ResourceLoader.Exists(path)) glyph = GD.Load<Texture2D>(path);
        else
        {
            // Hosts with a different res:// root can embed the same SVGs.
            using var stream = typeof(HudTiles).Assembly.GetManifestResourceStream($"hud/{name}.svg")
                ?? throw new InvalidOperationException($"Missing HUD icon {name}.");
            using var reader = new StreamReader(stream);
            using var image = new Image();
            if (image.LoadSvgFromString(reader.ReadToEnd()) != Error.Ok) throw new InvalidDataException(path);
            glyph = ImageTexture.CreateFromImage(image);
        }
        return _icons[name] = glyph;
    }

    internal Texture2D ActionIcon(ActionButtonBinding binding) => binding.Icon is { } icon
        ? GD.Load<Texture2D>(icon) : Glyph(binding.Id switch
        {
            "repair" => "action-repair",
            "capture" => "action-capture",
            "build" => "ability-build",
            "grenade" => "ability-grenade",
            "harvest" => "ability-harvest",
            "satellite-recon" => "ability-satellite-recon",
            "artillery-support" => "order-force-fire",
            _ => "action-scan"
        });

    internal static Button HudTile(Texture2D? icon, string name, string badge = "", int size = 44, int iconWidth = 22)
    {
        var button = new Button { Icon = icon, ExpandIcon = true, IconAlignment = HorizontalAlignment.Center,
            AccessibilityName = name, CustomMinimumSize = new(size, size), FocusMode = Control.FocusModeEnum.None };
        button.AddThemeConstantOverride("icon_max_width", iconWidth);
        if (badge.Length > 0) AddHudBadge(button).Text = badge;
        return button;
    }

    internal static Label AddHudBadge(Button button)
    {
        var label = new Label { HorizontalAlignment = HorizontalAlignment.Right, MouseFilter = Control.MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", 10);
        button.AddChild(label);
        label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        label.OffsetRight = -4;
        label.OffsetTop = 1;
        return label;
    }

    internal static Button CatalogueTile(string text, Texture2D? icon)
    {
        var button = new Button { Text = text, Icon = icon, ExpandIcon = true, FocusMode = Control.FocusModeEnum.None,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        button.CustomMinimumSize = new(76, 64);
        button.IconAlignment = HorizontalAlignment.Center;
        button.VerticalIconAlignment = VerticalAlignment.Top;
        button.AddThemeConstantOverride("icon_max_width", 32);
        button.AddThemeFontSizeOverride("font_size", 11);
        return button;
    }

    internal static void BindProduct(Button button, Action<bool, bool> activate)
    {
        button.GuiInput += input =>
        {
            if (button.Disabled || input is not InputEventMouseButton { Pressed: true } click ||
                click.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
            activate(click.ButtonIndex == MouseButton.Right, click.ShiftPressed);
            button.AcceptEvent();
        };
    }

    internal static ProgressBar AddHudProgress(Button button)
    {
        var bar = new ProgressBar { ShowPercentage = false, MouseFilter = Control.MouseFilterEnum.Ignore,
            AnchorTop = 1, AnchorBottom = 1, AnchorRight = 1, OffsetTop = -5, OffsetBottom = -2, OffsetLeft = 3, OffsetRight = -3 };
        button.AddChild(bar);
        return bar;
    }

    internal static Button TerminalButton(string text, string tooltip, Action action)
    {
        var button = new Button { Text = text, TooltipText = tooltip, FocusMode = Control.FocusModeEnum.None };
        button.Pressed += action;
        return button;
    }

    internal void AddOrders(MatchText text, Container row, Dictionary<UnitActionKind, Button> buttons, Action<UnitActionKind, bool> activate)
    {
        Add(UnitActionKind.AttackMove, "attack-move", "orders.a-attack-a-target-or-attack", "order-attack-move");
        Add(UnitActionKind.Stop, "stop", "orders.s-stop-and-clear-orders", "order-stop");
        Add(UnitActionKind.Defend, "defend", "orders.d-guard-an-area-or-escort", "order-defend");
        Add(UnitActionKind.ForceFire, "force-fire", "orders.f-keep-firing-at-a-location", "order-force-fire");
        Add(UnitActionKind.Patrol, "patrol", "orders.g-patrol-shift-left-click-to", "order-patrol");

        void Add(UnitActionKind kind, string key, string tooltip, string icon)
        {
            var button = HudTile(Glyph(icon), "");
            var badge = AddHudBadge(button);
            text.Bind(() =>
            {
                badge.Text = Hotkeys.Label(key);
                button.AccessibilityName = button.TooltipText = Loc.Text(tooltip);
            });
            button.Pressed += () => activate(kind, Input.IsPhysicalKeyPressed(Key.Shift));
            buttons.Add(kind, button);
            row.AddChild(button);
        }
    }

    internal static VBoxContainer GlobalPanel(Node parent)
    {
        var panel = new VBoxContainer { Name = "GlobalActionPanel", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        if (parent is CanvasLayer) panel.Theme = TerminalStyle.CreateTheme();
        parent.AddChild(panel);
        panel.AnchorTop = panel.AnchorBottom = 0.28f;
        panel.OffsetLeft = 12;
        return panel;
    }
}
