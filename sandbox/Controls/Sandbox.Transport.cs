using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private CargoPanel? _cargoPanel;

    private void AddStoredPanel(Container parent) => _cargoPanel = new(parent, _rtsPanels);
    private int FitCargoPanel(int width) => _cargoPanel?.Fit(width) ?? 0;

    private void RefreshStoredPanel()
    {
        if (_catalog is null || _cargoPanel?.Refresh(this, UnitIcon) != true) return;
        if (_terminal is not null) ConfigureTerminalLayout();
        else FitCargoPanel((int)GetViewport().GetVisibleRect().Size.X / 4);
    }

    private bool CanBoardSelected(EntityPose carrier) => Orders.CanTarget(new(UnitActionKind.Enter, default, carrier.Id));

    private bool EmptyExternalTransport(EntityId id) => _selectionPoses.TryGetValue(id, out var pose) &&
        IsContextRecipient(id) && Controls(pose.Presentation.Owner) && !pose.Construction.Active && !pose.Upgrade.Active &&
        !_transport.Loaded(id) && _catalog!.Units[pose.UnitType].Transport is { UsesPickupOrder: true };

    private bool CanPickupWithSelection()
    {
        foreach (var id in _selection.Ids)
            if (EmptyExternalTransport(id)) return true;
        return false;
    }

    private UnitActionKind DefaultBoardingAction() => CanPickupWithSelection() ? UnitActionKind.Pickup : UnitActionKind.Enter;

    private EntityId PickupCarrier(EntityPose target)
    {
        if (target.Construction.Active || target.Upgrade.Active || target.Transformation.Phase != TransformationPhase.None ||
            _transport.Loaded(target.Id) || _catalog!.Units[target.UnitType].Passenger is not { } passenger) return default;
        foreach (var id in _selection.Ids)
        {
            if (id == target.Id || !EmptyExternalTransport(id)) continue;
            var carrier = _selectionPoses[id];
            var transport = _catalog.Units[carrier.UnitType].Transport!;
            if (carrier.Presentation.Owner == target.Presentation.Owner && passenger.Slots <= transport.Slots &&
                transport.Accepts.Contains(passenger.Type)) return id;
        }
        return default;
    }

    private bool HandleTransportClick(InputEventMouseButton click, EntityPose? target)
    {
        if (_armedAction is not null || _armedCustom is not null || click.CtrlPressed || click.AltPressed ||
            click.ButtonIndex is not (MouseButton.Left or MouseButton.Right) || target is not { } carrier) return false;
        if (IssueAction(UnitActionKind.Pickup, default, carrier.Id, click.ShiftPressed)) return true;
        return Orders.TransportContext(carrier) is { } aim &&
            IssueAction(aim.Kind, aim.Position, aim.Target, click.ShiftPressed);
    }
}
