using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using static OpenWarfareRTS.Godot.Controls.HudTiles;

namespace OpenWarfareRTS.Godot.Controls;

/// <summary>The match overlay is independent of the scene projection, input authority and session transport.</summary>
internal sealed class TerminalHud
{
    internal static readonly Color ActiveColor = new("#72e5f4");
    internal const int FooterHeight = 278, BuildWidth = 272, QueueTileSize = 48, UnitWidth = 374, HudMargin = 12;
    private readonly Func<int, int>? _fitCargo;
    private bool _rightHud = true;
    internal Control Root { get; }
    internal PanelContainer Radar { get; }
    internal PanelContainer BottomResources { get; }
    private VBoxContainer RadarContent { get; }
    private HBoxContainer Navigation { get; }
    private Button LayoutButton { get; }
    internal Label Resources { get; }
    internal Label Notice { get; }
    internal TerminalMinimap Minimap { get; }
    internal HBoxContainer UnitDock { get; }
    internal VBoxContainer Unit { get; }
    internal ScrollContainer Types { get; }
    internal HBoxContainer TypeRow { get; }
    internal PanelContainer UnitCard { get; }
    internal TextureRect Portrait { get; }
    internal Label Selection { get; }
    internal ProgressBar Health { get; }
    internal GridContainer Actions { get; }
    internal GridContainer Orders { get; }
    internal Label MixedStances { get; }
    internal StancePanel Stances { get; }
    internal BoxContainer Production { get; }
    internal VBoxContainer Shortcuts { get; }
    internal ScrollContainer QueueScroll { get; }
    internal BoxContainer QueueRow { get; }
    internal PanelContainer BuildPanel { get; }
    internal Label BuildTitle { get; }
    private ScrollContainer BuildScroll { get; }
    internal GridContainer BuildCards { get; }

