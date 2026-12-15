using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Samples;

internal static class SkirmishAiScenario
{
    public const int DefaultTicks = 1800;
    public const string ProfileId = "infantry-skirmish";
    public const string MechanizedProfileId = "mechanized-skirmish";

    public static SkirmishAi Create(UnitCatalog catalog, SkirmishAiProfile profile, GameMap map, uint player,
        IReadOnlyList<string>? assignedSlots = null, IBuildingSiteSearch? siteSearch = null, long initialTick = 0, IReadOnlySet<uint>? opponents = null)
    {
        var slots = assignedSlots ?? map.Slots;
        if (!map.IsSkirmish || player == 0 || player > slots.Count || slots.Count < 2)
            throw new ArgumentException("AI requires a skirmish map with at least two assigned starts.", nameof(map));

        var center = map.StartPosition(slots[(int)player - 1]);
        var enemy = slots.Where((_, index) => index != (int)player - 1 && (opponents is null || opponents.Contains((uint)index + 1))).Select(map.StartPosition)
            .OrderBy(p => Distance(center, p)).FirstOrDefault(center);
        int distance = Math.Max(Math.Abs(enemy.X - center.X), Math.Abs(enemy.Y - center.Y));
        int rallyDistance = Math.Min(10 * map.Grid.CellSize, distance / 3);
        int attackDistance = Math.Min(4 * map.Grid.CellSize, distance / 4);
        var rally = Toward(center, enemy, rallyDistance);
        var objective = Toward(enemy, center, attackDistance);
        (WorldPosition Rally, WorldPosition Objective)? navalRoute = null;
        var largestShip = profile.Sergeants.Where(rule => rule.Definition.Naval).SelectMany(rule => rule.Definition.Members)
            .Select(member => catalog.Units[member.Recipe.ProductType]).MaxBy(unit => Math.Max(unit.Body.HalfWidth, unit.Body.HalfHeight));
        if (largestShip is not null)
        {
            navalRoute = FindNavalRoute(map, rally, objective);
            var sea = new DestinationResolver(map.Grid, largestShip.Locomotor.WithBody(largestShip.Body));
            siteSearch = new NavalSiteSearch(siteSearch ?? new CompactBuildingSiteSearch(), sea, navalRoute.Value.Objective);
        }
        return new(player, profile, catalog.Units, center, rally, objective, siteSearch, initialTick, navalRoute);

        static long Distance(WorldPosition a, WorldPosition b)
        {
            long x = (long)a.X - b.X, y = (long)a.Y - b.Y;
            return x * x + y * y;
        }

        WorldPosition Toward(WorldPosition from, WorldPosition to, int step) => distance == 0 ? from :
            new(from.X + (int)((long)(to.X - from.X) * step / distance),
                from.Y + (int)((long)(to.Y - from.Y) * step / distance));
    }

    private static (WorldPosition Rally, WorldPosition Objective) FindNavalRoute(GameMap map, WorldPosition rally, WorldPosition objective)
    {
        var grid = map.Grid;
        int water = map.Catalog.Locomotion!.Terrains.IndexOf("water");
        var points = new List<WorldPosition>();
        for (int y = 1; y < grid.Height - 1; y++)
            for (int x = 1; x < grid.Width - 1; x++)
            {
                bool open = true;
                for (int dy = -1; dy <= 1 && open; dy++)
                    for (int dx = -1; dx <= 1 && open; dx++)
                    {
                        int cell = grid.Index(new(x + dx, y + dy));
                        open = grid.TerrainAt(cell) == water && grid.CanStop(cell) && !grid.IsBlocked(cell);
                    }
                if (open) points.Add(grid.Center(grid.Index(new(x, y))));
            }
        if (points.Count == 0) throw new ArgumentException("The naval AI requires open water for its fleet.", nameof(map));
        return (points.MinBy(p => DistanceSquared(p, rally)), points.MinBy(p => DistanceSquared(p, objective)));

        static long DistanceSquared(WorldPosition a, WorldPosition b)
        {
            long x = (long)a.X - b.X, y = (long)a.Y - b.Y;
            return x * x + y * y;
        }
    }

    private sealed class NavalSiteSearch(IBuildingSiteSearch inner, DestinationResolver sea, WorldPosition objective) : IBuildingSiteSearch
    {
        public IEnumerable<BuildingSite> Candidates(NavigationGrid grid, WorldPosition center, UnitDefinition building)
        {
            var candidates = inner.Candidates(grid, center, building);
            // Shipyards and the ships they launch share water access, but can use different Drive profiles.
            if (building.TaskQueues.Count == 0 || !building.Locomotor.Rules.SequenceEqual(sea.Profile.Rules)) return candidates;
            var offset = building.TaskQueues[0].Exit;
            return candidates.Where(site =>
            {
                var (x, y) = site.QuarterTurns switch
                {
                    1 => (-offset.Y, offset.X),
                    2 => (-offset.X, -offset.Y),
                    3 => (offset.Y, -offset.X),
                    _ => (offset.X, offset.Y)
                };
                var launch = new WorldPosition(site.Position.X + x, site.Position.Y + y);
                // The yard can fit against a bank with its opening facing it. Leave water beyond the launch point.
                var beyond = new WorldPosition(launch.X + x, launch.Y + y);
                return TerrainGeometry.Clear(grid, launch, beyond, sea.Profile.Body, sea.Profile) && sea.CanReach(beyond, objective);
            });
        }
    }

    public static SimulationReport Run(SimulationWorld world, SkirmishAi ai, int ticks,
        Action<SimulationWorld>? onTick = null, CancellationToken cancellationToken = default)
    {
        while (world.Tick < ticks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var commands = ai.Plan(world);
            world.Step(commands, cancellationToken);
            onTick?.Invoke(world);
        }
        return world.Report();
    }
}
