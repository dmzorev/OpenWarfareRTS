using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Samples;

internal sealed class MenuBattleScenario(GameManifest manifest)
{
    internal const int WaveSeconds = 18;
    private const int SortieSeconds = 70;
    private readonly MapMatch _match = LoadMap(manifest);
    internal GameMap Map => _match.Map;

    private static MapMatch LoadMap(GameManifest manifest)
    {
        const string directory = "isometric/menu/";
        var catalog = manifest.LoadUnits(manifest.Rules.Append(manifest.Files.Read(directory + "structures.yaml")));
        var source = MapSource.FromM1(manifest.Files.Read(directory + "battle.yaml"), catalog);
        var artwork = manifest.ReadTerrainArtwork() is { } art ? TerrainArtwork.Load(art, catalog.Locomotion!) : null;
        source = TerrainDecoration.Apply(source, catalog, seed: 126, artwork: artwork);
        return MapCompiler.Compile(source, catalog).Map.Prepare(new Dictionary<string, PlayerDefinition>
        {
            ["blue"] = new(1, "Синий", Credits: 5000),
            ["red"] = new(2, "Красный", Credits: 5000)
        });
    }

    internal SimulationWorld CreateWorld() => _match.CreateWorld(
        new GameplayMechanics(), speedPerTick: manifest.Settings.Simulation.SpeedPerTick,
        tickRate: manifest.Settings.Simulation.TickRate);

    internal static WorldPosition Point(int x, int y) =>
        new(x * WorldPosition.UnitsPerCell + WorldPosition.UnitsPerCell / 2,
            y * WorldPosition.UnitsPerCell + WorldPosition.UnitsPerCell / 2);
    internal static int Lane(long wave) => (wave % 3) switch { 0 => 26, 1 => 13, _ => 38 };

    internal sealed class Director(GameMap map)
    {
        private sealed class Side(uint owner, int direction, int stagingX)
        {
            internal readonly uint Owner = owner;
            internal readonly int Direction = direction, StagingX = stagingX;
            internal EntityId Barracks, Factory;
            internal readonly List<EntityId> Reserve = [];
        }

        private readonly Side[] _sides = [new(1, 1, 24), new(2, -1, 47)];
        private readonly Dictionary<EntityId, long> _expiresAt = [];

        internal WorldCommand[] Plan(SimulationWorld world)
        {
            long tick = world.Tick + 1;
            int rate = world.TickRate;
            long turn = world.Tick % (WaveSeconds * rate);
            var commands = new List<WorldCommand>();
            void Order(Side side, CommandKind kind, EntityId entity, WorldPosition point = default,
                EntitySet? group = null, bool queued = false, string? product = null, int amount = 1) =>
                commands.Add(new(tick, side.Owner + 1, commands.Count + 1, kind, entity, point,
                    Recipients: group, Queued: queued, Action: product, Amount: amount));

            if (world.Tick == 0)
            {
                var poses = new EntityPose[world.Count];
                world.CopyPoses(poses);
                foreach (var pose in poses)
                {
                    if (pose.Presentation.Owner == 0) continue;
                    var side = _sides[pose.Presentation.Owner - 1];
                    switch (map.Catalog.Units[pose.UnitType].Id)
                    {
                        case "menu-barracks": side.Barracks = pose.Id; break;
                        case "menu-factory": side.Factory = pose.Id; break;
                        case "rifleman" or "rocketeer" or "apc-mg" or "tank":
                            side.Reserve.Add(pose.Id);
                            break;
                    }
                }
                foreach (var side in _sides)
                {
                    Order(side, CommandKind.SetRally, side.Barracks, Point(side.StagingX - 3 * side.Direction, 24));
                    Order(side, CommandKind.SetRally, side.Factory, Point(side.StagingX, 26));
                }
            }

            foreach (var e in world.Events)
            {
                if (e.Kind == WorldEventKind.Produced)
                    foreach (var side in _sides)
                        if (e.Entity == side.Barracks || e.Entity == side.Factory) side.Reserve.Add(e.TargetEntity);
                if (e.Kind is WorldEventKind.Destroyed or WorldEventKind.Removed)
                {
                    foreach (var side in _sides) side.Reserve.Remove(e.Entity);
                    _expiresAt.Remove(e.Entity);
                }
            }

            // The field stays populated even if a squad wins and survives deep in the opposing base.
            if (world.Tick % rate == 0)
                foreach (var (id, deadline) in _expiresAt.Where(p => p.Value <= world.Tick).OrderBy(p => p.Key.Value).ToArray())
                {
                    commands.Add(new(tick, 4, commands.Count + 1, CommandKind.Remove, id));
                    _expiresAt.Remove(id);
                }

            if (world.Tick == 0 || turn == 9 * rate)
            {
                int lane = Lane(world.Tick / (WaveSeconds * rate));
                foreach (var side in _sides)
                {
                    if (side.Reserve.Count == 0) continue;
                    var members = new EntitySet(side.Reserve);
                    int crossingX = side.Direction == 1 ? 39 : 32;
                    Order(side, CommandKind.AttackMove, members.Ids[0], Point(crossingX, lane), members);
                    Order(side, CommandKind.AttackMove, members.Ids[0], Point(side.Direction == 1 ? 51 : 20, 26), members, queued: true);
                    foreach (var id in members.Ids) _expiresAt.Add(id, world.Tick + SortieSeconds * rate);
                    side.Reserve.Clear();
                }
            }

            if (turn == 0)
            {
                long wave = world.Tick / (WaveSeconds * rate);
                foreach (var side in _sides)
                {
                    bool mainForce = wave % 3 == side.Owner;
                    Order(side, CommandKind.EnqueueTask, side.Barracks, product: "rifleman", amount: mainForce ? 4 : 2);
                    Order(side, CommandKind.EnqueueTask, side.Barracks, product: "rocketeer");
                    Order(side, CommandKind.EnqueueTask, side.Factory, product: "apc", amount: mainForce ? 2 : 1);
                }
            }

            return commands.ToArray();
        }
    }
}
