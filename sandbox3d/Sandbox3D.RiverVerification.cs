using Godot;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

public partial class Sandbox3D
{
    private void VerifyRiverBend(OpenWarfareRTS.Game.PreparedMatch prepared)
    {
        var scenario = _baseMatch!;
        var match = prepared.Placement;
        var map = match.Map;
        using var world = prepared.CreateWorld();
        Check(scenario.PlayerCount == 4 && match.Bridges.Count == 2 &&
            match.Bridges.All(b => map.HasWaterUnderpass(b.Deck) && _bridgeViews[b.Actor].Open),
            "River Bend needs four starts and two open spans with navigable water below.");

        WorldPosition At(int x, int y)
        {
            var p = map.Grid.Center(map.Grid.Index(new(x, y)));
            return p with { Elevation = map.Grid.SurfaceElevationAt(p) };
        }

        // Exercise both projections and the bypass in the same live match.
        var ship = world.AddInitialUnit(FindType("faceted-destroyer"), At(80, 5), 1);
        var north = world.AddInitialUnit(FindType("match-engineer"), At(60, 18), 1);
        var south = world.AddInitialUnit(FindType("match-engineer"), At(99, 94), 1);
        var ferry = world.AddInitialUnit(FindType("river-apc"), At(30, 40), 1);
        var bypass = world.AddInitialUnit(FindType("rifleman"), At(6, 59), 1);
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        int Count(string type) => poses.Count(p => p.UnitType == FindType(type));
        Check(Count("match-mine") == 8 && Count("match-oil-derrick") == 4 && Count("tunnel-entrance") == 2 &&
            Count("river-corvette") == 4 && Count("match-depot") == 4 &&
            poses.Count(p => _baseCatalog.Units[p.UnitType].Id.StartsWith("civilian-", StringComparison.Ordinal)) == 38,
            "Unexpected river settlements or starting units.");
        var depot = _baseCatalog.Units[FindType("match-depot")];
        foreach (var (x, y) in new[] { (55.5f, 24), (54.5f, 85), (104.5f, 88), (105.5f, 27) })
        {
            var site = new WorldPosition((int)(x * CellSize), y * CellSize, 3 * CellSize);
            Check(depot.Footprint!.AllowsConstruction(world.NavigationGrid!, site, depot.Locomotor),
                $"No expansion yard at {site}.");
        }
        foreach (var (actor, deck) in match.Bridges)
        {
            var middle = At(deck.X + deck.Columns / 2, deck.Y + deck.Rows / 2);
            CenterBaseCamera(new(middle.X / (float)CellSize, middle.Y / (float)CellSize));
            var pixel = _camera.UnprojectPosition(Display(middle));
            Check(PickSurface(pixel, out _)?.Elevation == _bridgeViews[actor].Level &&
                PickSurface(pixel, out _, water: true)?.Elevation == 0, "Picking did not distinguish the two levels.");
        }
        var goals = new Dictionary<EntityId, WorldPosition>
        {
            [ship] = At(80, 106), [north] = At(99, 18), [south] = At(60, 94),
            [ferry] = At(132, 40), [bypass] = At(154, 52)
        };
        bool tunnel = false, landed = false;
        int under = 0, over = 0;
        world.Step(goals.Select((pair, i) => new WorldCommand(1, 1, i + 1, CommandKind.Move, pair.Key, pair.Value)).ToArray());
        while (world.Tick < 1700 && goals.Count > 0)
        {
            world.CopyPoses(poses);
            foreach (var pose in poses)
            {
                if (!goals.TryGetValue(pose.Id, out var goal)) continue;
                var p = pose.Current;
                if (pose.Id == bypass && pose.Transit.Active) tunnel = true;
                if (pose.Id == ferry && p.Elevation == 0 && p.X / CellSize == 80) landed = true;
                if (pose.Id == ship && pose.UnderBridge && p.Elevation == 0) under |= p.Y < world.Depth / 2 ? 1 : 2;
                if (p.X / CellSize == 80 && p.Elevation == 3 * CellSize)
                    over |= pose.Id == north ? 1 : pose.Id == south ? 2 : 0;
                if (p == goal) goals.Remove(pose.Id);
            }
            world.Step();
        }
        foreach (var (id, goal) in goals)
            GD.Print($"River crossing {id}: {Array.Find(poses, p => p.Id == id).Current} -> {goal}");
        Check(goals.Count == 0 && tunnel && landed && under == 3 && over == 3,
            $"River crossing failed at tick {world.Tick}, tunnel={tunnel}, amphibious={landed}, under={under}, over={over}.");
        GD.Print($"OPENRTS_RIVER_BEND:PASS at tick {world.Tick}");
    }
}
