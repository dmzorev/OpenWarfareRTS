using System.Text.Json.Nodes;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

internal static class TransitMapChecks
{
    internal static void Verify()
    {
        var catalog = GameManifest.Load(LiveContent.Files, "isometric/game.yaml").LoadUnits();
        var tunnel = catalog.Units.Single(unit => unit.Id == "tunnel-entrance").Transit;
        var portal = catalog.Units.Single(unit => unit.Id == "teleport-gate").Transit;
        NavigationChecks.Check(tunnel is { Kind: TransitKind.Tunnel, SpeedMode: TransitSpeedMode.Normal } &&
            portal is { Kind: TransitKind.Portal, SpeedMode: TransitSpeedMode.Fixed, Speed: 8192 },
            "The installed types did not compile their default networks.");
        var timed = new TransitDefinition("timed", TransitKind.Portal, TransitSpeedMode.FixedTicks, 6);
        NavigationChecks.Check(timed is { SpeedMode: TransitSpeedMode.FixedTicks, Speed: 6 },
            "A fixed-tick portal did not keep its distance-independent duration.");
        NavigationChecks.Reject<ArgumentException>(() => new TransitDefinition("timed", TransitKind.Portal, TransitSpeedMode.FixedTicks, 0));
        const int width = 26, depth = 20;
        var ground = new MapLayer(["road"], new int[width * depth]);
        var objects = new MapObjectSource[]
        {
            new("north-one", "tunnel-entrance", new(5 * 1024, 5 * 1024), "neutral", TransitNetwork: "north"),
            new("north-two", "tunnel-entrance", new(20 * 1024, 5 * 1024), "neutral", TransitNetwork: "north"),
            new("default-one", "tunnel-entrance", new(5 * 1024, 15 * 1024), "neutral"),
            new("default-two", "tunnel-entrance", new(20 * 1024, 15 * 1024), "neutral")
        };
        var source = new MapSource("test-transit", false, width, depth, ground, ground, [], objects);
        var loaded = MapSource.Read(new("transit.mapsource.json", source.Write()));
        var compiled = MapCompiler.Compile(loaded, catalog);
        var map = MapCompiler.Read(new("transit.ortmap.json", compiled.Write()), catalog);
        using var world = map.Map.Prepare(new Dictionary<string, PlayerDefinition>()).CreateWorld();
        NavigationChecks.Check(JsonNode.Parse(map.Write())!["version"]!.GetValue<int>() == 7 && world.TransitLinks(new(1)).Select(link => link.Endpoint).SequenceEqual([new EntityId(2)]) &&
            world.TransitLinks(new(3)).Select(link => link.Endpoint).SequenceEqual([new EntityId(4)]),
            "Map serialization merged independent tunnel networks.");
        objects[0] = objects[0] with { TransitNetwork = "contains a space" };
        NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(new("invalid-network", false, width, depth, ground, ground, [], objects), catalog));
    }
}
