using Frent;
namespace OpenWarfareRTS.Core.Navigation.Routing;

internal sealed partial class TerrainRoutePlanner
{
    internal bool SupportsSnapshot => _pointPaths is GridNavigator or IRuntimeSnapshotMechanic;
    internal void Snapshot(RuntimeArchive a)
    {
        if (_pointPaths is GridNavigator builtIn) builtIn.Snapshot(a); else a.Custom(_pointPaths);
        _weighted?.Snapshot(a);
        _groupRoot = a.Value(_groupRoot);
        bool tree = a.Value(_groupTree is not null);
        if (a.Reading) _groupTree = tree ? new(Grid, _groupRoot, a.Cancellation) : null;
        int n = a.Count(_weightedTrees.Count, 16);
        var keys = _weightedTrees.Keys.Order().ToArray();
        if (a.Reading) _weightedTrees.Clear();
        for (int i = 0; i < n; i++)
        {
            int profile = a.Value(a.Reading ? 0 : keys[i]);
            // A group's fallback root may differ from the centroid for an inaccessible profile.
            int root = a.Value(a.Reading ? 0 : _weightedTrees[profile].Root);
            if (a.Reading) _weightedTrees.Add(profile, new(Grid, root, a.Cancellation, _weighted!.ProfileAt(profile), _weighted.Geometry(profile)));
        }
    }
    internal void SnapshotAnchoredGroups(RuntimeArchive archive)
    {
        int count = archive.Count(_anchoredTreeOrder.Count, AnchoredTreeCapacity);
        if (!archive.Reading)
        {
            foreach (var (profile, root) in _anchoredTreeOrder)
            {
                archive.Value(profile);
                archive.Value(root);
            }
            return;
        }

        _anchoredTrees.Clear();
        _anchoredTreeOrder.Clear();
        for (int i = 0; i < count; i++)
        {
            int profile = archive.Value(0), root = archive.Value(0);
            bool validProfile = UsesWeightedRoutes ? (uint)profile < (uint)_profiles.Length : profile == -1;
            if (!validProfile || _anchoredTrees.ContainsKey((profile, root)) ||
                (uint)root >= (uint)(UsesWeightedRoutes ? _weighted!.Geometry(profile).Nodes.CellCount : Grid.CellCount))
                throw new InvalidDataException("Invalid anchored group route tree.");
            AddAnchoredTree((profile, root), archive.Cancellation);
        }
    }
}
