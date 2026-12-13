using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Presentation;
using static OpenWarfareRTS.Godot.Controls.HudTiles;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class TerminalQueue(TerminalHud hud, Func<int, string> title, Func<int, Texture2D?> icon,
    Func<int, bool> placement, Func<EntityId, bool> paused, Action<IEnumerable<TaskPose>> cancel)
{
    internal readonly Dictionary<long, (Button Button, ProgressBar Progress, Label Badge)> Buttons = [];
    private string _taskSignature = "";

    internal void Update(TaskPose[] tasks)
    {
        string signature = string.Join(';', tasks.Select(task => task.Id));
        if (signature != _taskSignature)
        {
            _taskSignature = signature;
            foreach (var child in hud.QueueRow.GetChildren())
            {
                hud.QueueRow.RemoveChild(child);
                child.QueueFree();
            }
            Buttons.Clear();
            var tiles = new List<(TaskPose[] Orders, bool Active)>();
            foreach (var queue in tasks.GroupBy(task => (task.Producer, task.Queue)))
            {
                var orders = queue.ToArray();
                tiles.Add(([orders[0]], true));
                for (int first = 1, end; first < orders.Length; first = end)
                {
                    var order = orders[first];
                    end = first + 1;
                    while (end < orders.Length && orders[end].Product == order.Product && orders[end].Repeat == order.Repeat)
                        end++;
                    tiles.Add((orders[first..end], false));
                }
            }
            foreach (var (orders, active) in tiles.OrderBy(tile => tile.Orders[0].Id))
                AddTerminalQueueTile(orders, active);
        }
        foreach (var task in tasks)
        {
            if (!Buttons.TryGetValue(task.Id, out var tile) || !tile.Progress.Visible) continue;
            tile.Badge.Text = (task.Repeat ? "∞" : "") + (task.Ready ? "✓" : "");
            tile.Button.TooltipText = $"{tile.Button.AccessibilityName} · {(task.Ready ? "Готово" : $"{100.0 * task.Progress / task.Duration:0}%")}";
            if (task.Ready && placement(task.UnitType)) tile.Button.TooltipText += " · к размещению";
            if (paused(task.Producer)) tile.Button.TooltipText += " · пауза";
            tile.Progress.Value = 100.0 * task.Progress / task.Duration;
        }
        hud.QueueScroll.Visible = tasks.Length > 0;
    }
    private void AddTerminalQueueTile(TaskPose[] orders, bool active)
    {
        var task = orders[0];
        string name = title(task.UnitType);
        var button = HudTile(icon(task.UnitType), $"Отменить заказ «{name}»", size: TerminalHud.QueueTileSize, iconWidth: 36);
        button.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        var bar = AddHudProgress(button);
        bar.Visible = active;
        var badge = AddHudBadge(button);
        if (active)
            button.AddThemeStyleboxOverride("normal", TerminalStyle.Box(new("#16343c"), TerminalHud.ActiveColor, 4));
        else
        {
            badge.Text = $"×{orders.Length}" + (task.Repeat ? " ∞" : "");
            button.TooltipText = $"{name} · {orders.Length} в очереди\nЛКМ отменяет последний заказ в стопке, Shift — до пяти, ПКМ — всю стопку";
            button.AccessibilityName = $"{name} · {orders.Length} в очереди";
        }
        button.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { Pressed: true } click ||
                click.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;

            int amount = click.ButtonIndex == MouseButton.Right ? orders.Length : click.ShiftPressed ? 5 : 1;
            cancel(orders.Reverse().Take(amount));
            button.AcceptEvent();
        };
        hud.QueueRow.AddChild(button);
        Buttons.Add(task.Id, (button, bar, badge));
    }

}
