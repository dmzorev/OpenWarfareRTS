using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;

namespace OpenWarfareRTS.Samples;

public static class InterceptionScenario
{
    public const string Id = "interception-proving-ground";
    public const string Map = "isometric/maps/interception.yaml";

    public static MapMatch Load(UnitCatalog catalog, Func<string, ContentSource> read) =>
        GameMap.Load(read(Map), catalog).Prepare(new Dictionary<string, PlayerDefinition>(StringComparer.Ordinal)
        {
            ["blue"] = new(1, "Синий", 12000),
            ["red"] = new(2, "Красный", 12000)
        });

    public static WorldCommand[] Commands =>
    [
        new(1, 0, 1, CommandKind.StartUpgrade, new(4), TargetEntity: new(3), Action: "air-defense"),
        new(48, 0, 2, CommandKind.AttackTarget, new(6), TargetEntity: new(5)),
        new(120, 0, 3, CommandKind.Move, new(6), new(3072, 4096)),
        new(220, 0, 4, CommandKind.AttackTarget, new(7), TargetEntity: new(5))
    ];
}
