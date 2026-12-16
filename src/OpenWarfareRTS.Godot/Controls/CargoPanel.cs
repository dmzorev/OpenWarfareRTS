using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using static OpenWarfareRTS.Godot.Controls.HudTiles;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class CargoPanel
{
    private const int CargoTileSize = 48, CargoGap = 4, CargoRows = 3;
    internal ScrollContainer Scroll { get; }
    internal HBoxContainer Row { get; }
    private EntityPose[] _shownCargo = [];
    private int _shownCapacity;
    internal void InvalidateLabels() => _shownCapacity = -1;

    internal CargoPanel(Container parent, List<Control> panels)
    {
        Scroll = new()
        {
            Name = "Cargo", Visible = false, SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        parent.AddChild(Scroll);
        panels.Add(Scroll);
        Row = new();
        Row.AddThemeConstantOverride("separation", CargoGap);
        Scroll.AddChild(Row);
    }

    internal int Fit(int availableWidth)
    {
        int columns = Row.GetChildCount();
        if (columns == 0) return 0;
        int fullWidth = columns * (CargoTileSize + CargoGap) - CargoGap;
        int width = System.Math.Min(fullWidth, System.Math.Max(CargoTileSize, availableWidth));
        int rows = Row.GetChild(0).GetChildCount();
        int height = rows * (CargoTileSize + CargoGap) - CargoGap;
        if (width < fullWidth) height += (int)Scroll.GetHScrollBar().GetCombinedMinimumSize().Y;
        Scroll.CustomMinimumSize = new(width, height);
        return width;
    }

    internal bool Refresh(IOrderView view, Func<int, Texture2D?> icon)
    {
        if (view.Cargo.Count == 0 && _shownCargo.Length == 0) return false;
        int capacity = 0;
        foreach (var id in view.Selection.Ids)
            if (view.Transport.Loaded(id) && view.TryPose(id, out var host) && view.Controlled(host))
                capacity += view.Catalog.Units[host.UnitType].TransportFor(host.Upgrade.Completed)!.Slots;
        if (capacity == 0 && _shownCargo.Length == 0) return false;
        var cargo = view.Cargo.Where(p => view.Selection.Contains(p.Carrier) &&
            view.TryPose(p.Carrier, out var carrier) && view.Controlled(carrier)).OrderBy(p => p.Id.Value).ToArray();
        if (capacity == _shownCapacity && cargo.Length == _shownCargo.Length && cargo.Zip(_shownCargo).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.Carrier == pair.Second.Carrier &&
            pair.First.UnitType == pair.Second.UnitType)) return false;

        _shownCargo = cargo;
        _shownCapacity = capacity;
        bool visible = cargo.Length > 0;
        foreach (var child in Row.GetChildren()) { Row.RemoveChild(child); child.QueueFree(); }
        int used = cargo.Sum(pose => view.Catalog.Units[pose.UnitType].Passenger!.Slots);
        VBoxContainer? column = null;
        foreach (var group in cargo.GroupBy(pose => pose.UnitType).OrderBy(group => view.Catalog.Units[group.Key].Id, System.StringComparer.Ordinal))
        {
            if (column is null || column.GetChildCount() == CargoRows)
            {
                column = new();
                column.AddThemeConstantOverride("separation", CargoGap);
                Row.AddChild(column);
            }
            var first = group.First();
            string name = Loc.Text(view.Catalog.Presentations[group.Key].Name);
            string count = $"×{group.Count()}";
            var button = HudTile(icon(group.Key), $"{name} {count}", count, CargoTileSize, 36);
            button.SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter;
            button.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            button.TooltipText = Loc.Format("orders.seats-used-left-click-to-unload", name, count, used, capacity);
            var representatives = group.DistinctBy(pose => pose.Carrier).ToArray();
            button.GuiInput += input =>
            {
                if (input is not InputEventMouseButton { Pressed: true } click ||
                    click.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
                if (click.ButtonIndex == MouseButton.Left)
                    view.Submit(new(0, 0, 0, CommandKind.Unload, first.Carrier, TargetEntity: first.Id));
                else
                    foreach (var passenger in representatives)
                        view.Submit(new(0, 0, 0, CommandKind.Unload, passenger.Carrier, TargetEntity: passenger.Id, Amount: int.MaxValue));
                button.AcceptEvent();
            };
            column.AddChild(button);
        }
        Scroll.Visible = visible;
        return true;
    }

    internal static void BindUnload(Button button, Action<UnitActionKind, bool> activate)
    {
        button.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
                activate(click.DoubleClick ? UnitActionKind.Unload : UnitActionKind.UnloadAt, !click.DoubleClick && click.ShiftPressed);
        };
    }

    internal static string UnloadHint(string key) =>
        Loc.Format("orders.or-click-to-choose-a-drop", key);
}
