using OpenWarfareRTS.Core;
using OpenWarfareRTS.Content;
using static NavigationChecks;

internal static class LocalNavigationChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("LOCAL Stone Gates: a parked vehicle yields and reclaims its slot after snapshot restore", VerifyStoneTraffic);
        test("LOCAL Stone Gates: mirrored and offset convoys fill their original slots", () =>
        {
            var runs = ReliefNavigationScenario.StoneRuns.ToDictionary(run => run.Name);
            NavigationChecks.Check(runs.Count == 72, "Expected six sizes, two directions and six destinations.");
            foreach (var name in new[] { "stone-west-24-far-north", "stone-east-48-near-north" })
            {
                var run = runs[name];
                var f = ReliefNavigationScenario.Create(river: false, flat: false, drive: true, headOn: false, 4, false, run);
                using var world = f.World;
                var grid = world.NavigationGrid!;
                var goal = f.Moves.Single().Position;
                NavigationChecks.Check(goal.X / grid.CellSize == (run.Westbound ? 3 : 49) && goal.Y / grid.CellSize == 9,
                    $"Unexpected destination for {name}.");
                world.Step(f.Moves);
                var slots = Poses(world).Select(p => p.Order.Destination).ToHashSet();
                while (world.Tick < 2100 && world.MovingCount > 0) world.Step();
                NavigationChecks.Check(world.MovingCount == 0 && slots.Count == run.Count && slots.SetEquals(Poses(world).Select(p => p.Current)),
                    $"Convoy failed to occupy its original slots in {name}.");
            }
        });
        test("LOCAL Stone Gates: a queued convoy reaches the goal area across snapshot and job order", () =>
        {
            var run = ReliefNavigationScenario.StoneRuns.Single(r => r.Name == "stone-west-48-near-center");
            ReliefNavigationScenario.Fixture Create(int workers, bool reverse) =>
                ReliefNavigationScenario.Create(false, false, true, false, workers, reverse, run);
            var fixture = Create(4, false);
            using var world = fixture.World;
            world.Step(fixture.Moves);
            var goal = fixture.Moves.Single().Position;
            long radius = 5L * world.NavigationGrid!.CellSize;
            while (world.Tick < 600) world.Step();
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(1, true).World);
            var poses = new EntityPose[world.Count];
            while (world.Tick < 6000)
            {
                world.Step();
                restored.Step();
                if (world.Tick % 64 == 0 || world.Tick == 6000)
                    NavigationChecks.Check(world.Report() == restored.Report(), $"Queue diverged at {world.Tick}.");
                if (world.Tick < 4200) continue;
                world.CopyPoses(poses);
                foreach (var pose in poses)
                {
                    long x = pose.Current.X - goal.X, y = pose.Current.Y - goal.Y;
                    NavigationChecks.Check(x * x + y * y <= radius * radius, $"Vehicle {pose.Id} outside the goal area at {world.Tick}.");
                }
            }
            NavigationChecks.Check(poses.Length == run.Count, "Lost a convoy member.");
        });
        test("LOCAL Stone Gates: a later HoldPosition supersedes queue recovery", () =>
        {
            var run = ReliefNavigationScenario.StoneRuns.Single(r => r.Name == "stone-west-48-near-center");
            var f = ReliefNavigationScenario.Create(false, false, true, false, 4, false, run);
            using var world = f.World;
            world.Step(f.Moves);
            while (world.Tick < 600) world.Step();
            var id = new EntityId(15);
            var poses = Poses(world);
            int index = Array.FindIndex(poses, p => p.Id == id);
            var before = poses[index].Current;
            world.Step([new(601, 0, 2, CommandKind.HoldPosition, id)]);
            while (world.Tick < 1600)
            {
                world.CopyPoses(poses);
                NavigationChecks.Check(poses[index].Id == id && poses[index].Current == before, "Queue recovery moved a held vehicle.");
                world.Step();
            }
        });
        test("LOCAL River Bend: opposing vehicles cross the elevated span twice after snapshot restore", VerifyRiverTraffic);
        test("LOCAL River Bend: one convoy keeps its unobstructed crossing time", () =>
        {
            var f = ReliefNavigationScenario.Create(river: true, flat: false, drive: true, headOn: false, 4, false);
            using var world = f.World;
            world.Step(f.Moves);
            var slots = Poses(world).Where(p => p.Id != f.Bridge).Select(p => p.Order.Destination).ToHashSet();
            while (world.Tick < 846 && world.MovingCount > 0) world.Step();
            NavigationChecks.Check(slots.Count == 24 && world.MovingCount == 0 &&
                slots.SetEquals(Poses(world).Where(p => p.Id != f.Bridge).Select(p => p.Current)),
                "One-way traffic was delayed or lost a destination.");
        });
        test("LOCAL 1000 crowded members all clear the diagnostic wall and fill the destination", () =>
        {
            var catalog = UnitCatalog.Load([new("unit", "unit: {Health: {HP: 100}}")]);
            using var world = NavigationScenario.Create(catalog, 1000);
            world.Step(NavigationScenario.Commands(1000, 1));
            int failures = 0;
            for (int i = 1; i < 32768 && world.MovingCount > 0; i++)
            {
                world.Step();
                foreach (var value in world.Events) if (value.Kind == WorldEventKind.NoRoute) failures++;
            }
            NavigationChecks.Check(world.MovingCount == 0 && failures == 0, $"Crowded wall test stopped with {world.MovingCount} pending orders and {failures} failures");
            var grid = world.NavigationGrid!;
            var expected = Enumerable.Range(0, 1000).Select(i => grid.Center(grid.Index(new(grid.Width - 32 + i % 32, grid.Height / 2 - 15 + i / 32)))).ToHashSet();
            NavigationChecks.Check(expected.SetEquals(Poses(world).Select(p => p.Current)), "The compact destination was not actually filled");
        });
        test("LOCAL A nearly filled compact area accepts an outside member without a physical permutation cycle", () =>
        {
            var grid = new NavigationGrid(11, 11);
            GridCell[] starts = [new(4, 4), new(5, 4), new(6, 4), new(4, 5), new(6, 5), new(4, 6), new(5, 6), new(6, 6), new(2, 5)];
            using var world = World(grid, starts, speed: 128);
            world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(5, 5))))]);
            for (int i = 0; i < 500 && world.MovingCount > 0; i++) { Separated(world); world.Step(); }
            NavigationChecks.Check(world.MovingCount == 0, "A compact destination permutation remained stuck");
            var expected = Enumerable.Range(0, 9).Select(i => grid.Center(grid.Index(new(4 + i % 3, 4 + i / 3)))).ToHashSet();
            NavigationChecks.Check(expected.SetEquals(Poses(world).Select(p => p.Current)), "Local reassignment changed the destination set");
        });
        test("LOCAL Free same-direction rows advance as a convoy when another row is blocked", () =>
        {
            var grid = new NavigationGrid(16, 10);
            using var world = World(grid, Enumerable.Range(0, 9).Select(i => new GridCell(1 + i % 3, 2 + i / 3)).ToArray(), speed: 128);
            var before = Poses(world).ToDictionary(p => p.Id, p => p.Current);
            world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(8, 3)))),
                new(1, 0, 2, CommandKind.Move, new(9), before[new(9)])]);
            foreach (var pose in Poses(world).Where(p => p.Id.Value <= 6))
                NavigationChecks.Check(pose.Current.X == before[pose.Id].X + 128 && pose.Current.Y == before[pose.Id].Y, "Only the front unit moved in a free convoy");
            Separated(world);
        });
        test("LOCAL A follower does not pull a queued forward-moving unit into a side pocket", () =>
        {
            var free = Enumerable.Range(0, 7).Select(x => new GridCell(x, 1)).Append(new(4, 0)).ToHashSet();
            var grid = new NavigationGrid(7, 3, from y in Enumerable.Range(0, 3) from x in Enumerable.Range(0, 7)
                where !free.Contains(new(x, y)) select new GridCell(x, y));
            using var world = World(grid, [new(1, 1), new(4, 1), new(5, 1)], speed: 256);
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), grid.Center(grid.Index(new(6, 1)))),
                new(1, 0, 2, CommandKind.Move, new(2), grid.Center(grid.Index(new(5, 1))))]);
            int yields = 0;
            for (int i = 0; i < 100; i++) { yields += world.NavigationYields; Separated(world); world.Step(); }
            NavigationChecks.Check(yields == 0 && Poses(world).Single(p => p.Id.Value == 2).Current.Y == grid.Center(grid.Index(new(4, 1))).Y && Poses(world).Single(p => p.Id.Value == 2).Current.X <= grid.Center(grid.Index(new(4, 1))).X + 512, "A rear unit displaced its queued leader");
        });
        test("LOCAL A large mover bypasses an occupied detour endpoint after snapshot restore", () =>
        {
            var grid = new NavigationGrid(24, 16);
            var mover = BodyShape.Circle(800);
            var blocker = BodyShape.Circle(850);
            var occupied = new WorldPosition(8 * 1024, 8 * 1024);
            var destination = new WorldPosition(16 * 1024, occupied.Y);
            using var world = Create(1, false);
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), destination)]);
            while (world.Tick < 30) world.Step();
            NavigationChecks.Check(world.NavigationWaitingCount == 1, "The mover did not encounter the stationary body.");
            using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(4, true));
            while (world.Tick < 200 && world.MovingCount > 0)
            {
                world.Step();
                restored.Step();
                NavigationChecks.Check(world.Report() == restored.Report(), "Detour changed with snapshot restore or worker order.");
                var pose = Poses(world).Single(p => p.Id.Value == 1);
                NavigationChecks.Check(!BodyGeometry.Overlap(pose.Previous, pose.Current, mover, occupied, occupied, blocker),
                    "The mover crossed the stationary body.");
            }
            NavigationChecks.Check(Poses(world).Single(p => p.Id.Value == 1).Current == destination && world.MovingCount == 0,
                "The mover kept retrying the occupied endpoint.");

            SimulationWorld Create(int workers, bool reverse)
            {
                var sim = new SimulationWorld([new("vehicle", 100, body: mover), new("blocker", 100, body: blocker)],
                    grid.Width * grid.CellSize, grid.Height * grid.CellSize, navigationGrid: grid, speedPerTick: 128,
                    navigationWorkers: workers, reverseNavigationJobs: reverse);
                sim.AddInitialUnit(0, new(4 * 1024, occupied.Y), 1);
                sim.AddInitialUnit(1, occupied, 2);
                return sim;
            }
        });
        test("LOCAL An idle blocker leaves its own goal to yield and then returns", () =>
        {
            var free = Enumerable.Range(0, 7).Select(x => new GridCell(x, 1)).Append(new(3, 0)).ToHashSet();
            var grid = new NavigationGrid(7, 3, from y in Enumerable.Range(0, 3) from x in Enumerable.Range(0, 7)
                where !free.Contains(new(x, y)) select new GridCell(x, y));
            using var world = World(grid, [new(1, 1), new(3, 1)], speed: 256);
            world.Step([new(1, 0, 1, CommandKind.Move, new(1), grid.Center(grid.Index(new(5, 1))))]);
            int yields = 0;
            for (int i = 0; i < 160; i++) { yields += world.NavigationYields; Separated(world); world.Step(); }
            var poses = Poses(world).OrderBy(p => p.Id.Value).ToArray();
            NavigationChecks.Check(yields > 0 && world.MovingCount == 0 && poses[0].Current == grid.Center(grid.Index(new(5, 1))) && poses[1].Current == grid.Center(grid.Index(new(3, 1))), "An idle unit canceled its forced yield at its old goal");
        });
        test("LOCAL Diagnostic wall group completes its compact destination", () =>
        {
            var catalog = UnitCatalog.Load([new("unit", "unit: {Health: {HP: 100}}")]);
            using var world = NavigationScenario.Create(catalog, 36);
            world.Step(NavigationScenario.Commands(36, 1));
            for (int i = 1; i < 1400 && world.MovingCount > 0; i++) world.Step();
            NavigationChecks.Check(world.MovingCount == 0, "Diagnostic crowd remained stuck: " + world.MovingCount);
            var grid = world.NavigationGrid!;
            var expected = Enumerable.Range(0, 36).Select(i => grid.Center(grid.Index(new(grid.Width - 10 + i % 6, grid.Height / 2 - 2 + i / 6)))).ToHashSet();
            NavigationChecks.Check(expected.SetEquals(Poses(world).Select(p => p.Current)), "Stopping due to failure was mistaken for arrival");
        });
        test("LOCAL A scattered crowd gathers at its center instead of preserving its original offsets", () =>
        {
            var grid = new NavigationGrid(81, 81);
            GridCell[] starts = Enumerable.Range(0, 9).Select(i => new GridCell(10 + i % 3 * 30, 10 + i / 3 * 30)).ToArray();
            using var world = World(grid, starts, speed: 256);
            world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(40, 40))))]);
            for (int tick = 0; tick < 1500 && world.MovingCount > 0; tick++) { Separated(world); world.Step(); }
            NavigationChecks.Check(world.MovingCount == 0, "Crowd failed to gather");
            foreach (var pose in Poses(world))
            {
                int i = (int)pose.Id.Value - 1;
                NavigationChecks.Check(pose.Current == grid.Center(grid.Index(new(39 + i % 3, 39 + i / 3))), "Gathering retained old extent or reversed spatial assignment");
            }
        });
        test("LOCAL Compact regular groups keep spatial order and synchronized progress in eight directions", () =>
        {
            var grid = new NavigationGrid(31, 31);
            foreach (var delta in new GridCell[] { new(7, 0), new(-7, 0), new(0, 7), new(0, -7), new(7, 5), new(-7, 5), new(7, -5), new(-7, -5) })
            {
                using var world = World(grid, Enumerable.Range(0, 9).Select(i => new GridCell(14 + i % 3, 14 + i / 3)).ToArray(), speed: 128);
                var initial = Poses(world).ToDictionary(p => p.Id, p => p.Current);
                world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(15 + delta.X, 15 + delta.Y))))]);
                using var reference = new SimulationWorld([new("unit", 100)], grid.Width * grid.CellSize, grid.Height * grid.CellSize, speedPerTick: 128);
                reference.AddInitialUnit(0, initial[new(1)]);
                reference.Step([new(1, 0, 1, CommandKind.Move, new(1), initial[new(1)] with { X = initial[new(1)].X + delta.X * 1024, Y = initial[new(1)].Y + delta.Y * 1024 })]);
                for (int tick = 1; tick <= 128; tick++)
                {
                    var poses = Poses(world); var first = poses[0];
                    int dx = first.Current.X - initial[first.Id].X, dy = first.Current.Y - initial[first.Id].Y;
                    foreach (var pose in poses)
                    {
                        NavigationChecks.Check(pose.Current.X - initial[pose.Id].X == dx && pose.Current.Y - initial[pose.Id].Y == dy, "Members moved at different pace or swapped slots");
                        NavigationChecks.Check(delta.X == 0 || Math.Sign(dx) == Math.Sign(delta.X) || dx == 0, "Backwards X movement");
                        NavigationChecks.Check(delta.Y == 0 || Math.Sign(dy) == Math.Sign(delta.Y) || dy == 0, "Backwards Y movement");
                    }
                    Separated(world);
                    NavigationChecks.Check(first.Current == Poses(reference)[0].Current && world.MovingCount == reference.MovingCount * 9, "Common translation differs from normalized direct motion");
                    if (world.MovingCount == 0) break;
                    world.Step(); reference.Step();
                }
                NavigationChecks.Check(world.MovingCount == 0, "Common translation failed to finish");
                foreach (var pose in Poses(world)) NavigationChecks.Check(pose.Current == initial[pose.Id] with { X = initial[pose.Id].X + delta.X * 1024, Y = initial[pose.Id].Y + delta.Y * 1024 }, "Wrong assigned endpoint");
            }
        });
        test("LOCAL 10000 dense members advance together without backward gathering or cached allocations", () =>
        {
            var grid = new NavigationGrid(180, 150);
            using var world = World(grid, Enumerable.Range(0, 10000).Select(i => new GridCell(i % 100 + 4, i / 100 + 4)).ToArray(), speed: 128);
            world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(103, 53))))]);
            for (int i = 0; i < 24; i++) world.Step();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 16; i++) world.Step();
            NavigationChecks.Check(GC.GetAllocatedBytesForCurrentThread() - bytes == 0, "Synchronized translation allocates per tick");
            foreach (var pose in Poses(world))
            {
                int i = (int)pose.Id.Value - 1;
                NavigationChecks.Check(pose.Current.X == (i % 100 + 4) * 1024 + 512 + 41 * 128 && pose.Current.Y == (i / 100 + 4) * 1024 + 512, "Dense units waited or gathered before moving");
            }
            NavigationChecks.Check(world.NavigationWaitingCount == 0, "A dense row waited for its own moving neighbor");
            for (int tick = 41; tick < 400; tick++) world.Step();
            NavigationChecks.Check(world.MovingCount == 0 && world.Tick == 400, "10000 dense units did not all arrive at the common travel time");
        });
        test("LOCAL A compact destination remains complete after a one-cell passage with local reassignment", () =>
        {
            var grid = new NavigationGrid(19, 11, Enumerable.Range(0, 11).Where(y => y != 5).Select(y => new GridCell(9, y)));
            GridCell[] starts = Enumerable.Range(0, 9).Select(i => new GridCell(2 + i % 3, 4 + i / 3)).ToArray();
            using var a = World(grid, starts, speed: 256); using var b = World(grid, starts, workers: 4, speed: 256, reverse: true);
            WorldCommand[] command = [new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(15, 5))))];
            a.Step(command); b.Step(command); bool deformed = false;
            for (int i = 0; i < 1600 && (a.MovingCount > 0 || b.MovingCount > 0); i++)
            {
                deformed |= !a.GroupTranslating;
                NavigationChecks.Check(a.Report() == b.Report(), "Shared route depends on execution settings");
                Separated(a); Separated(b); a.Step(); b.Step();
            }
            NavigationChecks.Check(deformed && a.MovingCount == 0 && b.MovingCount == 0, "Group failed to deform/finish");
            var expected = Enumerable.Range(0, 9).Select(i => grid.Center(grid.Index(new(14 + i % 3, 4 + i / 3)))).ToHashSet();
            NavigationChecks.Check(expected.SetEquals(Poses(a).Select(p => p.Current)), "The compact destination changed after passage");
        });
        test("LOCAL Mid-segment retarget, destruction and spawn protect exact body occupancy", () =>
        {
            var grid = new NavigationGrid(15, 12); using var a = World(grid, [new(2, 2), new(3, 2), new(2, 3), new(3, 3)], speed: 128);
            a.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(10, 2))))]);
            a.Step([new(2, 0, 1, CommandKind.Destroy, new(2)),
                new(2, 0, 2, CommandKind.BlockCell, Position: grid.Center(grid.Index(new(2, 2)))),
                new(2, 0, 3, CommandKind.Spawn, Position: Poses(a).Single(p => p.Id.Value == 1).Current)]);
            NavigationChecks.Check(a.Events.ToArray().Count(e => e.Kind == WorldEventKind.CellOccupied) == 2, "Destroying a neighbor lost the remaining body occupancy");
            a.Step([new(3, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(5, 9))))]);
            for (int i = 0; i < 160 && a.MovingCount > 0; i++) { Separated(a); a.Step(); }
            NavigationChecks.Check(a.MovingCount == 0 && a.Count == 3, "Membership changes froze a synchronized edge");
        });
        test("LOCAL Boundary placement stays compact and blocked anchors project explicitly", () =>
        {
            var grid = new NavigationGrid(8, 8, [new(7, 7)]); using var world = World(grid, [new(1, 1), new(2, 1), new(1, 2), new(2, 2)], speed: 1024);
            world.Step([new(1, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(7, 7))))]);
            NavigationChecks.Check(world.Events.Length == 1 && world.Events[0].Kind == WorldEventKind.DestinationAdjusted && world.GroupSlotCount == 4, "Blocked anchor was not explicitly corrected");
            world.Step([new(2, 0, 1, CommandKind.MoveGroup, Position: grid.Center(grid.Index(new(7, 1))))]);
            for (int i = 0; i < 8 && world.MovingCount > 0; i++) { Separated(world); world.Step(); }
            var poses = Poses(world).OrderBy(p => p.Id.Value).ToArray();
            NavigationChecks.Check(poses[1].Current.X - poses[0].Current.X == 1024 && poses[2].Current.Y - poses[0].Current.Y == 1024 && poses[1].Current.X == 7 * 1024 + 512, "Independent clamping collapsed or flipped slots");
        });
    }

    private static void VerifyStoneTraffic()
    {
        static ReliefNavigationScenario.Fixture Create(int workers, bool reverse) =>
            ReliefNavigationScenario.Create(river: false, flat: false, drive: true, headOn: false, workers, reverse);
        var f = Create(4, false);
        using var world = f.World;
        world.Step(f.Moves);
        var slots = Poses(world).Select(p => p.Order.Destination).ToHashSet();
        while (world.Tick < 1000) world.Step();

        // Follow the parked vehicle that makes room for the last row. Its slot must survive the yield.
        var parked = f.Groups[0][19];
        WorldPosition Position() => Poses(world).Single(p => p.Id == parked).Current;
        var home = Position();
        NavigationChecks.Check(slots.Contains(home), "Expected a vehicle on a group slot.");
        int yields = 0;
        while (world.Tick < 1024)
        {
            world.Step();
            yields += world.NavigationYields;
        }
        NavigationChecks.Check(yields > 0 && Position() != home, "Expected a temporary retreat from the occupied slot.");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(1, true).World);
        while (world.Tick < 2000 && world.MovingCount > 0)
        {
            world.Step();
            restored.Step();
            NavigationChecks.Check(world.Report() == restored.Report() && world.Events.SequenceEqual(restored.Events),
                $"Stone Gates traffic diverged at tick {world.Tick}.");
        }
        NavigationChecks.Check(Position() == home, "The yielding vehicle did not reclaim its slot.");
        NavigationChecks.Check(world.MovingCount == 0 && slots.Count == 24 && slots.SetEquals(Poses(world).Select(p => p.Current)),
            "The convoy failed to occupy its original 24 slots.");
    }

    private static void VerifyRiverTraffic()
    {
        static ReliefNavigationScenario.Fixture Create(int workers, bool reverse) =>
            ReliefNavigationScenario.Create(river: true, flat: false, drive: true, headOn: true, workers, reverse);
        var f = Create(4, false);
        using var world = f.World;
        world.Step(f.Moves);
        var slots = Targets();
        while (world.Tick < 240) world.Step();
        NavigationChecks.Check(Poses(world).Any(p => world.BridgeSupportOf(p.Id) == f.Bridge), "Expected live traffic on the deck.");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), () => Create(1, true).World);
        while (world.Tick < 2000) Step([]);
        CheckArrival();
        Step([f.Moves[0] with { Tick = 2001, Sequence = 3, Position = f.Moves[1].Position },
              f.Moves[1] with { Tick = 2001, Sequence = 4, Position = f.Moves[0].Position }]);
        slots = Targets();
        while (world.Tick < 5000 && world.MovingCount > 0) Step([]);
        CheckArrival();

        void Step(WorldCommand[] commands)
        {
            world.Step(commands);
            restored.Step(commands);
            NavigationChecks.Check(world.Report() == restored.Report() && world.Events.SequenceEqual(restored.Events),
                $"Elevated bridge traffic diverged at tick {world.Tick}.");
        }
        HashSet<WorldPosition>[] Targets()
        {
            var poses = Poses(world).ToDictionary(p => p.Id);
            return f.Groups.Select(group => group.Select(id => poses[id].Order.Destination).ToHashSet()).ToArray();
        }
        void CheckArrival()
        {
            var poses = Poses(world).ToDictionary(p => p.Id);
            NavigationChecks.Check(world.MovingCount == 0, $"Traffic stalled at tick {world.Tick}.");
            for (int i = 0; i < slots.Length; i++)
                NavigationChecks.Check(slots[i].Count == f.Groups[i].Length && slots[i].SetEquals(f.Groups[i].Select(id => poses[id].Current)),
                    $"Group {i} did not occupy its own original slots.");
        }
    }
}
