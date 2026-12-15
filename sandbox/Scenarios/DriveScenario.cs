using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Geometry;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Samples;

public sealed class DriveScenario(UnitCatalog catalog)
{
    private const int Cell = WorldPosition.UnitsPerCell;
    public const int Width = 42, Depth = 30, Shore = 10;
    private static readonly string[] Types = ["tank", "escort-corvette", "faceted-destroyer"];
    private static readonly WorldPosition[] Starts = [Point(5, 5), Point(7, 17), Point(25, 17)];
    private static readonly WorldPosition[] Goals = [Point(5, 7), Point(13, 23), Point(31, 23)];
    private static readonly WorldPosition TankTurn = Point(12, 7);

    public NavigationGrid Grid { get; } = new(Width, Depth, terrain: Enumerable.Range(0, Width * Depth)
        .Select(index => index / Width < Shore ? (byte)0 : catalog.Locomotion!.TerrainIndex("water")));

    public SimulationWorld CreateWorld(int workers = 1, bool reverseJobs = false)
    {
        var world = new SimulationWorld(catalog.Units, Width * Cell, Depth * Cell, initialCapacity: Types.Length,
            navigationGrid: Grid, navigationWorkers: workers, reverseNavigationJobs: reverseJobs);
        try
        {
            for (int i = 0; i < Types.Length; i++)
                world.AddInitialUnit(catalog.Units.ToList().FindIndex(type => type.Id == Types[i]), Starts[i], owner: 1);
            return world;
        }
        catch { world.Dispose(); throw; }
    }

    public string Verify(SimulationWorld world, Action<EntityPose[], long>? display = null)
    {
        var poses = new EntityPose[Types.Length];
        var firstTurn = new int[Types.Length];
        var turned = new bool[Types.Length];
        bool reversing = false, pivoted = false, turnOrdered = false;
        world.Step(Goals.Select((goal, i) => new WorldCommand(1, 1, i + 1, CommandKind.Move, new((uint)i + 1), goal)).ToArray());
        for (int tick = 0; tick < 240; tick++)
        {
            world.CopyPoses(poses);
            for (int i = 0; i < poses.Length; i++)
            {
                var pose = poses[i];
                var facing = pose.Presentation.BodyFacing;
                bool changesCourse = facing != pose.Presentation.PreviousBodyFacing;
                bool displaced = pose.Current != pose.Previous;
                var type = catalog.Units[pose.UnitType];
                Check(TerrainGeometry.Clear(Grid, pose.Previous, pose.Current, type.Body, type.Locomotor), $"{type.Id} crossed impassable terrain.");
                if (i == 0)
                {
                    if (turnOrdered) pivoted |= changesCourse && !displaced;
                    else if (displaced)
                    {
                        Check((long)(pose.Current.Y - pose.Previous.Y) * facing.Y < 0 && facing.X == 0, "The tank did not keep its nose towards the original front while backing.");
                        reversing = true;
                    }
                }
                else
                {
                    Check(displaced || !changesCourse, $"{type.Id} pivoted in place.");
                    if (!turned[i] && facing.X >= -facing.Y)
                    {
                        firstTurn[i] = Starts[i].Y - pose.Current.Y;
                        turned[i] = true;
                    }
                }
            }
            display?.Invoke(poses, world.Tick);
            if (!turnOrdered && poses[0].Current == Goals[0])
            {
                turnOrdered = true;
                world.Step([new(world.Tick + 1, 1, 4, CommandKind.Move, new(1), TankTurn)]);
            }
            else if (poses[0].Current == TankTurn && poses[1].Current == Goals[1] && poses[2].Current == Goals[2]) break;
            else world.Step();
        }

        Check(reversing && pivoted && poses[0].Current == TankTurn, $"The tank did not back up, pivot and arrive: {poses[0].Current}.");
        Check(poses[1].Current == Goals[1] && poses[2].Current == Goals[2], $"The ships did not arrive: {poses[1].Current}, {poses[2].Current}.");
        Check(turned[1] && turned[2] && firstTurn[2] > firstTurn[1] + Cell / 4,
            $"Expected wider destroyer arc. Offset at 45 degrees: {firstTurn[1]} vs {firstTurn[2]}.");
        return $"tank reversed and pivoted, ship offsets at 45 degrees {firstTurn[1]}/{firstTurn[2]} world units, all reached their goals";
    }

