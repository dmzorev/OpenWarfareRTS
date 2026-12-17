using DeclarativeContent;
using OpenWarfareRTS.Core;
using System.Collections.ObjectModel;

namespace OpenWarfareRTS.Content;

public sealed class MapMatch
{
    internal sealed record Placement(string Label, int Type, WorldPosition Position, uint Owner, Source Source, bool IsStart = false,
        int QuarterTurns = 0, int? InitialHealth = null, MapBridgeDeck? Bridge = null, string? TransitNetwork = null, double Scale = 1);
    private readonly UnitCatalog _catalog;
    private readonly PlayerDefinition[] _players;
    private readonly Placement[] _placements;
    private readonly ulong _seed;
    public GameMap Map { get; }
    public ulong Seed => _seed;
    public BuildingVariants Products { get; }

    /// <summary>Base type and its equivalents among the participants, including captured variants.</summary>
    public IEnumerable<int> ProductTypes(int type) =>
        _players.Select(player => Products.Resolve(player.Id, type)).Prepend(type).Distinct();
    public int UnitCount => _placements.Length;

    /// <summary>Type indices in the effective catalog, in spawn order, including authored placements.</summary>
    public IEnumerable<int> InitialUnitTypes(uint owner) =>
        _placements.Where(placement => placement.Owner == owner).Select(placement => placement.Type);

    /// <summary>Domain IDs and effective types in the same spawn order as CreateWorld.</summary>
    public IEnumerable<(EntityId Actor, uint Owner, int Type)> InitialActors =>
        _placements.Select((placement, i) => (new EntityId((uint)i + 1), placement.Owner, placement.Type));

    public IReadOnlyList<(EntityId Actor, MapBridgeDeck Deck)> Bridges { get; }
    public IReadOnlyDictionary<EntityId, double> ObjectScales { get; }

    internal MapMatch(GameMap map, UnitCatalog catalog, PlayerDefinition[] players, Placement[] placements, ulong seed, BuildingVariants products)
    {
        Map = map;
        _catalog = catalog;
        _players = players;
        _placements = placements;
        _seed = seed;
        Products = products;
        Bridges = Array.AsReadOnly(placements.Select((placement, i) => (placement.Bridge, Id: new EntityId((uint)i + 1)))
            .Where(item => item.Bridge.HasValue).Select(item => (item.Id, item.Bridge!.Value)).ToArray());
        ObjectScales = new ReadOnlyDictionary<EntityId, double>(placements
            .Select((placement, i) => (placement.Scale, Id: new EntityId((uint)i + 1)))
            .Where(item => item.Scale != 1).ToDictionary(item => item.Id, item => item.Scale));
    }

    public SimulationWorld CreateWorld(int workers = 1, bool restrictPlayerCommands = false) =>
        CreateWorld(new() { Buildings = Products }, workers: workers, restrictPlayerCommands: restrictPlayerCommands);

    public SimulationWorld CreateWorld(GameplayMechanics mechanics, int speedPerTick = 128, int workers = 1,
        bool restrictPlayerCommands = false, int tickRate = 25)
    {
        var grid = Map.Grid;
        var world = SimulationWorld.CreateWithMechanics(mechanics, _catalog.Units, grid.Width * grid.CellSize, grid.Height * grid.CellSize,
            seed: _seed, initialCapacity: UnitCount, tickRate: tickRate, speedPerTick: speedPerTick, navigationGrid: grid, navigationWorkers: workers, players: _players);
        try
        {
            if (restrictPlayerCommands) world.RestrictCommandsToPlayers();
            foreach (var placement in _placements)
            {
                try
                {
                    var type = _catalog.Units[placement.Type];
                    uint states = placement.Bridge.HasValue && type.Definition.Presentation!.States.Contains("bridge-deck")
                        ? type.StateMask("bridge-deck") : 0;
                    var id = world.AddInitialMapUnit(placement.Type, placement.Position, placement.Owner, placement.IsStart,
                        placement.QuarterTurns, placement.InitialHealth, states);
                    if (placement.Bridge is { } deck)
                        world.AddInitialBridge(id, deck.Cells(), _catalog.Locomotion!.TerrainIndex("road"));
                    if (placement.TransitNetwork is { } network) world.SetInitialTransitNetwork(id, network);
                }
                catch (ArgumentException error)
                {
                    throw new ContentException(placement.Source, placement.Label,
                        $"Unit '{_catalog.Units[placement.Type].Id}' at ({placement.Position.X}, {placement.Position.Y}): {error.Message}");
                }
            }
            if (Map.WaterBridgeFloor is { } floor)
                world.SetInitialBridgeUnderpasses(floor,
                    Bridges.Where(bridge => Map.HasWaterUnderpass(bridge.Deck)).Select(bridge => bridge.Actor), workers);
            return world;
        }
        catch
        {
            world.Dispose();
            throw;
        }
    }
}
