using Godot;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private UnitPortrait _unitPortrait = null!;
    private Label _unitVitals = null!, _unitOrder = null!;

    private void CreateUnitCard(VBoxContainer panel, Label details)
    {
        var row = new HBoxContainer { Name = "UnitCard" };
        _unitPortrait = new();
        row.AddChild(_unitPortrait.View);
        var summary = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        details.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        summary.AddChild(details);
        _unitVitals = new();
        _unitOrder = new() { Modulate = new("#a6cfff") };
        summary.AddChild(_unitVitals);
        summary.AddChild(_unitOrder);
        row.AddChild(summary);
        panel.AddChild(row);
    }

    private void UpdateUnitCard(string info, ActorView? selected)
    {
        var primary = selected;
        if (primary is null && _actors.TryGetValue(_selection.Primary, out var actor)) primary = actor;
        _unitPortrait.Show(primary is null ? null : _models[primary.Type].Scene);
        _baseDetails.Text = info;
        _baseDetails.TooltipText = info;
        _unitVitals.Visible = selected is not null;
        _unitOrder.Visible = selected is not null;
        _health.Visible = selected is not null;
        if (selected is null) return;
        var pose = selected.Pose;
        var type = _baseCatalog.Units[selected.Type];
        _health.MaxValue = type.MaxHealth;
        _health.Value = pose.Health;
        _unitVitals.Text = $"Здоровье {pose.Health}/{type.MaxHealth}" +
            (pose.Flight.Capacity > 0 ? $" · Боезапас {pose.Flight.Ammo}/{pose.Flight.Capacity}" : "");
        var status = pose.Order.Phase == OrderPhase.Idle ? "" : pose.Order.Kind switch
        {
            UnitActionKind.Move => "Движется",
            UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.ForceFire => "Ведёт бой",
            UnitActionKind.Build => "Строит",
            UnitActionKind.Defend => "Охраняет",
            UnitActionKind.Patrol => "Патрулирует",
            UnitActionKind.Repair or UnitActionKind.Ability => "Выполняет действие",
            _ => "Выполняет приказ"
        };
        _unitOrder.Text = pose.TerrainStranded ? "Заблокирован рельефом" :
            status.Length != 0 ? status : pose.Supply.Automatic ? "Добывает ресурсы" : "Готов к приказу";
    }
}
