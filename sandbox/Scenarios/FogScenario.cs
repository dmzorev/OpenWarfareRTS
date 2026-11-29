using System;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using System.Text.RegularExpressions;

namespace OpenWarfareRTS.Samples;

public static class FogScenario
{
    public static OpenWarfareRTS.Core.Orders.WorldCommand[] Commands => [new(1, 0, 1, OpenWarfareRTS.Core.Orders.CommandKind.Move, new(1), new(30 * 1024, 12 * 1024))];
    public static OpenWarfareRTS.Core.Orders.WorldCommand[] RadarCommands =>
        [new OpenWarfareRTS.Core.Orders.WorldCommand(1, 0, 1, OpenWarfareRTS.Core.Orders.CommandKind.AttackContact, new(2), Owner: 1) { ContactId = 1 }];
    public static string AddVision(string yaml) => Regex.Replace(Regex.Replace(yaml, @"(?m)^  Vision:.*\r?\n", ""), @"(?m)^([\w-]+):\s*$", "$0\n  Vision: {Radius: 6144}");
    public static string AddRadarWeapons(string yaml) =>
        Regex.Replace(yaml, @"(?m)^cannon:\r?\n  Weapon:$", "$0\n    MinimumContact: Contact");

    private static readonly string[] SensorUnits = ["rifleman", "tank", "fighter", "tiltrotor", "bunker-cannon", "crane", "bunker"];

    public static string AddSensorProfiles(string yaml)
    {
        foreach (string unit in SensorUnits) yaml = ReplaceSensorBlock(yaml, unit);
        return yaml;
    }

    private static string ReplaceSensorBlock(string yaml, string unit)
    {
        var lines = new System.Collections.Generic.List<string>(yaml.Replace("\r\n", "\n").Split('\n'));
        int header = lines.FindIndex(line => line == unit + ":");
        if (header < 0) return yaml;
        int end = header + 1;
        while (end < lines.Count && (lines[end].Length == 0 || lines[end][0] == ' ')) end++;
        int sensors = lines.FindIndex(header + 1, end - header - 1, line => line == "  Sensors:");
        if (sensors >= 0)
        {
            int blockEnd = sensors + 1;
            while (blockEnd < end && (lines[blockEnd].Length == 0 || lines[blockEnd].StartsWith("    ", StringComparison.Ordinal) ||
                lines[blockEnd].StartsWith("  - ", StringComparison.Ordinal) || lines[blockEnd].StartsWith("  #", StringComparison.Ordinal)))
                blockEnd++;
            lines.RemoveRange(sensors, blockEnd - sensors);
        }
        string block = unit switch
        {
            "rifleman" => """
                Signatures: [visual, radar.ground]
                Concealments:
                  - {Counter: forest, Terrain: forest}
            """,
            "tank" => """
                Signatures: [visual, radar.ground]
                Detectors:
                  - {Channel: optical, Signature: visual, Range: 5120, Display: Model, Counters: [forest]}
            """,
            "fighter" or "tiltrotor" => "    Signatures: [visual, radar.ground]",
            _ => """
                Signatures: [visual, radar.ground]
                Detectors:
                  - {Channel: radar, Signature: radar.ground, Range: 24576}
                  - {Channel: radar, Signature: radar.ground, Range: 12288, Display: Classified}
                  - {Channel: radar, Signature: radar.ground, Range: 8192, Display: Identified}
            """
        };
        lines.Insert(header + 1, "  Sensors:");
        lines.InsertRange(header + 2, block.Split('\n'));
        return string.Join('\n', lines);
    }

    public static SimulationWorld Create(UnitCatalog catalog, int holdTicks = 0, bool sensors = false)
    {
        var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024, FogVisibilityHoldTicks = holdTicks }, catalog.Units,
            ShowcaseScenario.Width * 1024, ShowcaseScenario.Height * 1024, navigationGrid: ShowcaseScenario.Grid(catalog.Locomotion),
            players: [new(1, "Blue"), new(2, "Red")]);
        try
        {
            int rifle = catalog.Units.ToList().FindIndex(t => t.Id == "rifleman");
            int tank = catalog.Units.ToList().FindIndex(t => t.Id == "tank");
            int bunker = catalog.Units.ToList().FindIndex(t => t.Id == "bunker-cannon");
            for (int player = 1; player <= 2; player++)
            {
                int x = player == 1 ? 8 : 35;
                if (sensors)
                {
                    world.AddInitialUnit(rifle, new((player == 1 ? 15 : 10) * 1024, 6 * 1024), (uint)player);
                    world.AddInitialUnit(tank, new((player == 1 ? 15 : 25) * 1024, (player == 1 ? 9 : 14) * 1024), (uint)player);
                    world.AddInitialUnit(bunker, new(16 * 1024, (player == 1 ? 20 : 27) * 1024), (uint)player);
                    continue;
                }
                world.AddInitialUnit(rifle, new(x * 1024, 12 * 1024), (uint)player);
                world.AddInitialUnit(tank, new((x + (player == 1 ? 3 : -3)) * 1024, 16 * 1024), (uint)player);
                world.AddInitialUnit(bunker, new(x * 1024, 20 * 1024), (uint)player);
            }
            world.SynchronizeVisibility();
            return world;
        }
        catch { world.Dispose(); throw; }
    }
}