    internal TerminalHud(MatchText text, CanvasLayer layer, List<Control> panels, HudTiles tiles, Func<uint, Color> team,
        Control navigation, Action toggleLayout, Dictionary<UnitActionKind, Button> buttons,
        Action<UnitActionKind, bool> activate, OrderActions actions, bool hasPings,
        TextureRect? portrait = null, bool northUp = false, Func<int, int>? fitCargo = null)
    {
        _fitCargo = fitCargo;
        Root = new Control { Name = "MatchHud", Theme = TerminalStyle.CreateTheme(), MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(Root);
        Root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        Radar = new PanelContainer { Name = "Radar" };
        Root.AddChild(Radar);
        panels.Add(Radar);
        var radar = RadarContent = new VBoxContainer();
        Radar.AddChild(radar);
        Resources = new Label { Text = Loc.Text("hud.credits-power"), TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        radar.AddChild(Resources);
        Minimap = new TerminalMinimap { TeamColor = team, NorthUp = northUp, CustomMinimumSize = new(0, 144), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        text.Bind(() => Minimap.TooltipText = Loc.Text("hud.minimap-help") +
            (hasPings ? Loc.Text("orders.alt-left-click-ping-allies") : ""));
        radar.AddChild(Minimap);
        var nav = Navigation = new HBoxContainer();
        radar.AddChild(nav);
        panels.Add(nav);
        nav.AddChild(navigation);
        LayoutButton = TerminalButton("", "", toggleLayout);
        text.Bind(() =>
        {
            LayoutButton.TooltipText = Loc.Text("hud.move-the-panel-f10");
            UpdateLayoutLabel();
        });
        nav.AddChild(LayoutButton);

        BottomResources = new PanelContainer { Name = "Resources", Visible = false };
        Root.AddChild(BottomResources);
        BottomResources.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        BottomResources.OffsetLeft = -272;
        BottomResources.OffsetTop = HudMargin;
        BottomResources.OffsetRight = -HudMargin;
        BottomResources.OffsetBottom = 44;
        panels.Add(BottomResources);

        Notice = new Label { Position = new(12, 12), Size = new(360, 0), MouseFilter = Control.MouseFilterEnum.Ignore,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        Root.AddChild(Notice);
        UnitDock = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        UnitDock.AddThemeConstantOverride("separation", HudMargin / 2);
        Root.AddChild(UnitDock);
        Unit = new VBoxContainer { Name = "UnitHud", Visible = false, CustomMinimumSize = new(UnitWidth, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkEnd, MouseFilter = Control.MouseFilterEnum.Ignore };
        UnitDock.AddChild(Unit);
        Types = new ScrollContainer { Visible = false, VerticalScrollMode = ScrollContainer.ScrollMode.Disabled };
        Unit.AddChild(Types);
        TypeRow = new HBoxContainer();
        Types.AddChild(TypeRow);
        panels.Add(Types);

        UnitCard = new PanelContainer();
        Unit.AddChild(UnitCard);
        panels.Add(UnitCard);
        var card = new HBoxContainer();
        UnitCard.AddChild(card);
        var details = new VBoxContainer { CustomMinimumSize = new(114, 0) };
        card.AddChild(details);
        Portrait = portrait ?? new TextureRect { CustomMinimumSize = new(0, 55), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
        details.AddChild(Portrait);
        Selection = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 4,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        details.AddChild(Selection);
        Health = new ProgressBar { CustomMinimumSize = new(0, 5), ShowPercentage = false };
        details.AddChild(Health);

        var controls = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        card.AddChild(controls);
        Actions = new GridContainer { Columns = 5, Visible = false };
        controls.AddChild(Actions);
        Orders = new GridContainer { Columns = 5 };
        controls.AddChild(Orders);
        tiles.AddOrders(text, Orders, buttons, activate);
        var stances = new GridContainer { Name = "Stances", Columns = 5 };
        controls.AddChild(stances);
        Stances = new(stances, binding =>
        {
            var button = HudTile(tiles.Glyph(binding.Icon), "", "", 44, 18);
            var badge = AddHudBadge(button);
            text.Bind(() =>
            {
                button.AccessibilityName = binding.Label;
                badge.Text = Hotkeys.Label(binding.Shortcut);
                button.TooltipText = Hotkeys.Hint(binding.Label, binding.Shortcut);
            });
            return button;
        }, actions, ActiveColor);
        MixedStances = new Label { Visible = false };
        text.Bind(() => MixedStances.Text = Loc.Text("hud.mixed-stances"));
        controls.AddChild(MixedStances);

        Production = new BoxContainer { Name = "ProductionHud",
            MouseFilter = Control.MouseFilterEnum.Ignore };
        Root.AddChild(Production);
        QueueScroll = new ScrollContainer { Visible = false, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin, FollowFocus = false };
        Production.AddChild(QueueScroll);
        panels.Add(QueueScroll);
        QueueRow = new BoxContainer { Name = "ProductionQueue" };
        QueueScroll.AddChild(QueueRow);

        var buildColumn = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkBegin, MouseFilter = Control.MouseFilterEnum.Ignore };
        Production.AddChild(buildColumn);
        Shortcuts = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        buildColumn.AddChild(Shortcuts);
        BuildPanel = new PanelContainer { CustomMinimumSize = new(BuildWidth, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin, Visible = false };
        buildColumn.AddChild(BuildPanel);
        panels.Add(BuildPanel);
        var catalogue = new VBoxContainer();
        BuildPanel.AddChild(catalogue);
        BuildTitle = TerminalStyle.Heading(Loc.Text("hud.construction-and-upgrades"));
        catalogue.AddChild(BuildTitle);
        BuildScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        catalogue.AddChild(BuildScroll);
        BuildCards = new GridContainer { Columns = 3 };
        BuildScroll.AddChild(BuildCards);
        Root.Resized += Resize;
    }

    private void UpdateLayoutLabel() =>
        LayoutButton.Text = _rightHud ? Loc.Text("hud.move-panel-down") : Loc.Text("hud.move-panel-right");

    internal void ShowResources(PlayerPose player, string name)
    {
        Resources.Text = Loc.Format("hud.resource-bar", name, player.Credits, player.EnergyProduced, player.EnergyConsumed);
        Resources.TooltipText = Loc.Format("hud.resource-tooltip", name, player.Credits, player.EnergyProduced, player.EnergyConsumed);
        Resources.Modulate = player.LowPower ? new Color("#efbb60") : Colors.White;
    }

    internal void ShowSelection(bool selected, bool project, string text, int health, int maximum)
    {
        Unit.Visible = selected || project;
        UnitCard.Visible = selected;
        Selection.Text = Selection.TooltipText = text;
        Health.Visible = selected;
        if (!selected) return;
        Health.MaxValue = maximum;
        Health.Value = health;
    }

    internal void Layout(bool right)
    {
        _rightHud = right;
        Resize();
    }

    private void Resize()
    {
        const int radarWidth = 224;
        const int productionLeft = HudMargin * 2 + radarWidth;
        int cargoSpace = (int)Root.Size.X - UnitWidth - 3 * 80 - HudMargin * 2 - (_rightHud ? 0 : productionLeft);
        int cargoWidth = _fitCargo?.Invoke(cargoSpace) ?? 0;
        int unitWidth = UnitWidth + (cargoWidth > 0 ? cargoWidth + HudMargin / 2 : 0);
        int productionRight = unitWidth + HudMargin * 2;
        var radar = Radar;
        radar.SetAnchorsAndOffsetsPreset(_rightHud ? Control.LayoutPreset.TopRight : Control.LayoutPreset.BottomLeft);
        radar.OffsetLeft = _rightHud ? -358 : HudMargin;
        radar.OffsetRight = _rightHud ? -HudMargin : HudMargin + radarWidth;
        radar.OffsetTop = _rightHud ? HudMargin : -204;
        radar.OffsetBottom = _rightHud ? 240 : -HudMargin;

        var resourceParent = _rightHud ? (Control)RadarContent : BottomResources;
        var navParent = _rightHud ? (Control)RadarContent : Root;
        if (Resources.GetParent() != resourceParent)
        {
            Resources.Reparent(resourceParent, false);
            resourceParent.MoveChild(Resources, 0);
            Navigation.Reparent(navParent, false);
            if (!_rightHud)
            {
                Navigation.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
                Navigation.Position = new(HudMargin, HudMargin);
            }
        }
        BottomResources.Visible = !_rightHud;
        Notice.Position = new(HudMargin, _rightHud ? HudMargin : 46);

        var unit = UnitDock;
        unit.SetAnchorsAndOffsetsPreset(_rightHud ? Control.LayoutPreset.BottomLeft : Control.LayoutPreset.BottomRight);
        unit.GrowVertical = Control.GrowDirection.Begin;
        unit.OffsetLeft = _rightHud ? HudMargin : -(unitWidth + HudMargin);
        unit.OffsetRight = unit.OffsetLeft + unitWidth;
        unit.OffsetTop = unit.OffsetBottom = -HudMargin;
        Types.SizeFlagsHorizontal = _rightHud ? Control.SizeFlags.ShrinkBegin : Control.SizeFlags.ShrinkEnd;

        var production = Production;
        production.Vertical = !_rightHud;
        production.Alignment = _rightHud ? BoxContainer.AlignmentMode.End : BoxContainer.AlignmentMode.Begin;
        production.SetAnchorsAndOffsetsPreset(_rightHud ? Control.LayoutPreset.TopRight : Control.LayoutPreset.BottomWide);
        production.GrowVertical = _rightHud ? Control.GrowDirection.End : Control.GrowDirection.Begin;
        production.OffsetLeft = _rightHud ? -(BuildWidth + QueueTileSize + 36) : productionLeft;
        production.OffsetRight = _rightHud ? -HudMargin : -productionRight;
        production.OffsetTop = production.OffsetBottom = _rightHud ? 252 : -HudMargin;

        QueueRow.Vertical = _rightHud;
        QueueScroll.HorizontalScrollMode = _rightHud ? ScrollContainer.ScrollMode.Disabled : ScrollContainer.ScrollMode.Auto;
        QueueScroll.VerticalScrollMode = _rightHud ? ScrollContainer.ScrollMode.Auto : ScrollContainer.ScrollMode.Disabled;
        QueueScroll.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        BuildCards.Columns = _rightHud ? 3 : Math.Clamp(((int)Root.Size.X - productionLeft - productionRight - 28) / 80, 3, 6);
        BuildPanel.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        BuildPanel.CustomMinimumSize = new(_rightHud ? BuildWidth : 0, 0);
        UpdateLayoutLabel();
        FitProduction();
    }

    internal void FitProduction()
    {
        int cards = BuildCards.GetChildren().Count(node => ((Control)node).Visible);
        int columns = BuildCards.Columns;
        int queueCount = QueueRow.GetChildCount();
        int tileSpan = queueCount * (QueueTileSize + 4);
        int bottomQueueWidth = Math.Max(BuildWidth, (int)Production.Size.X);
        int height = _rightHud ? Math.Max(68, (int)Root.Size.Y - 264) : FooterHeight - (queueCount == 0 ? 12 : 72);
        BuildPanel.Visible = cards > 0;
        int selectorHeight = (int)Shortcuts.GetCombinedMinimumSize().Y;
        BuildScroll.CustomMinimumSize = new(0, Math.Min(Math.Max(68, height - 42 - selectorHeight), (cards + columns - 1) / columns * 68));
        QueueScroll.CustomMinimumSize = _rightHud
            ? new(QueueTileSize + 12, Math.Min(height, tileSpan))
            : new(Math.Min(bottomQueueWidth, tileSpan), QueueTileSize + (tileSpan > bottomQueueWidth ? 10 : 0));
    }

}
