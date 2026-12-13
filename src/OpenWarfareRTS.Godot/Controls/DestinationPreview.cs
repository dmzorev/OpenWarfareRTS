using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Godot.Controls;

internal sealed class DestinationPreview
{
    private readonly Dictionary<Locomotor, DestinationResolver> _cursorResolvers = new();
    private NavigationGrid? _cursorGrid;
    private readonly HashSet<(Locomotor Profile, int Component)> _cursorProfiles = [];

    internal RtsCursor Check(IOrderView view, NavigationGrid grid, WorldPosition point, RtsCursor cursor)
    {
        bool attackMove = cursor == RtsCursor.AttackMove;
        if (!ReferenceEquals(grid, _cursorGrid)) { _cursorResolvers.Clear(); _cursorGrid = grid; }
        _cursorProfiles.Clear();
        foreach (var id in view.Selection.Ids)
        {
            if (!view.TryPose(id, out var pose) || !view.Controlled(pose) || pose.Construction.Active) continue;
            var type = view.Catalog.Units[pose.UnitType];
            if (!type.Movable || type.Flight is not null) continue;
            var profile = type.Locomotor;
            if (!_cursorResolvers.TryGetValue(profile, out var resolver))
            {
                bool exact = grid.HasGeometry || grid.CellSize < 514 || profile.Body != BodyShape.Default ||
                    profile.MaximumDepth != int.MaxValue;
                resolver = new(grid, profile, exact);
                _cursorResolvers.Add(profile, resolver);
            }
            if (!_cursorProfiles.Add((profile, resolver.ComponentAt(pose.Current)))) continue;
            if (!resolver.HasStoppingTerrain(pose.Current))
            {
                cursor = attackMove ? RtsCursor.Unavailable : RtsCursor.BlockedMove;
                break;
            }
            if (!resolver.CanStop(point) || !resolver.CanReach(pose.Current, point))
                cursor = attackMove ? RtsCursor.AdjustedAttackMove : RtsCursor.AdjustedMove;
        }
        return cursor;
    }
}
