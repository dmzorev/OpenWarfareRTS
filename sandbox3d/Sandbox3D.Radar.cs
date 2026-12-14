using Godot;
using OpenWarfareRTS.Godot.Controls;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Visibility;
using OpenWarfareRTS.Godot.Rendering;

public partial class Sandbox3D
{
    private readonly record struct RadarKey(long OrderId, bool Memory, int Type, uint? Team);
    private static RadarKey KeyFor(ContactKnowledge contact, int type) =>
        new(contact.OrderId, contact.Id == 0, type, contact.Team);
    private readonly List<ContactPose> _identifiedInView = [];
    private Dictionary<RadarKey, Node3D> _radarModels = [], _nextRadarModels = [];
    private readonly StandardMaterial3D _radarTint = RadarTint(new("#db963ca0"));
    private readonly StandardMaterial3D _memoryTint = RadarTint(new("#a2b3c58c"));

    private static StandardMaterial3D RadarTint(Color color) => new()
    {
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        AlbedoColor = color,
        Roughness = 1,
        EmissionEnabled = true,
        Emission = color,
        EmissionEnergyMultiplier = 0.24f
    };

    private ContactKnowledge? PickContact(Vector2 pixel)
    {
        if (_overlay.PickRadarContact(pixel) is { } icon) return icon;
        if (_radarModels.Count == 0) return null;
        var origin = _camera.ProjectRayOrigin(pixel);
        var ray = _camera.ProjectRayNormal(pixel);
        float nearest = float.PositiveInfinity;
        ContactKnowledge? picked = null;
        foreach (var pose in _identifiedInView)
        {
            var contact = pose.Knowledge;
            if (contact.OrderId <= 0 || contact.UnitType is not int type ||
                !_radarModels.TryGetValue(KeyFor(contact, type), out var visual) ||
                _models[type].Geometry(visual).Hit(visual.GlobalTransform, origin, ray) is not { } hit) continue;
            float depth = origin.DistanceSquaredTo(hit);
            if (depth >= nearest) continue;
            nearest = depth;
            picked = contact;
        }
        return picked;
    }

    private void UpdateRadarModels()
    {
        foreach (var pose in _identifiedInView)
        {
            var contact = pose.Knowledge;
            if (contact.UnitType is not int type) continue;
            var position = Display(contact.Position);

            var key = KeyFor(contact, type);
            if (!_radarModels.Remove(key, out var visual))
            {
                // No ActorView, selection or live animation for a contact.
                visual = _models[type].CreateVisual();
                visual.ProcessMode = ProcessModeEnum.Disabled;
                var tint = contact.Team is uint team ? RadarTint(new Color(TerminalStyle.TeamColor(team), contact.Id == 0 ? 0.48f : 0.68f)) :
                    contact.Id == 0 ? _memoryTint : _radarTint;
                foreach (var mesh in visual.FindChildren("*", "MeshInstance3D", owned: false).Cast<MeshInstance3D>())
                {
                    mesh.MaterialOverride = tint;
                    mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                }
                _animatedScene.AddChild(visual);
            }
            visual.Position = position;
            if (contact.Class == ContactClass.Building)
                visual.Rotation = new(0, -pose.QuarterTurns * Mathf.Pi / 2, 0);
            _nextRadarModels.Add(key, visual);
        }
        foreach (var stale in _radarModels.Values)
        {
            stale.Hide();
            stale.QueueFree();
        }
        _radarModels.Clear();
        (_radarModels, _nextRadarModels) = (_nextRadarModels, _radarModels);
    }
}
