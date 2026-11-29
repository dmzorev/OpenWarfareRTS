using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Presentation;

namespace OpenWarfareRTS.Samples;

internal static class TransitScenario
{
    private const int Size = WorldPosition.UnitsPerCell;
    private const int Speed = 256;
    private static WorldPosition Point(int x, int y) => new(x * Size + Size / 2, y * Size + Size / 2);

    internal static (long Normal, long Boosted, long Fixed, long Portal, long TickPass, string Hash) Verify(int workers, bool reverseJobs)
    {
        long normal = VerifySpeed(TransitKind.Tunnel, TransitSpeedMode.Normal, 0);
        long boosted = VerifySpeed(TransitKind.Tunnel, TransitSpeedMode.Multiplier, 400);
        long fixedTime = VerifySpeed(TransitKind.Tunnel, TransitSpeedMode.Fixed, 1024);
        long portal = VerifySpeed(TransitKind.Portal, TransitSpeedMode.Fixed, 8192);
        Check(normal == 52 && boosted == 13 && fixedTime == 13 && portal == 2, "Transit speed did not match its network.");
        VerifyRouteChoice();
        long tickPass = VerifyTickPass();
        VerifyNetworkChain();
        return (normal, boosted, fixedTime, portal, tickPass, VerifyClosure());

        SimulationWorld Create(TransitKind kind, TransitSpeedMode mode, int speed, bool detour = false)
        {
            var definition = new TransitDefinition("line", kind, mode, speed);
            UnitDefinition[] types =
            [
                new("scout", 100, visionRadius: 1536),
                new("entry", 100, movable: false, transit: definition),
                new("engineer", 100, ["idle", "move", "fire"], weapon: new(4096, 4096, 25, 3, 0, effect: WeaponEffect.Repair)),
                new("enemy", 100, ["idle", "move", "fire"], visionRadius: 3072, weapon: new(512, 512, 100, 100, 0))
            ];
            return new(types, 28 * Size, 18 * Size, speedPerTick: Speed, navigationGrid: new(28, 18,
                Enumerable.Range(0, detour ? 15 : 18).Select(y => new GridCell(11, y))),
                navigationWorkers: workers, reverseNavigationJobs: reverseJobs, players: [new(1, "Blue"), new(2, "Red")]);
        }

        (SimulationWorld World, EntityId Entry, EntityId Exit, EntityId Scout) Start(TransitKind kind, TransitSpeedMode mode, int speed,
            bool detour = false, uint owner = 1)
        {
            var world = Create(kind, mode, speed, detour);
            uint buildingOwner = kind == TransitKind.Tunnel ? 0u : 1;
            var entry = world.AddInitialUnit(1, Point(5, 4), buildingOwner);
            var exit = world.AddInitialUnit(1, Point(18, 4), buildingOwner);
            var scout = world.AddInitialUnit(0, Point(5, 8), owner);
            return (world, entry, exit, scout);
        }

        long VerifySpeed(TransitKind kind, TransitSpeedMode mode, int speed)
        {
            var run = Start(kind, mode, speed, owner: kind == TransitKind.Tunnel ? 2u : 1);
            using var world = run.World;
            var goal = Point(23, 8);
            Check(world.TransitLinks(run.Entry).Select(l => l.Endpoint).SequenceEqual([run.Exit]), "Default network failed to link.");
            Send(world, CommandKind.Move, run.Scout, goal);
            Until(world, () => Pose(world, run.Scout).Transit.Active, "The distant move did not use transit.");
            long enter = world.Tick;
            long duration = Pose(world, run.Scout).Transit.ArrivalTick - enter;
            Check(!world.IsVisible(kind == TransitKind.Tunnel ? 1u : 2u, run.Scout), "The opposing player observed a traveller.");
            Check(Pose(world, run.Scout).Transit.Exit == run.Exit, "Wrong destination endpoint.");
            for (int i = 1; i < duration; i++) { world.Step(); Check(Pose(world, run.Scout).Transit.Active, "Transit ended early."); }
            world.Step();
            var emerged = Pose(world, run.Scout);
            Check(!emerged.Transit.Active && emerged.Current == emerged.Previous &&
                world.Events.ToArray().Any(e => e.Kind == WorldEventKind.TransitExited && e.TargetEntity == run.Exit), "Exit missed its tick or interpolated through the map.");
            Until(world, () => Pose(world, run.Scout).Current == goal, "The original destination was lost.");
            return duration;
        }

        void VerifyRouteChoice()
        {
            var slow = Start(TransitKind.Tunnel, TransitSpeedMode.Fixed, 32, detour: true);
            using (var world = slow.World)
            {
                Send(world, CommandKind.Move, slow.Scout, Point(23, 8));
                Until(world, () =>
                {
                    Check(!Pose(world, slow.Scout).Transit.Active, "A slow tunnel beat a faster surface route.");
                    return Pose(world, slow.Scout).Current == Point(23, 8);
                }, "The walker did not get around the wall.", 320);
            }
            var fast = Start(TransitKind.Portal, TransitSpeedMode.Fixed, 8192, detour: true);
            using (var world = fast.World)
            {
                var red = world.AddInitialUnit(0, Point(6, 8), 2);
                var redPortal = world.AddInitialUnit(1, Point(6, 2), 2);
                var otherNetwork = world.AddInitialUnit(1, Point(6, 6), 1);
                world.SetInitialTransitNetwork(otherNetwork, "independent");
                Check(world.TransitLinks(fast.Entry).Select(l => l.Endpoint).SequenceEqual([fast.Exit]) &&
                    world.TransitLinks(redPortal).Length == 0 && world.TransitLinks(otherNetwork).Length == 0,
                    "Ownership or override did not isolate networks.");
                Send(world, CommandKind.Move, red, Point(23, 10));
                Send(world, CommandKind.Move, fast.Scout, Point(23, 8));
                Until(world, () => Pose(world, fast.Scout).Transit.Active, "A faster route through a portal was ignored.");
                Until(world, () =>
                {
                    Check(!Pose(world, red).Transit.Active, "An enemy used a player's portal.");
                    return Pose(world, red).Current == Point(23, 10);
                }, "Enemy did not continue over the surface.", 320);
            }
        }

        long VerifyTickPass()
        {
            long near = Run(12);
            long far = Run(24);
            Check(near == 5 && far == 5, "A fixed-tick portal depended on the distance between its ends.");
            return near;

            long Run(int exitX)
            {
                using var world = Create(TransitKind.Portal, TransitSpeedMode.FixedTicks, 5, detour: true);
                var entry = world.AddInitialUnit(1, Point(10, 4), 1);
                var exit = world.AddInitialUnit(1, Point(exitX, 4), 1);
                var scout = world.AddInitialUnit(0, Point(10, 8), 1);
                Send(world, CommandKind.Move, scout, Point(exitX + 2, 8));
                Until(world, () => Pose(world, scout).Transit.Active, "A fixed-tick portal was ignored.");
                long enter = world.Tick;
                Check(Pose(world, scout).Transit.Exit == exit, "A fixed-tick passage chose another exit.");
                Check(world.TransitLinks(entry).Select(link => link.Endpoint).SequenceEqual([exit]), "The fixed-tick network did not link.");
                return Pose(world, scout).Transit.ArrivalTick - enter;
            }
        }

        void VerifyNetworkChain()
        {
            var transit = new TransitDefinition("line", TransitKind.Tunnel, TransitSpeedMode.Fixed, 1024);
            using var world = new SimulationWorld([new("scout", 100), new("entry", 100, movable: false, transit: transit)],
                32 * Size, 16 * Size, speedPerTick: Speed, navigationGrid: new(32, 16,
                    Enumerable.Range(0, 16).SelectMany(y => new[] { new GridCell(10, y), new GridCell(20, y) })),
                navigationWorkers: workers, reverseNavigationJobs: reverseJobs);
            var a = world.AddInitialUnit(1, Point(5, 4));
            var b = world.AddInitialUnit(1, Point(13, 4));
            var c = world.AddInitialUnit(1, Point(17, 8));
            var d = world.AddInitialUnit(1, Point(26, 8));
            world.SetInitialTransitNetwork(c, "east");
            world.SetInitialTransitNetwork(d, "east");
            var scout = world.AddInitialUnit(0, Point(5, 9), 1);
            var second = world.AddInitialUnit(0, Point(6, 9), 1);
            var goal = Point(28, 10);
            world.Step([new(1, 0, 1, CommandKind.MoveSelected, Position: goal, Recipients: new([scout, second]))]);
            List<EntityId> exits = [];
            int crossings = 0;
            Until(world, () =>
            {
                foreach (var e in world.Events)
                    if (e.Kind == WorldEventKind.TransitExited)
                    {
                        if (e.Entity == scout) exits.Add(e.TargetEntity);
                        crossings++;
                    }
                return Pose(world, scout).Current.X >= 27 * Size && Pose(world, second).Current.X >= 27 * Size;
            }, "The group did not chain two disconnected networks.");
            Check(exits.SequenceEqual([b, d]) && crossings == 4 && world.TransitLinks(a).Length == 1,
                "The chain lost an exit or grouped all units into one destination.");
            Check(Pose(world, scout).Current != Pose(world, second).Current, "Group destinations overlapped.");
        }

        string VerifyClosure()
        {
            var run = Start(TransitKind.Tunnel, TransitSpeedMode.Normal, 0);
            using var world = run.World;
            var repair = world.AddInitialUnit(2, Point(19, 7), 1);
            var aim = Point(23, 8);
            Send(world, CommandKind.Move, run.Scout, aim);
            Send(world, CommandKind.Destroy, run.Exit);
            Until(world, () => Pose(world, run.Scout).Order.Phase == OrderPhase.Waiting, "A closed entrance did not invalidate its route.");
            Check(Pose(world, run.Exit).Health == 0 && world.TransitLinks(run.Entry).Length == 0, "The ruined building was removed or still linked.");
            Send(world, CommandKind.RepairTarget, repair, target: run.Exit);
            Check(Pose(world, run.Exit).Health is > 0 and < 100 && world.TransitLinks(run.Entry).Length == 0, "Partial repair reopened a tunnel.");
            Until(world, () => Pose(world, run.Scout).Transit.Active, "Repair failed to wake the waiting route.");
            var approach = Pose(world, run.Scout).Current;
            world.Step([
                new(world.Tick + 1, 0, 1, CommandKind.Destroy, run.Exit),
                new(world.Tick + 1, 0, 2, CommandKind.Destroy, run.Entry),
                new(world.Tick + 1, 0, 3, CommandKind.Stop, run.Scout),
                new(world.Tick + 1, 0, 4, CommandKind.Spawn, Position: approach, UnitType: 3, Owner: 2)
            ]);
            Check(Pose(world, run.Scout).Transit.Active && world.Count == 5, "A traveller stopped or blocked the vacated position.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Restore);
            Check(restored.Report() == world.Report(), "Snapshot lost the hidden journey.");
            for (int i = 0; i < 65; i++) { world.Step(); restored.Step(); }
            Check(Pose(world, run.Scout).Transit.Active && Pose(world, run.Scout).Health == 100 && restored.Report() == world.Report(),
                "A traveller emerged with both ends ruined, took damage, or restored differently.");
            Send(world, CommandKind.RepairTarget, repair, target: run.Exit);
            Send(restored, CommandKind.RepairTarget, repair, target: run.Exit);
            Until(world, () =>
            {
                Check(restored.Report() == world.Report(), "Replay diverged after repairing an exit.");
                if (!Pose(world, run.Scout).Transit.Active) return true;
                restored.Step();
                return false;
            }, "A stranded traveller did not emerge after repair.");
            var ended = Pose(world, run.Scout);
            Check(ended.Current.X > 17 * Size && ended.Order.Phase == OrderPhase.Idle && ended.Current != aim, "Stop inside did not apply after exit.");
            return world.Report().StateHash;

            SimulationWorld Restore()
            {
                var fixture = Start(TransitKind.Tunnel, TransitSpeedMode.Normal, 0);
                fixture.World.AddInitialUnit(2, Point(19, 7), 1);
                return fixture.World;
            }
        }
    }

    private static EntityPose Pose(SimulationWorld world, EntityId id)
    {
        var poses = new EntityPose[world.Count];
        world.CopyPoses(poses);
        return poses.Single(p => p.Id == id);
    }
    private static void Send(SimulationWorld world, CommandKind kind, EntityId id, WorldPosition point = default, EntityId target = default) =>
        world.Step([new(world.Tick + 1, 0, 1, kind, id, point, TargetEntity: target)]);
    private static void Until(SimulationWorld world, Func<bool> ready, string error, int limit = 260)
    {
        for (int i = 0; i < limit; i++) { if (ready()) return; world.Step(); }
        Check(ready(), error);
    }
    private static void Check(bool condition, string error)
    { if (!condition) throw new InvalidOperationException(error); }
}
