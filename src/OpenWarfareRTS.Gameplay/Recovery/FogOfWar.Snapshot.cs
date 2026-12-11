namespace OpenWarfareRTS.Core.Visibility;
public sealed partial class FogOfWar
{
    internal void Snapshot(RuntimeArchive a)
    {
        if (_canSeeCell is null) a.LayoutOmitting<VisionSource>(["SightElevation"], "Id", "Owner", "X", "Y", "Radius");
        else a.Layout<VisionSource>("Id", "Owner", "X", "Y", "Radius", "SightElevation");
        a.Layout<Strip>("Row", "Left", "Right");
        a.LayoutOmitting<VisionGroup>(["Pending", "Seen", "Sorted"], "Members", "Strips", "X", "Y", "Individual", "RigidTicks", "Cache");
        if (a.Reading) { _next.Clear(); _terrainStrips?.Clear(); }
        a.Fields(this, "_tick", "_visibleUntil", "_wasCovered", "_coverage", "_explored", "_dirty", "_touched", "_sources", "_groups", "_cachedStrips", "_activeStrips");
    }
}
