using static OpenWarfareRTS.Godot.Controls.HudTiles;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

public partial class Sandbox
{
    private readonly List<EntityPose> _storedPoses = [];
    private readonly HashSet<EntityId> _loadedTransports = [];
    private const int CargoTileSize = 48, CargoGap = 4, CargoRows = 3;
    private ScrollContainer? _storedScroll;
    private HBoxContainer? _storedRow;
    private EntityPose[] _shownCargo = [];
    private int _shownCapacity;

    private void AddStoredPanel(Container parent)
    {
        _storedScroll = new()
        {
            Name = "Cargo", Visible = false, SizeFlagsVertical = Control.SizeFlags.ShrinkEnd,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        parent.AddChild(_storedScroll);
        _rtsPanels.Add(_storedScroll);
        _storedRow = new();
        _storedRow.AddThemeConstantOverride("separation", CargoGap);
        _storedScroll.AddChild(_storedRow);
    }

    private int FitCargoPanel(int availableWidth)
    {
        int columns = _storedRow!.GetChildCount();
        if (columns == 0) return 0;
        int fullWidth = columns * (CargoTileSize + CargoGap) - CargoGap;
        int width = System.Math.Min(fullWidth, System.Math.Max(CargoTileSize, availableWidth));
        int rows = _storedRow.GetChild(0).GetChildCount();
        int height = rows * (CargoTileSize + CargoGap) - CargoGap;
        if (width < fullWidth) height += (int)_storedScroll!.GetHScrollBar().GetCombinedMinimumSize().Y;
        _storedScroll!.CustomMinimumSize = new(width, height);
        return width;
    }

    private EntityId[] SelectedTransports() => _loadedTransports.Count == 0 ? [] : Controlled().Where(_loadedTransports.Contains).ToArray();

    private bool CanBoard(EntityId id, EntityPose carrier)
    {
        if (id == carrier.Id || !_selectionPoses.TryGetValue(id, out var pose) || !Controls(pose.Presentation.Owner)) return false;
        var type = _catalog!.Units[carrier.UnitType];
        var passenger = _catalog.Units[pose.UnitType].Passenger;
        return (type.Flight is null || carrier.Flight.Phase is FlightPhase.Landed or FlightPhase.Servicing || type.Flight.Mode == FlightMode.Hover) && passenger is not null && type.TransportFor(carrier.Upgrade.Completed) is { UsesPickupOrder: false } transport && passenger.Slots <= transport.Slots &&
            transport.Accepts.Contains(passenger.Type) && !_loadedTransports.Contains(id) &&
            (carrier.Presentation.Owner == pose.Presentation.Owner || carrier.Presentation.Owner == 0 && !type.Movable);
    }

    private bool CanBoardSelected(EntityPose carrier)
    {
        if (_catalog!.Units[carrier.UnitType].Transport is null) return false;
        foreach (var id in _selection.Ids) if (CanBoard(id, carrier)) return true;
        return false;
    }

    private bool CanUnload(EntityPose carrier) =>
        _selection.Contains(carrier.Id) && IsContextRecipient(carrier.Id) && Controls(carrier.Presentation.Owner) && _loadedTransports.Contains(carrier.Id);

    private bool EmptyExternalTransport(EntityId id) => _selectionPoses.TryGetValue(id, out var pose) &&
        IsContextRecipient(id) && Controls(pose.Presentation.Owner) && !pose.Construction.Active && !pose.Upgrade.Active &&
        !_loadedTransports.Contains(id) && _catalog!.Units[pose.UnitType].Transport is { UsesPickupOrder: true };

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
            _loadedTransports.Contains(target.Id) || _catalog!.Units[target.UnitType].Passenger is not { } passenger) return default;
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

    private void RefreshStoredPanel()
    {
        if (_storedRow is null || _catalog is null) return;
        var carriers = SelectedTransports();
        var selectedCarriers = carriers.ToHashSet();
        int capacity = carriers.Sum(id => _catalog.Units[_selectionPoses[id].UnitType].TransportFor(_selectionPoses[id].Upgrade.Completed)!.Slots);
        var cargo = _storedPoses.Where(pose => selectedCarriers.Contains(pose.Carrier)).OrderBy(pose => pose.Id.Value).ToArray();
        if (capacity == _shownCapacity && cargo.Length == _shownCargo.Length && cargo.Zip(_shownCargo).All(pair => pair.First.Id == pair.Second.Id &&
            pair.First.Carrier == pair.Second.Carrier && pair.First.UnitType == pair.Second.UnitType)) return;

        _shownCargo = cargo;
        _shownCapacity = capacity;
        bool visible = cargo.Length > 0;
        ClearChildren(_storedRow);
        int used = cargo.Sum(pose => _catalog.Units[pose.UnitType].Passenger!.Slots);
        VBoxContainer? column = null;
        foreach (var group in cargo.GroupBy(pose => pose.UnitType).OrderBy(group => _catalog.Units[group.Key].Id, System.StringComparer.Ordinal))
        {
            if (column is null || column.GetChildCount() == CargoRows)
            {
                column = new();
                column.AddThemeConstantOverride("separation", CargoGap);
                _storedRow.AddChild(column);
            }
            var first = group.First();
            string name = _catalog.Presentations[group.Key].Name;
            string count = $"×{group.Count()}";
            var button = HudTile(UnitIcon(group.Key), $"{name} {count}", count, CargoTileSize, 36);
            button.SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter;
            button.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            button.TooltipText = $"{name} {count} · занято мест: {used}/{capacity}\nЛКМ — высадить одного. ПКМ — высадить всех этого типа.";
            var representatives = group.DistinctBy(pose => pose.Carrier).ToArray();
            button.GuiInput += input =>
            {
                if (input is not InputEventMouseButton { Pressed: true } click ||
                    click.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
                if (click.ButtonIndex == MouseButton.Left)
                    _session!.Submit(CommandKind.Unload, entity: first.Carrier, targetEntity: first.Id);
                else
                    foreach (var passenger in representatives)
                        _session!.Submit(CommandKind.Unload, entity: passenger.Carrier, targetEntity: passenger.Id, amount: int.MaxValue);
                button.AcceptEvent();
            };
            column.AddChild(button);
        }
        _storedScroll!.Visible = visible;
        if (_terminal is not null) ConfigureTerminalLayout();
        else FitCargoPanel((int)GetViewport().GetVisibleRect().Size.X / 4);
    }

    private bool HandleTransportClick(InputEventMouseButton click, EntityPose? target)
    {
        if (_armedAction is not null || _armedCustom is not null || click.CtrlPressed || click.AltPressed ||
            click.ButtonIndex is not (MouseButton.Left or MouseButton.Right) || target is not { } carrier) return false;
        if (CanUnload(carrier))
        {
            _session!.Submit(CommandKind.Unload, entity: carrier.Id);
            return true;
        }
        return IssueAction(UnitActionKind.Pickup, default, carrier.Id, click.ShiftPressed) ||
            IssueAction(UnitActionKind.Enter, default, carrier.Id, click.ShiftPressed);
    }
}
