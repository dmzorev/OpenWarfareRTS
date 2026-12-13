using Godot;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private UnitPortrait _unitPortrait = null!;

    private void UpdateUnitCard(string info, ActorView? selected)
    {
        var primary = selected;
        if (primary is null && _actors.TryGetValue(_selection.Primary, out var actor)) primary = actor;
        _unitPortrait.Show(primary is null ? null : _models[primary.Type].Scene);
        if (primary is null)
        {
            _hud.ShowSelection(false, _selectedProject != default, info, 0, 0);
            return;
        }
        var pose = primary.Pose;
        var type = _baseCatalog.Units[primary.Type];
        string vitals = $"Здоровье {pose.Health}/{type.MaxHealth}" +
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
        string state = pose.TerrainStranded ? "Заблокирован рельефом" :
            status.Length != 0 ? status : pose.Supply.Automatic ? "Добывает ресурсы" : "Готов к приказу";
        _hud.ShowSelection(true, false, $"{info}\n{vitals}\n{state}", pose.Health, type.MaxHealth);
    }
}
