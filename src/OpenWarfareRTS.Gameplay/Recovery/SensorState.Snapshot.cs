using Frent;
namespace OpenWarfareRTS.Core.Visibility;

internal sealed partial class SensorState
{
    internal void Snapshot(RuntimeArchive a, int version)
    {
        a.Layout<Concealment>("Channel", "Counter", "Terrain"); a.Layout<Grant>("Token", "ExpiresAt", "Signature", "Suppress", "Concealment");
        a.Layout<Key>("Player", "Entity");
        if (version >= 35) a.Layout<Observation>("Display", "Fields", "Radar");
        else a.LayoutOmitting<Observation>(["Radar"], "Display", "Fields");
        string[] fields = ["Id", "Position", "UnitType", "ObservedTick", "IdentifiedTick", "Class"];
        if (version >= 30) a.LayoutOmitting<ContactKnowledge>(["MemoryId", "IdentifiedBySensor", "RadarStyle"], [.. fields, "Team"]);
        else a.LayoutOmitting<ContactKnowledge>(["Team", "MemoryId", "IdentifiedBySensor", "RadarStyle"], fields);
        if (version >= 29) a.Layout<BuildingMemory>("Position", "UnitType", "QuarterTurns", "SeenTick", "Team");
        else a.LayoutOmitting<BuildingMemory>(["Team"], "Position", "UnitType", "QuarterTurns", "SeenTick");
        if (a.Reading) Pending.Clear();
        a.Fields(this, "Grants", "Current", "Knowledge", "Buildings", "ContactKeys", "NextContact", "NextGrant");
    }
}
