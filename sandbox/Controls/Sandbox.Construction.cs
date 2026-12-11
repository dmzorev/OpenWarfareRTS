using System;
using System.Linq;
using System.Collections.Generic;
using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox
{
    private (string Action, int Type)? _sitePlacement;
    private uint _constructionViewer = 1;
    private EntityId _selectedProject;
    private long _visibleProjectsTick = -1;
    private uint _visibleProjectsOwner;
    private ConstructionProjectPose[] _visibleProjects = [];
    private readonly List<ConstructionProjectPose> _visibleProjectBuffer = [];
    private NavigationGrid? _displayBaseGrid;
    private Button? _cancelProject;

    private void UpdateConstructionView(FrameExchange.FrameLease frame)
    {
        _displayBaseGrid = frame.BaseGrid;
        if (Selected() is { } selected && Controls(selected.Presentation.Owner))
            _constructionViewer = selected.Presentation.Owner;

        if (_visibleProjectsTick != frame.Tick || _visibleProjectsOwner != _constructionViewer)
        {
            _visibleProjectsTick = frame.Tick;
            _visibleProjectsOwner = _constructionViewer;
            _visibleProjectBuffer.Clear();
            foreach (var project in frame.ConstructionProjects)
                if (project.Owner == _constructionViewer) _visibleProjectBuffer.Add(project);
            foreach (var pose in frame.Poses)
                if (pose.Upgrade.Payer == _constructionViewer && pose.Upgrade.Project is { } variant &&
                    !_catalog!.Units[pose.UnitType].CanSwitchDrones)
                    _visibleProjectBuffer.Add(UpgradeGhost(pose, variant, _constructionViewer));
            _visibleProjects = _visibleProjectBuffer.ToArray();
        }
        if (_selection.Count > 0 || !_visibleProjects.Any(p => p.Id == _selectedProject)) _selectedProject = default;
        RefreshProjectButton();
    }

    private void RefreshProjectButton()
    {
        if (_cancelProject is null) return;
        _cancelProject.Visible = _selectedProject.Value != 0;
    }

    private ConstructionProjectPose? PickProject(WorldPosition point)
    {
        foreach (var project in _visibleProjects)
        {
            var type = _catalog!.Units[project.UnitType].WithRotation(project.QuarterTurns);
            if (type.Footprint is not { } footprint)
            {
                if (ObjectGeometry.WithinRadius(type, project.Position, point, 600)) return project;
                continue;
            }
            foreach (var cell in footprint.Cells)
            {
                var box = footprint.Bounds(cell, project.Position);
                if (point.X >= box.MinX && point.X < box.MaxX && point.Y >= box.MinY && point.Y < box.MaxY) return project;
            }
        }
        return null;
    }

    private void SelectProject(ConstructionProjectPose project)
    {
        _selection.Change([], SelectionChange.Replace);
        _selectedProject = project.Id;
        _notice = $"{_catalog!.Presentations[project.UnitType].Name} · {(project.Clearing ? "площадка освобождается" : "проект")}";
        RefreshSelection();
        RefreshProjectButton();
    }

    private void CancelProject()
    {
        if (_selectedProject.Value == 0) return;
        var project = _visibleProjects.FirstOrDefault(p => p.Id == _selectedProject);
        if (project.Upgrade is not null) CancelUpgrade(project.Id, project.Owner);
        else _session!.Submit(CommandKind.CancelConstruction, owner: _constructionViewer, targetEntity: _selectedProject);
        _selectedProject = default;
        RefreshProjectButton();
    }

    private bool CanPlanSite(int type, WorldPosition point)
    {
        var target = _catalog!.Units[type].WithRotation(_placementTurns);
        if (FootprintOverBridge(target.Footprint!, point)) return false;
        if (_displayBaseGrid is { } grid && !target.Footprint!.AllowsConstruction(grid, point, target.Locomotor)) return false;
        for (int i = 0; i < _displayCount; i++)
        {
            var pose = _displayPoses[i];
            var existing = _catalog.Units[pose.UnitType].WithRotation(pose.QuarterTurns);
            if (!existing.Movable && existing.Footprint is { } footprint && target.Footprint!.Overlaps(point, footprint, pose.Current)) return false;
        }
        return _sitePlacement is { } placement && SiteRecipients(placement.Action, type, point).Any();
    }

    private IEnumerable<EntityId> SiteRecipients(string action, int type, WorldPosition? point = null)
    {
        string building = _catalog!.Units[type].Id;
        foreach (var id in ProductionRecipients())
        {
            var builder = _selectionPoses[id];
            var definition = _catalog!.Units[builder.UnitType];
            if (builder.Construction.Active || !definition.Products.Any(p => p.OnSite && p.Id == action && p.Unit == building) ||
                !definition.ProductEnabled(action, builder.Upgrade.Completed)) continue;
            if (point is not { } position || definition.Movable || WithinConstructionRadius(builder, position, definition.ConstructionRange)) yield return id;
        }
    }

    private static bool WithinConstructionRadius(EntityPose builder, WorldPosition point, int radius)
    {
        long dx = point.X - (long)builder.Current.X, dy = point.Y - (long)builder.Current.Y;
        return dx * dx + dy * dy <= (long)radius * radius;
    }

    private EntityId[] BuildersFor(uint owner, WorldPosition position) => Controlled().Where(id =>
    {
        var pose = _selectionPoses[id];
        var type = _catalog!.Units[pose.UnitType];
        return pose.Presentation.Owner == owner && !pose.Construction.Active && type.ConstructionRange > 0 &&
            (type.Movable || WithinConstructionRadius(pose, position, type.ConstructionRange));
    }).ToArray();

    private bool HandleConstructionClick(InputEventMouseButton click, WorldPosition point, EntityPose? picked)
    {
        if (_sitePlacement is { } placement)
        {
            if (click.ButtonIndex == MouseButton.Right) { _sitePlacement = null; _panelDirty = true; return true; }
            if (click.ButtonIndex != MouseButton.Left) return true;
            var position = PlacementPoint(point, placement.Type);
            if (!CanPlanSite(placement.Type, position))
            {
                var footprint = _catalog!.Units[placement.Type].WithRotation(_placementTurns).Footprint!;
                _notice = FootprintOverBridge(footprint, position) ? "На мосту и под ним строить нельзя." :
                    "Для проекта нужна подходящая площадка в радиусе строительства.";
                return true;
            }
            var ids = SiteRecipients(placement.Action, placement.Type, position).ToArray();
            if (ids.Length == 0) return true;
            _session!.Submit(CommandKind.PlanConstruction, position, recipients: new(ids), queued: click.ShiftPressed, action: placement.Action, quarterTurns: _placementTurns);
            _notice = "";
            if (!click.ShiftPressed) { _sitePlacement = null; _panelDirty = true; }
            return true;
        }
        if (_armedAction is not null || _armedCustom is not null || click.CtrlPressed || click.AltPressed) return false;

        var project = PickProject(point);
        if (click.ButtonIndex is not (MouseButton.Right or MouseButton.Left) ||
            click.ButtonIndex == MouseButton.Left && project?.Upgrade is null) return false;
        if (project is { } plan && BuildersFor(plan.Owner, plan.Position) is { Length: > 0 } planners)
        {
            _session!.Submit(CommandKind.BuildSite, recipients: new(planners), targetEntity: plan.Id, queued: click.ShiftPressed);
            return true;
        }
        if (picked is { } building && building.Construction.Active && BuildersFor(building.Presentation.Owner, building.Current) is { Length: > 0 } builders)
        {
            _session!.Submit(CommandKind.BuildSite, recipients: new(builders), targetEntity: building.Id, queued: click.ShiftPressed);
            return true;
        }
        return false;
    }

    private bool HarvestTarget(EntityPose pose, uint? owner = null, bool mineOnly = false) => _catalog!.Units[pose.UnitType].Supply?.Role switch
    {
        SupplyRole.Mine => pose.Presentation.Owner == 0 || pose.Presentation.Owner == (owner ?? CommandOwner),
        SupplyRole.Depot => !mineOnly && pose.Presentation.Owner != 0 && pose.Presentation.Owner == (owner ?? CommandOwner) && !pose.Construction.Active,
        _ => false
    };

    private AbilityDefinition? ContextSupplyAction(EntityPose pose)
    {
        if (_activeType < 0 || _activeRecipients.Length == 0) return null;
        var type = _catalog!.Units[_activeType];
        return HarvestTarget(pose, mineOnly: type.DroneEscort?.Role == DroneEscortRole.Supply)
            ? type.Abilities.FirstOrDefault(a => a.Kind == AbilityKind.Harvest) : null;
    }

    private bool ContextSupply(EntityPose target)
    {
        if (ContextSupplyAction(target) is not { } ability || ActiveRecipients() is not { Length: > 0 } ids)
            return false;
        _session!.Submit(CommandKind.UseAbility, recipients: new(ids), targetEntity: target.Id, action: ability.Id);
        _rtsOverlay?.Orders.Reveal();
        return true;
    }

    private string ConstructionStatus()
    {
        if (Selected() is not { } selected) return "";
        var supply = selected.Supply;
        var upgrade = selected.Upgrade;
        string progress = upgrade.Project is { } variant ? $"\n{UpgradeLabel(variant)} · {100 * upgrade.Work / upgrade.Required}%" : "";
        if (_catalog!.Units[selected.UnitType].Supply?.Role == SupplyRole.Truck)
        {
            string phase = !supply.Automatic ? "автодобыча выкл." : selected.Order.Phase switch
            {
                OrderPhase.Engaging => "обслуживание",
                OrderPhase.Waiting => "ожидание",
                OrderPhase.Approaching => "в пути",
                _ => "автодобыча"
            };
            return _catalog.Units[selected.UnitType].DroneEscort?.Role == DroneEscortRole.Supply
                ? $"\nДроны снабжения · {phase}" : $"\nГруз {supply.Amount}/{supply.Capacity} · {phase}";
        }
        if (_catalog.Units[selected.UnitType].Supply?.Role == SupplyRole.Mine)
            return $"\nРуда {supply.Amount}/{supply.Capacity}{progress}";
        if (!selected.Construction.Active) return progress;
        var construction = selected.Construction;
        return $"\nСтроится · {100.0 * construction.Work / construction.Required:0}%";
    }
}
