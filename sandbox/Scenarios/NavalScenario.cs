using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Samples;

public static class NavalScenario
{
    public const string MapPath = "isometric/maps/lake-escarpment.mapsource.json";
    public static readonly WorldPosition Focus = new(55 * 1024, 32 * 1024);
    private const string Fleet = "fleet";

    public static MapMatch Load(UnitCatalog catalog, ContentSource source)
    {
        var map = MapSource.Read(source);
        if (map.Id != "lake-escarpment")
            throw new ArgumentException("The naval fixture uses the Lake Escarpment map.", nameof(source));
        MapObjectSource Ship(string type, int x, int y) =>
            new(type, type, new(x * 1024 + 512, y * 1024 + 512), Fleet);
        MapObjectSource[] display =
        [
            new("naval-shipyard", "naval-shipyard", new(45 * 1024, 33 * 1024), Fleet),
            Ship("bow-ramp-ferry", 43, 28),
            Ship("stern-ramp-shuttle", 50, 28),
            Ship("escort-corvette", 52, 33),
            Ship("escort-corvette-missile", 56, 29),
            Ship("faceted-corvette", 44, 40),
            Ship("faceted-corvette-missile", 50, 39),
            Ship("faceted-destroyer", 61, 29),
            Ship("low-profile-submarine", 39, 37),
        ];
        var fixture = new MapSource(map.Id, false, map.Width, map.Height, map.Terrain, map.Visual,
            [new(Fleet)], [.. map.Objects, .. display], map.CellSize, map.Origin, map.Surface, map.Decorations);
        return MapCompiler.Compile(fixture, catalog).Map.Prepare(new Dictionary<string, PlayerDefinition>
            { [Fleet] = new(1, MapScenario.PlayerName(0), 12000) });
    }
}
