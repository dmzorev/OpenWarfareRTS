using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

public partial class Sandbox
{
    private RangeOverlays _ranges = null!;

    private void UpdateRangeOverlays(FrameExchange.FrameLease frame)
    {
        _ranges.Begin(_rtsOverlay!, _camera!, Playfield());
        foreach (var id in _selection.Ids)
            if (_selectionPoses.TryGetValue(id, out var drone) && drone.DroneController != default)
                _ranges.SelectController(drone.DroneController);

        uint viewer = CommandOwner;
        foreach (var pose in frame.Poses)
        {
            if (pose.Construction.Active) continue;
            uint owner = pose.Presentation.Owner;
            var audience = owner == 0 ? SensorRangeOwner.Neutral : Controls(owner) ? SensorRangeOwner.Own :
                SetupAllied(viewer, owner) ? SensorRangeOwner.Allies : SensorRangeOwner.Enemies;
            bool selected = _selection.Contains(pose.Id);
            _ranges.AddActor(_catalog!, pose, frame.Tick, audience, selected);
        }
    }
}
