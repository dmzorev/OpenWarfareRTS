using Godot;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Godot.Controls;

public partial class Sandbox3D
{
    private RangeOverlays _ranges = null!;
    private NavigationGrid _rangeGrid = null!;
    private WorldPosition? _abilityPoint;

    private void UpdateWorldAnnotations(FrameExchange.FrameLease frame)
    {
        var field = ViewRect;
        var up = _camera.GlobalBasis.Y;
        _overlay.ClearBars();
        _ranges.Begin(_overlay, _camera, field, _rangeGrid);
        foreach (var id in _selection.Ids)
            if (_actors.TryGetValue(id, out var drone) && drone.Pose.DroneController != default)
                _ranges.SelectController(drone.Pose.DroneController);

        foreach (var actor in _actors.Values)
        {
            var pose = actor.Pose;
            var type = _orderCatalog.Units[actor.Type];
            bool selected = _selection.Contains(pose.Id);
            var audience = actor.Owner == 0 ? SensorRangeOwner.Neutral :
                actor.Owner == _player ? SensorRangeOwner.Own : SensorRangeOwner.Enemies;
            bool support = _armedAbility is { Global: true, Ability.Kind: AbilityKind.Weapon } card &&
                card.UnitType == actor.Type && actor.Owner == _player &&
                _availability.Recipient(type, pose, card.Ability.Id) is { } caster && ReadyForAction(caster);
            _ranges.AddActor(_orderCatalog, pose, frame.Tick, audience, selected, support ? "support" : null);

            bool health = RtsOverlay.ShowHealth(pose, type, selected, _allHealth);
            if (!health && !RtsOverlay.HasProgress(pose)) continue;
            var anchor = actor.BarAnchor(up);
            if (_camera.IsPositionBehind(anchor)) continue;
            _overlay.AddBars(pose, type, _camera.UnprojectPosition(anchor), field, health,
                pose.Capture.Progress > 0 ? TerminalStyle.TeamColor(pose.Capture.Owner) : default);
        }

        // Recon fields are temporary vision sources without a corresponding actor.
        foreach (var source in frame.VisionSources)
            if (source.Owner == _player && !_actors.ContainsKey(source.Id))
                _ranges.Add(Display(new(source.X, source.Y)), source.Radius, "recon", selected: false);

        if (_placement is { Task: { } task } && _actors.TryGetValue(task.Producer, out var producer))
        {
            var radius = RecipeBuild(_baseCatalog.Units[producer.Type].Products[task.Product]).PlacementRadius;
            _ranges.Add(producer.Node.Position, radius, "build", selected: true);
        }
    }

    private void AddTargetArea()
    {
        if (_abilityPoint is not { } point || _armedAbility is not { Ability.GroundTarget: true } card) return;
        if (card.Ability.Kind == AbilityKind.Recon)
            _ranges.Add(Display(point), card.Ability.Range, "recon", selected: true);
        else if (ActionCard.WeaponFor(_baseCatalog.Units[card.UnitType], card.Ability) is { } weapon)
            _ranges.Add(Display(point), weapon.SplashRadius, "impact", selected: true);
    }
}
