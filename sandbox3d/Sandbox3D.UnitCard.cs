using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private UnitPortrait _unitPortrait = null!;

    private void UpdateUnitCard(string info, ActorView? selected)
    {
        var primary = selected;
        if (primary is null && _actors.TryGetValue(_selection.Primary, out var actor)) primary = actor;
        if (primary is null)
        {
            _unitPortrait.Show(null);
            _hud.ShowSelection(false, _selectedProject != default, info, 0, 0);
            return;
        }
        var pose = primary.Pose;
        var model = primary.Model;
        _unitPortrait.Show(pose.Supply.Amount > 0 ? model.LoadedScene ?? model.Scene : model.Scene, TerminalStyle.TeamColor(pose.Presentation.Owner));
        var type = _baseCatalog.Units[primary.Type];
        if (selected is not null && type.TransportFor(pose.Upgrade.Completed) is { } transport)
            info += $" · {(type.Movable ? "Десант" : "Гарнизон")} {_transport.Used(pose.Id)}/{transport.Slots}";
        string vitals = $"Здоровье {pose.Health}/{type.MaxHealth}" + TerminalStyle.AmmoStatus(pose.Ammo);
        var status = pose.Order.Phase == OrderPhase.Idle ? "" : pose.Order.Kind switch
        {
            UnitActionKind.Enter => "Идёт на посадку",
            UnitActionKind.UnloadAt => "Высаживает десант",
            UnitActionKind.Move => "Движется",
            UnitActionKind.Follow => "Следует за объектом",
            UnitActionKind.HoldPosition => "Удерживает позицию",
            UnitActionKind.Repair => "Ремонтирует",
            UnitActionKind.AttackMove when pose.Order.Phase == OrderPhase.Moving => "Движется с боем",
            UnitActionKind.Attack or UnitActionKind.AttackMove or UnitActionKind.ForceFire => "Ведёт бой",
            UnitActionKind.Build => "Строит",
            UnitActionKind.Defend => "Охраняет",
            UnitActionKind.Patrol => "Патрулирует",
            UnitActionKind.Ability when type.Supply?.Role == SupplyRole.Truck && pose.Supply.Automatic =>
                SupplyStatus.Describe(this, pose),
            UnitActionKind.Ability => "Выполняет действие",
            _ => "Выполняет приказ"
        };
        string state = pose.TerrainStranded ? "Заблокирован рельефом" :
            status.Length != 0 ? status : "Готов к приказу";
        _hud.ShowSelection(true, false, $"{info}\n{vitals}\n{state}", pose.Health, type.MaxHealth);
    }
}