    public string VerifyFleetTurns(Action<SimulationWorld, EntityPose[], long>? display = null)
    {
        // Parallel one- and two-cell channels open into the same basin.
        byte water = catalog.Locomotion!.TerrainIndex("water");
        var grid = new NavigationGrid(Width, Depth, terrain: Enumerable.Range(0, Width * Depth)
            .Select(i => i / Width >= 16 || i / Width >= Shore && i % Width is 7 or 24 or 25 ? water : (byte)0));
        WorldPosition[] starts = [Starts[0], Point(7, 11), new(25 * Cell, Point(25, 11).Y)];
        using var world = new SimulationWorld(catalog.Units, Width * Cell, Depth * Cell, navigationGrid: grid);
        for (int i = 0; i < Types.Length; i++)
            world.AddInitialUnit(catalog.Units.IndexOf(catalog.Units.Single(u => u.Id == Types[i])), starts[i], owner: 1);

        var poses = new EntityPose[Types.Length];
        var pivots = new int[Types.Length];
        var widths = new int[Types.Length];
        bool returning = false;
        WorldPosition Goal(int i) => starts[i] with { Y = Point(0, returning ? 17 : 28).Y };
        void Order() => world.Step([new(world.Tick + 1, 1, 1, CommandKind.Move, new(2), Goal(1)),
                                   new(world.Tick + 1, 1, 2, CommandKind.Move, new(3), Goal(2))]);
        Order();
        while (world.Tick < 360)
        {
            world.CopyPoses(poses);
            display?.Invoke(world, poses, world.Tick);
            for (int i = 1; i < poses.Length; i++)
            {
                var pose = poses[i];
                var type = catalog.Units[pose.UnitType];
                Check(TerrainGeometry.Clear(grid, pose.Previous, pose.Current, type.Body, type.Locomotor),
                    $"{type.Id} touched the bank at tick {world.Tick}.");
                if (!returning)
                {
                    if (pose.Current == pose.Previous && pose.Presentation.BodyFacing != pose.Presentation.PreviousBodyFacing)
                        pivots[i]++;
                    Check(pose.Current.X == starts[i].X, $"{type.Id} left its channel.");
                }
                else
                {
                    var facing = pose.Presentation.BodyFacing;
                    long forward = (long)(pose.Current.X - pose.Previous.X) * facing.X +
                        (long)(pose.Current.Y - pose.Previous.Y) * facing.Y;
                    Check(forward > 0 || pose.Current == Goal(i), $"{type.Id} stopped or reversed in open water at tick {world.Tick}.");
                    widths[i] = Math.Max(widths[i], Math.Abs(pose.Current.X - starts[i].X));
                }
            }
            if (!returning && poses[1].Current.Y >= 23 * Cell && poses[2].Current.Y >= 23 * Cell)
            {
                returning = true;
                Order();
            }
            else if (returning && poses[1].Current == Goal(1) && poses[2].Current == Goal(2)) break;
            else world.Step();
        }
        Check(returning && poses[1].Current == Goal(1) && poses[2].Current == Goal(2), "The ships did not return to the channel mouths.");
        Check(pivots[1] is > 0 and <= 6 && pivots[2] is > 0 and <= 8, "The ships did not pivot promptly inside the channels.");
        Check(Math.Abs(widths[1] - 2 * Cell) < Cell / 3 && Math.Abs(widths[2] - 4 * Cell) < Cell / 2,
            $"Unexpected U-turn widths {widths[1]}/{widths[2]}.");
        VerifyChannelTraffic(water);
        return $"channel pivots {pivots[1]}/{pivots[2]} ticks, moving U-turn widths {widths[1]}/{widths[2]} world units, occupied exit cleared";
    }

    private void VerifyChannelTraffic(byte water)
    {
        const int width = 8, depth = 18;
        var ships = Types.Skip(1).Select(name => catalog.Units.Single(u => u.Id == name)).ToArray();
        // Keep the exit single-file for both the isometric and the smaller 3D hulls.
        int channel = (2 * ships.Max(ship => ship.Body.HalfWidth) + Cell - 1) / Cell;
        var grid = new NavigationGrid(width, depth, terrain: Enumerable.Range(0, width * depth)
            .Select(i => i % width >= 3 && i % width < 3 + channel ? water : (byte)0));
        using var world = new SimulationWorld(catalog.Units, width * Cell, depth * Cell, navigationGrid: grid);
        WorldPosition Center(int y) => new(3 * Cell + channel * Cell / 2, y * Cell);
        var rear = world.AddInitialUnit(catalog.Units.IndexOf(ships[0]), Center(4), 1);
        var front = world.AddInitialUnit(catalog.Units.IndexOf(ships[1]), Center(8), 1);
        var rearGoal = Center(12);
        var frontGoal = Center(16);
        var poses = new EntityPose[2];
        world.Step([new(1, 1, 1, CommandKind.Move, rear, rearGoal)]);
        while (world.Tick < 200)
        {
            world.CopyPoses(poses);
            var a = poses[0];
            var b = poses[1];
            Check(a.Current.Y < b.Current.Y && !BodyGeometry.Overlap(a.Previous, a.Current, ships[0].Body,
                b.Previous, b.Current, ships[1].Body), "The ships overlapped in the channel.");
            if (a.Current == rearGoal && b.Current == frontGoal) return;
            if (world.Tick == 60)
            {
                Check(a.Current.Y > 6 * Cell && a.Current == a.Previous && b.Current.Y == 8 * Cell,
                    "The corvette did not wait at the occupied exit.");
                world.Step([new(61, 1, 2, CommandKind.Move, front, frontGoal)]);
            }
            else world.Step();
        }
        throw new InvalidOperationException("The ships stalled after the channel exit opened.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static WorldPosition Point(int x, int y) => new(x * Cell + Cell / 2, y * Cell + Cell / 2);
}
