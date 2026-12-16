using OpenWarfareRTS.AI;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

namespace OpenWarfareRTS.Game;

/// <summary>Resolved skirmish objectives. Callers supply enemy starts in player ID order for ties.</summary>
public sealed record SkirmishStart(WorldPosition Center, WorldPosition Rally, WorldPosition Objective,
    (WorldPosition Rally, WorldPosition Objective)? NavalRoute)
{
    // Authored duels target the opposing base itself, including its ground elevation.
    internal static SkirmishStart Authored(GameMap map, string start, WorldPosition rally, string enemy)
    {
        WorldPosition Ground(string slot)
        {
            var point = map.StartPosition(slot);
            return point with { Elevation = map.Grid.SurfaceElevationAt(point) };
        }
        return new(Ground(start), rally, Ground(enemy), null);
    }

    public static SkirmishStart Resolve(GameMap map, SkirmishAiProfile profile, string start, IEnumerable<string> enemyStarts,
        CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var center = map.StartPosition(start);
        var enemy = enemyStarts.Select(map.StartPosition).OrderBy(p => DistanceSquared(center, p)).FirstOrDefault(center);
        int distance = Math.Max(Math.Abs(enemy.X - center.X), Math.Abs(enemy.Y - center.Y));
        int rallyDistance = Math.Min(10 * map.Grid.CellSize, distance / 3);
        int attackDistance = Math.Min(4 * map.Grid.CellSize, distance / 4);
        var rally = Toward(center, enemy, rallyDistance);
        var objective = Toward(enemy, center, attackDistance);
        bool naval = profile.Sergeants.Any(rule => rule.Definition.Naval && rule.Definition.Members.Count > 0);
        return new(center, rally, objective, naval ? FindNavalRoute(map, rally, objective, stop) : null);

        WorldPosition Toward(WorldPosition from, WorldPosition to, int step) => distance == 0 ? from :
            new(from.X + (int)((long)(to.X - from.X) * step / distance),
                from.Y + (int)((long)(to.Y - from.Y) * step / distance));
    }

    private static UnitDefinition? LargestShip(UnitCatalog catalog, SkirmishAiProfile profile) =>
        profile.Sergeants.Where(rule => rule.Definition.Naval).SelectMany(rule => rule.Definition.Members)
            .Select(member => catalog.Units[member.Recipe.ProductType])
            .MaxBy(unit => Math.Max(unit.Body.HalfWidth, unit.Body.HalfHeight));

    public SkirmishAi Create(UnitCatalog catalog, NavigationGrid grid, SkirmishAiProfile profile, uint player,
        IBuildingSiteSearch? siteSearch = null, long initialTick = 0)
    {
        if (NavalRoute is { } route)
        {
            var ship = LargestShip(catalog, profile) ?? throw new ArgumentException("Expected a naval AI profile.", nameof(profile));
            var sea = new DestinationResolver(grid, ship.Locomotor.WithBody(ship.Body));
            siteSearch = new NavalSiteSearch(siteSearch ?? new CompactBuildingSiteSearch(), sea, route.Objective);
        }
        return new(player, profile, catalog.Units, Center, Rally, Objective, siteSearch, initialTick, NavalRoute);
    }

    private static (WorldPosition Rally, WorldPosition Objective) FindNavalRoute(GameMap map,
        WorldPosition rally, WorldPosition objective, CancellationToken stop)
    {
        var grid = map.Grid;
        int water = map.Catalog.Locomotion!.Terrains.IndexOf("water");
        // Preserve the first row-major candidate on ties without retaining the whole water surface.
        WorldPosition start = default, target = default;
        long toRally = long.MaxValue, toObjective = long.MaxValue;
        for (int y = 1; y < grid.Height - 1; y++)
        {
            stop.ThrowIfCancellationRequested();
            for (int x = 1; x < grid.Width - 1; x++)
            {
                bool open = true;
                for (int dy = -1; dy <= 1 && open; dy++)
                    for (int dx = -1; dx <= 1 && open; dx++)
                    {
                        int cell = grid.Index(new(x + dx, y + dy));
                        open = grid.TerrainAt(cell) == water && grid.CanStop(cell) && !grid.IsBlocked(cell);
                    }
                if (!open) continue;
                var point = grid.Center(grid.Index(new(x, y)));
                long r = DistanceSquared(point, rally), o = DistanceSquared(point, objective);
                if (r < toRally) (toRally, start) = (r, point);
                if (o < toObjective) (toObjective, target) = (o, point);
            }
        }
        if (toRally == long.MaxValue) throw new ArgumentException("The naval AI requires open water for its fleet.", nameof(map));
        return (start, target);
    }

    private static long DistanceSquared(WorldPosition a, WorldPosition b)
    {
        long x = (long)a.X - b.X, y = (long)a.Y - b.Y;
        return x * x + y * y;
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
}
