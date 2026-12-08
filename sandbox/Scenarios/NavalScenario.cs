using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

namespace OpenWarfareRTS.Samples;

public static class NavalScenario
{
    public const string MapPath = "isometric/maps/lake-escarpment.mapsource.json";
    public static readonly WorldPosition Focus = new(55 * 1024, 32 * 1024);
    private const string Fleet = "fleet";
    private const string Opposition = "opposition";

    public static MapMatch Load(UnitCatalog catalog, ContentSource source, bool withOpposition = true)
    {
        var map = MapSource.Read(source);
        if (map.Id != "lake-escarpment")
            throw new ArgumentException("The naval fixture uses the Lake Escarpment map.", nameof(source));
        MapObjectSource Ship(string type, int x, int y) =>
            new(type, type, new(x * 1024 + 512, y * 1024 + 512), Fleet);
        MapObjectSource Enemy(string id, string type, int x, int y) =>
            new(id, type, new(x * 1024 + 512, y * 1024 + 512), Opposition);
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
            Ship("naval-kamikaze", 47, 29),
            Ship("naval-engineering-catamaran", 49, 35),
            Ship("escort-frigate", 57, 34),
            Ship("escort-frigate-legacy", 59, 27),
            Ship("faceted-frigate", 46, 37),
            Ship("bastion-destroyer", 55, 35),
            Ship("cascade-cruiser", 53, 29),
            Ship("naval-mine", 48, 41),
            Ship("sensor-buoy", 51, 36),
            Ship("offshore-oil-platform", 64, 31),
        ];
        MapObjectSource[] opposition = withOpposition ?
        [
            Enemy("surface-patrol-lead", "faceted-corvette", 47, 49),
            Enemy("surface-patrol-wing", "faceted-corvette-missile", 51, 50),
            Enemy("sonar-patrol-lead", "faceted-destroyer", 49, 63),
            Enemy("sonar-patrol-wing", "bow-ramp-ferry", 52, 66),
            Enemy("shore-guard-tank", "tank", 34, 45),
            Enemy("shore-guard-infantry", "rifleman", 37, 45),
        ] : [];
        var fixture = new MapSource(map.Id, false, map.Width, map.Height, map.Terrain, map.Visual,
            [new(Fleet), new(Opposition)], [.. map.Objects, .. display, .. opposition], map.CellSize, map.Origin, map.Surface, map.Decorations);
        return MapCompiler.Compile(fixture, catalog).Map.Prepare(new Dictionary<string, PlayerDefinition>
            { [Fleet] = new(1, MapScenario.PlayerName(0), 12000), [Opposition] = new(2, MapScenario.PlayerName(1)) });
    }
}
