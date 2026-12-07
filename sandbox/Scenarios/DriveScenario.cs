using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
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

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static WorldPosition Point(int x, int y) => new(x * Cell + Cell / 2, y * Cell + Cell / 2);
}
