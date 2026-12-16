using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using static NavigationChecks;

internal static class SupplyChecks
{
    private static readonly FootprintDefinition Dock = new(2, 2,
        [new(0, 0, new(false)), new(1, 0, new(false)), new(0, 1, new(false)), new(1, 1, new(false))]);

    private static UnitDefinition Truck(int capacity) => new("truck", 100,
        abilities: [new("harvest", "", AutoCast: true, Kind: AbilityKind.Harvest)], supply: new(SupplyRole.Truck, capacity));
    private static UnitDefinition Mine(int capacity) => new("mine", 100, movable: false, footprint: Dock,
        destruction: DestructionPolicy.Neutralize, supply: new(SupplyRole.Mine, capacity));
    private static UnitDefinition Depot() => new("depot", 100, movable: false, footprint: Dock, supply: new(SupplyRole.Depot));

    private static EntityPose Pose(SimulationWorld world, EntityId id) => Poses(world).Single(p => p.Id == id);
    private static long Credits(SimulationWorld world, uint owner)
    {
        var players = new PlayerPose[world.PlayerCount];
        world.CopyPlayers(players);
        return players.Single(p => p.Id == owner).Credits;
    }

    private static void VerifyForestHaul()
    {
        const int cell = WorldPosition.UnitsPerCell, width = 26, height = 18;
        var catalog = LiveContent.Manifest("isometric/game.yaml").LoadUnits();
        int Type(string name) => catalog.Units.ToList().FindIndex(unit => unit.Id == name);
        byte forest = catalog.Locomotion!.TerrainIndex("forest");
        // Two loading yards connected by a single-cell lane with two right-angle bends.
        bool Road(int x, int y) => x < 8 || x >= 18 || x <= 12 && y == 5 ||
            x == 12 && y is >= 5 and <= 12 || x >= 12 && y == 12;
        var grid = new NavigationGrid(width, height, terrain: Enumerable.Range(0, width * height)
            .Select(i => Road(i % width, i / width) ? (byte)0 : forest));
        using var world = new SimulationWorld(catalog.Units, width * cell, height * cell, navigationGrid: grid);
        world.AddInitialUnit(Type("supply-center"), new(3 * cell + cell / 2, 5 * cell), 1);
        world.AddInitialUnit(Type("mine"), new(22 * cell + cell / 2, 12 * cell), 1);
        var truck = world.AddInitialUnit(Type("supply-truck"), new(6 * cell + cell / 2, 5 * cell + cell / 2), 1);
        var type = catalog.Units[Type("supply-truck")];
        long start = Credits(world, 1);
        long expected = 3 * type.Supply!.Capacity;
        while (world.Tick < 3000 && Credits(world, 1) - start < expected)
        {
            world.Step();
            var pose = Pose(world, truck);
            NavigationChecks.Check(TerrainGeometry.Clear(world.NavigationGrid!, pose.Previous, pose.Current, type.Body, type.Locomotor),
                $"Supply truck crossed a forest edge at {pose.Current}.");
        }
        NavigationChecks.Check(Credits(world, 1) - start == expected,
            $"Expected three loads, got {Credits(world, 1) - start} credits. Truck at {Pose(world, truck).Current}.");
    }

    private static SimulationWorld ContainerWorld()
    {
        UnitDefinition[] types = [
            new("truck", 100, abilities: [new("harvest", "", AutoCast: true, Kind: AbilityKind.Harvest)],
                supply: new(SupplyRole.Truck, 96, dropUnit: "crate")),
            new("mine", 100, movable: false, footprint: Dock, destruction: DestructionPolicy.Neutralize,
                supply: new(SupplyRole.Mine, 123, container: new(96, 7, 4))),
            Depot(),
            new("crate", 100, movable: false, supply: new(SupplyRole.Mine, 96, removeWhenEmpty: true,
                container: new(96, 0, 4, LifetimeTicks: 150)))
        ];
        var world = new SimulationWorld(types, 24000, 16000, players: [new(1, "Blue", 0), new(2, "Red", 0)]);
        world.AddInitialUnit(1, new(6144, 8192), 1);
        world.AddInitialUnit(2, new(16384, 8192), 2);
        return world;
    }

    private static void ContainerRoundTrip()
    {
        using var world = ContainerWorld();
        EntityId mine = new(1), first = new(3), second = new(4);
        for (int i = 0; i < 30; i++) world.Step();
        NavigationChecks.Check(Pose(world, mine).Supply is { Amount: 123, Container.Production: 7 }, "Mine accumulated extra packages.");
        world.Step([new(31, 0, 1, CommandKind.Spawn, Position: new(8192, 8192), UnitType: 0, Owner: 1),
            new(31, 0, 2, CommandKind.Spawn, Position: new(6144, 10240), UnitType: 0, Owner: 1)]);
        NavigationChecks.Check(Pose(world, mine).Supply.Container.Loader == first, "Dock tie did not resolve by ID.");
        world.Step([new(32, 0, 1, CommandKind.Destroy, first)]);
        NavigationChecks.Check(world.Count == 3 && Pose(world, mine).Supply.Amount == 123, "An interrupted lift duplicated or lost ore.");
        world.Step();
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), ContainerWorld);
        void Step(params WorldCommand[] orders)
        {
            world.Step(orders);
            restored.Step(orders);
            NavigationChecks.Check(world.Report().StateHash == restored.Report().StateHash, "Container snapshot diverged.");
        }
        Step(); Step();
        NavigationChecks.Check(Pose(world, second).Supply.Amount == 96 && Pose(world, mine).Supply is { Amount: 27, Container.Production: 0 },
            "Expected one indivisible load and a newly empty output slot.");
        Step(new WorldCommand(36, 0, 1, CommandKind.Destroy, second));
        var drop = Poses(world).Single(p => p.UnitType == 3);
        NavigationChecks.Check(drop.Supply.Amount == 96 && drop.Presentation.Owner == 0, "Cargo failed to survive its truck.");
        using var expired = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), ContainerWorld);
        for (int i = 0; i < 149; i++) expired.Step();
        NavigationChecks.Check(Pose(expired, drop.Id).Supply.Amount == 96, "Cargo expired early.");
        expired.Step();
        NavigationChecks.Check(expired.Count == 2, "Loose cargo did not expire.");
        Step(new WorldCommand(37, 0, 1, CommandKind.Spawn, Position: new(7168, 10240), UnitType: 0, Owner: 2));
        for (int i = 0; i < 120 && Credits(world, 2) == 0; i++) Step();
        NavigationChecks.Check(Credits(world, 2) == 96 && !Poses(world).Any(p => p.UnitType == 3), "Rival failed to recover and deliver cargo.");
        Step(new WorldCommand(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: new(8192, 8192), UnitType: 0, Owner: 1));
        Step(); Step(); Step();
        NavigationChecks.Check(Pose(world, mine).Supply.Amount == 0 && Poses(world).Any(p => p.Supply.Amount == 27 && p.UnitType == 0),
            "Final partial load was lost or rounded up.");
    }

    private static void DriveThrough()
    {
        const int c = WorldPosition.UnitsPerCell;
        var drive = new Locomotor("wheels", [TerrainRule.Ground], BodyShape.Circle(398),
            drive: new(128, 48, 32, 48, 64, 128, 1536, 128, 768));
        var cells = new List<FootprintCell>();
        for (int x = 0; x < 6; x++)
        {
            for (int y = 0; y < 3; y++) cells.Add(new(x, y, new(false, false)));
            cells.Add(new(x, 3, new(true, x is 0 or 3 or 5), false));
            if (x is 1 or 2) cells.Add(new(x, 4, new(false, false)));
        }
        UnitDefinition[] types = [
            new("truck", 100, locomotor: drive, body: BodyShape.Circle(398),
                abilities: [new("harvest", "", AutoCast: true, Kind: AbilityKind.Harvest)],
                supply: new(SupplyRole.Truck, 96)),
            new("ore", 100, movable: false, footprint: Dock, destruction: DestructionPolicy.Neutralize,
                supply: new(SupplyRole.Mine, 384, container: new(96, 7, 4))),
            new("refinery", 100, movable: false, footprint: new(6, 5, cells),
                supply: new(SupplyRole.Depot, lane: new(-c, c, 37)))
        ];
        // A ready queue isolated from the production cadence of a single mine.
        foreach (int side in new[] { -1, 1 })
        {
            UnitDefinition crate = new("crate", 100, movable: false, supply: new(SupplyRole.Mine, 96,
                removeWhenEmpty: true, container: new(96, 0, 4, LifetimeTicks: 1500)));
            SimulationWorld Queue()
            {
                var sim = new SimulationWorld([..types, crate], 48 * c, 32 * c, navigationGrid: new(48, 32),
                    players: [new(1, "Blue", 0)]);
                sim.AddInitialUnit(2, new(24 * c, 16 * c + c / 2), 1);
                for (int i = 0; i < 4; i++)
                {
                    var p = new WorldPosition((24 + side * (6 + i * 3)) * c, 17 * c + c / 2);
                    sim.AddInitialUnit(0, p, 1);
                    sim.AddInitialUnit(3, p with { Y = p.Y + c });
                }
                return sim;
            }
            using var batch = Queue();
            long previous = 0;
            var served = new HashSet<EntityId>();
            var waited = new HashSet<EntityId>();
            byte[]? checkpoint = null;
            while (batch.Tick < 300 && served.Count < 4)
            {
                batch.Step();
                var poses = Poses(batch);
                var delivery = poses[0].Supply.Delivery;
                if (delivery.Started == batch.Tick)
                {
                    NavigationChecks.Check(served.Add(delivery.Truck) && delivery.Direction == -side &&
                        (previous == 0 || batch.Tick - previous == 37),
                        $"Unexpected convoy interval from side {side} at {batch.Tick}, previous {previous}.");
                    previous = batch.Tick;
                }
                NavigationChecks.Check(Credits(batch, 1) == served.Count * 96, "Convoy credit changed between pickups.");
                foreach (var t in poses)
                {
                    if (t.UnitType != 0) continue;
                    int distance = (t.Current.X - 23 * c) * side;
                    if (distance == 3 * c / 2 && t.Current == t.Previous && t.Supply.Amount == 96 &&
                        t.Order.Phase == OrderPhase.Waiting) waited.Add(t.Id);
                    if (Math.Abs(distance) <= c)
                        NavigationChecks.Check((t.Current.X - t.Previous.X) * side < 0, "Convoy stopped under trolley.");
                }
                if (served.Count == 1 && batch.Tick - previous == 21)
                {
                    NavigationChecks.Check(poses.Any(t => t.UnitType == 0 && t.Supply.Amount > 0 &&
                        Math.Abs(t.Current.X - 24 * c) < 3 * c), "Second truck waited outside for the full cycle.");
                    checkpoint = batch.CaptureSnapshot();
                }
            }
            NavigationChecks.Check(served.Count == 4 && checkpoint != null, "Incomplete queue.");
            NavigationChecks.Check(waited.Count == 3 && waited.IsSubsetOf(served),
                $"Expected three loaded trucks to wait at the pre-pickup stop, saw {waited.Count}.");
            using var replay = SimulationWorld.RestoreSnapshot(checkpoint!, Queue);
            while (replay.Tick < batch.Tick) replay.Step();
            NavigationChecks.Check(replay.Report() == batch.Report(), "Restored convoy diverged during overlapping trips.");
        }

        foreach (bool opposing in new[] { false, true })
        for (int rotation = 0; rotation < 4; rotation++)
        {
            int expected = opposing ? 768 : 384;
            var center = new WorldPosition(16 * c + (rotation % 2) * c / 2, 16 * c + (1 - rotation % 2) * c / 2);
            var (dx, dy) = rotation switch { 1 => (0, 1), 2 => (-1, 0), 3 => (0, -1), _ => (1, 0) };
            int X(WorldPosition p) => dx * (p.X - center.X) + dy * (p.Y - center.Y);
            int Y(WorldPosition p) => dx * (p.Y - center.Y) - dy * (p.X - center.X);
            int side = rotation < 2 ? 1 : -1;
            WorldPosition At(int x, int y) => new(center.X + x * dx - y * dy, center.Y + x * dy + y * dx);
            SimulationWorld Create()
            {
                var sim = new SimulationWorld(types, 32 * c, 32 * c, navigationGrid: new(32, 32),
                    players: [new(1, "Blue", 0)]);
                sim.AddInitialMapUnit(2, center, 1, true, quarterTurns: rotation);
                sim.AddInitialUnit(1, At(side * 10 * c, c / 2), 1);
                sim.AddInitialUnit(0, At(side * 8 * c, c), 1);
                if (opposing)
                {
                    sim.AddInitialUnit(1, At(-side * 10 * c, c / 2), 1);
                    sim.AddInitialUnit(0, At(-side * 8 * c, c), 1);
                }
                else sim.AddInitialUnit(0, At(side * 10 * c, 3 * c), 1);
                return sim;
            }
            using var world = Create();
            long last = 0;
            int delivered = 0;
            bool snapshot = false;
            for (int tick = 1; tick <= 2100; tick++)
            {
                world.Step();
                var poses = Poses(world);
                var delivery = poses[0].Supply.Delivery;
                if (delivery.Started == tick)
                {
                    var truck = poses.Single(p => p.Id == delivery.Truck);
                    int sign = delivery.Direction;
                    NavigationChecks.Check(sign * (X(truck.Previous) + c) < 0 && sign * (X(truck.Current) + c) >= 0 &&
                        Math.Abs(Y(truck.Current) - c) <= c / 4 && truck.Supply.Amount == 0,
                        "Credit without a crossing under the trolley.");
                    NavigationChecks.Check(tick - last >= 37, "Overlapping trolley cycles.");
                    delivered += 96;
                    last = tick;
                }
                NavigationChecks.Check(Credits(world, 1) == delivered, "Credit changed outside a handoff.");
                if (!snapshot && last > 0)
                {
                    using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                    for (int j = 0; j < 12; j++)
                    {
                        world.Step(); copy.Step(); tick++;
                        NavigationChecks.Check(world.Report().StateHash == copy.Report().StateHash, "Lane replay diverged.");
                        var truck = Pose(world, delivery.Truck);
                        NavigationChecks.Check(delivery.Direction * (X(truck.Current) - X(truck.Previous)) > 0,
                            $"Stopped or reversed under hoist at {tick} rotation {rotation}.");
                    }
                    copy.Step([new(tick + 1, 0, 1, CommandKind.Destroy, delivery.Truck)]);
                    NavigationChecks.Check(Credits(copy, 1) == delivered && Poses(copy)[0].Supply.Delivery == delivery,
                        "Losing an empty truck reversed a completed handoff.");
                    for (int j = 0; j < 600 && Credits(copy, 1) == delivered; j++) copy.Step();
                    NavigationChecks.Check(Credits(copy, 1) == delivered + 96, "Destroyed truck kept its lane reservation.");
                    snapshot = true;
                }
                if (delivered == expected) break;
            }
            NavigationChecks.Check(snapshot && delivered == expected, $"Lane {rotation} delivered {delivered} of {expected}.");
        }
    }

    public static void Run(Action<string, Action> test)
    {
        test("Supply: drive-through handoff, rotation, traffic and snapshot", DriveThrough);
        test("Supply: container handoff, interrupted lift, rival salvage, expiry and snapshot", ContainerRoundTrip);
        test("Drive: both automatic trucks keep delivering on the default skirmish map", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var map = MapScenario.Load(catalog, LiveContent.Read, manifest.Settings.Match.DefaultMap,
                defaultStartSetPath: manifest.Settings.Match.DefaultStartSet);
            using var world = map.CreateWorld(1);
            var depot = Poses(world).Single(p => p.Presentation.Owner == 1 && catalog.Units[p.UnitType].Id == "supply-center");
            world.Step([new(1, 0, 1, CommandKind.EnqueueTask, depot.Id, Action: "truck")]);
            var delivered = new Dictionary<EntityId, int>();
            var loaded = new HashSet<EntityId>();
            while (world.Tick < 3400)
            {
                world.Step();
                foreach (var truck in Poses(world))
                {
                    if (truck.Presentation.Owner != 1 || catalog.Units[truck.UnitType].Id != "supply-truck") continue;
                    if (truck.Supply.Amount == truck.Supply.Capacity) loaded.Add(truck.Id);
                    if (truck.Supply.Amount == 0 && loaded.Remove(truck.Id))
                        delivered[truck.Id] = delivered.GetValueOrDefault(truck.Id) + 1;
                }
                if (delivered.Count == 2 && delivered.Values.All(count => count >= 2)) return;
            }
            throw new InvalidOperationException($"Expected two deliveries from each truck. Completed trips: {string.Join(", ", delivered)}.");
        });
        test("Drive: supply truck makes three round trips through a one-cell forest lane", VerifyForestHaul);
        test("Supply: harvest replaces an active group route and its queue for the entire round trip", () =>
        {
            using var world = new SimulationWorld([Truck(12), Mine(100), Depot()], 32 * 1024, 24 * 1024,
                navigationGrid: new(32, 24), speedPerTick: 256);
            var mine = world.AddInitialUnit(1, new(6144, 8192), 1);
            var depot = world.AddInitialUnit(2, new(6144, 18432), 1);
            var truck = world.AddInitialUnit(0, new(10240, 8192), 1);
            var group = new EntitySet([truck]);
            world.Step([
                new(1, 0, 1, CommandKind.MoveSelected, Position: new(24576, 8192), Recipients: group),
                new(1, 0, 2, CommandKind.MoveSelected, Position: new(24576, 18432), Recipients: group, Queued: true)
            ]);
            NavigationChecks.Check(Pose(world, truck).Order is { QueuedCount: 1, Destination.X: > 20000 }, "The manual route was not activated");
            world.Step([new(2, 0, 1, CommandKind.UseAbility, truck, TargetEntity: truck, Action: "harvest")]);
            NavigationChecks.Check(Pose(world, truck).Order is { QueuedCount: 1, Destination.X: > 20000 },
                "A rejected assignment cleared the manual route");
            world.Step([new(3, 0, 1, CommandKind.UseAbility, truck, TargetEntity: mine, Action: "harvest")]);
            bool loaded = false, delivered = false, resumed = false;
            for (int i = 0; i < 180; i++, world.Step())
            {
                var pose = Pose(world, truck);
                NavigationChecks.Check(pose.Order is { Kind: UnitActionKind.Ability, QueuedCount: 0, Destination.X: < 12000 } &&
                    pose.Current.X < 12000,
                    $"A stale waypoint took over the haul at {world.Tick}: {pose.Order}");
                loaded |= pose.Supply.Amount == 12;
                delivered |= Credits(world, 1) == 12;
                if (delivered && pose.Supply.Amount > 0) { resumed = true; break; }
                if (pose.Supply.Station == default) continue;
                NavigationChecks.Check(pose.Supply.Station == (loaded && !delivered ? depot : mine), "The haul selected the wrong station");
                NavigationChecks.Check(pose.Guide is { Kind: UnitActionKind.Ability } guide && guide.Target == pose.Supply.Station,
                    $"The route guide did not follow the selected station at {world.Tick}: {pose.Guide}, {pose.Supply}");
            }
            NavigationChecks.Check(loaded && delivered && resumed, "The truck did not return to the mine after delivering its first load");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.HoldPosition, truck)]);
            var held = Pose(world, truck);
            NavigationChecks.Check(held.Supply.Automatic && held.Order.Phase == OrderPhase.Holding &&
                held.Guide == null && held.Supply.Station == default, "The mine pin masked a manual hold");
        });

        test("Supply: nearby crates fill one trip and disappear, then a partial load returns", () =>
        {
            var crate = UnitCatalog.Load([new("crate.yaml", """
                crate:
                  Health: {HP: 20}
                  Movement: {Enabled: false}
                  Body: {Radius: 128}
                  Supply: {Role: Mine, Capacity: 8, InitialAmount: 3, RemoveWhenEmpty: true}
                """)]).Units[0];
            using var world = new SimulationWorld([Truck(8), crate, Depot()], 24 * 1024, 16 * 1024,
                navigationGrid: new(24, 16), speedPerTick: 512);
            world.AddInitialUnit(2, new(2048, 8192), 1);
            var truck = world.AddInitialUnit(0, new(8192, 8192), 1);
            var first = world.AddInitialUnit(1, new(9216, 8192));
            var second = world.AddInitialUnit(1, new(11264, 8192));
            var distant = world.AddInitialUnit(1, new(18432, 8192));
            NavigationChecks.Check(Pose(world, first).Supply is { Amount: 3, Capacity: 8 }, "Wrong starting stock");
            world.Step([new(1, 0, 1, CommandKind.UseAbility, truck, TargetEntity: first, Action: "harvest")]);
            var removed = new List<EntityId>();
            for (int i = 0; i < 160 && Credits(world, 1) < 6; i++)
            {
                foreach (var value in world.Events)
                    if (value.Kind == WorldEventKind.Removed) removed.Add(value.Entity);
                world.Step();
            }
            NavigationChecks.Check(removed.SequenceEqual([first, second]) && Credits(world, 1) == 6 &&
                Pose(world, distant).Supply.Amount == 3 && Pose(world, truck).Supply.Mine == default,
                "The truck did not collect both nearby crates before unloading, or included the distant crate");
        });

        test("Supply: one truck per mine and depot, four units unloaded per tick", () =>
        {
            using var world = new SimulationWorld([Truck(8), Mine(16), Depot()], 20000, 16000);
            var mine = world.AddInitialUnit(1, new(8192, 8192));
            var otherMine = world.AddInitialUnit(1, new(12288, 4096));
            world.AddInitialUnit(2, new(12288, 8192), 1);
            var first = world.AddInitialUnit(0, new(10240, 8192), 1);
            var second = world.AddInitialUnit(0, new(12288, 6144), 1);
            var waiting = world.AddInitialUnit(0, new(10240, 9216), 1);
            for (int i = 0; i < 8; i++) world.Step();
            NavigationChecks.Check(Pose(world, first).Supply.Amount == 8 && Pose(world, second).Supply.Amount == 8 &&
                Pose(world, waiting).Supply.Amount == 0 && Pose(world, mine).Supply.Amount == 8 && Credits(world, 1) == 0,
                "Loading advanced more than one truck per mine or paid before unloading");
            world.Step();
            NavigationChecks.Check(Credits(world, 1) == 4 && Pose(world, first).Supply.Amount == 4 &&
                Pose(world, second).Supply.Amount == 8 && Pose(world, waiting).Supply.Amount == 1, "Dock queue or unloading rate differs");
            world.Step(); world.Step();
            NavigationChecks.Check(Credits(world, 1) == 12 && Pose(world, second).Supply.Amount == 4, "Second truck did not take its turn");
            world.Step([new(12, 0, 1, CommandKind.HoldPosition, second)]);
            NavigationChecks.Check(Pose(world, second).Supply.Amount == 4 && Pose(world, second).Order.Phase == OrderPhase.Holding,
                "A regular order must suspend unloading");
            for (int i = 0; i < 200; i++) world.Step();
            NavigationChecks.Check(Pose(world, mine).Supply.Amount == 0 && Pose(world, otherMine).Supply.Amount == 0 &&
                Credits(world, 1) == 28 && Pose(world, second).Supply.Amount == 4,
                "Exhaustion or interrupted delivery created or lost resources");
        });

        test("Supply: mine upgrade pauses service on arrival and keeps stock through ownership changes", () =>
        {
            const int upgradeTicks = 150;
            var engineer = new UnitDefinition("engineer", 100, constructionRange: 1536);
            var upgradeableMine = new UnitDefinition("mine", 100, states: ["owned"], movable: false, footprint: Dock,
                destruction: DestructionPolicy.Neutralize, supply: new(SupplyRole.Mine, 300),
                upgrades: [new("owned", 900, upgradeTicks, support: true, claimNeutral: true)]);
            var gun = new UnitDefinition("gun", 100, ["idle", "move", "fire"], weapon: new(8192, 8192, 101, 1000, 0));
            using var world = new SimulationWorld([Truck(1000), upgradeableMine, engineer, gun], 24000, 16000,
                speedPerTick: 512, players: [new(1, "Builder", 2000), new(2, "Rival", 0)]);
            var mine = world.AddInitialUnit(1, new(12288, 8192));
            var builder = world.AddInitialUnit(2, new(4096, 8192), 1);
            var enemy = world.AddInitialUnit(0, new(14336, 8192), 2);
            world.Step([new(1, 0, 1, CommandKind.StartUpgrade, builder, TargetEntity: mine)]);
            NavigationChecks.Check(Credits(world, 1) == 1100 && Pose(world, mine).Upgrade is { Payer: 1, Work: 0 } && Pose(world, mine).Supply.Amount == 299,
                "The blueprint did not charge immediately or blocked mining before arrival");
            world.Step([new(2, 0, 1, CommandKind.CancelUpgrade, Owner: 1, TargetEntity: mine)]);
            NavigationChecks.Check(Credits(world, 1) == 2000 && Pose(world, mine).Upgrade.Project is null, "Cancelling an untouched blueprint did not refund it");
            world.Step([new(3, 0, 1, CommandKind.StartUpgrade, builder, TargetEntity: mine)]);
            for (int i = 0; i < 60 && Pose(world, mine).Upgrade.Work == 0; i++) world.Step();
            var upgrading = Pose(world, mine);
            NavigationChecks.Check(upgrading.Upgrade.Active && upgrading.Presentation.Owner == 1 && upgrading.Supply.Amount < 298,
                "Engineer did not approach, start and claim the mine");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.CancelUpgrade, Owner: 1, TargetEntity: mine)]);
            NavigationChecks.Check(Credits(world, 1) == 2000 && Pose(world, mine).Presentation.Owner == 0 &&
                Pose(world, mine).Upgrade.Project is null, "Cancelling work did not refund it and return the mine to neutral");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.StartUpgrade, builder, TargetEntity: mine)]);
            int stock = Pose(world, mine).Supply.Amount;
            for (int i = 0; i < upgradeTicks; i++) world.Step();
            NavigationChecks.Check(Pose(world, mine).Upgrade.Completed == "owned" && Pose(world, mine).Supply.Amount == stock &&
                Pose(world, enemy).Supply.Amount == 300 - stock, "Upgrade failed, consumed ore or let a rival load");
            world.Step([new(world.Tick + 1, 0, 1, CommandKind.Spawn, Position: new(12288, 6144), UnitType: 0, Owner: 1)]);
            int remaining = Pose(world, mine).Supply.Amount;
            NavigationChecks.Check(remaining == stock - 2, "An owned mine must load twice as fast");
            world.Step([
                new(world.Tick + 1, 0, 1, CommandKind.SetAutoCast, new(4), Action: "harvest", Enabled: false),
                new(world.Tick + 1, 0, 2, CommandKind.Spawn, Position: new(17408, 8192), UnitType: 3, Owner: 2),
                new(world.Tick + 1, 0, 3, CommandKind.AttackTarget, new(5), TargetEntity: mine)]);
            NavigationChecks.Check(Pose(world, mine).Presentation.Owner == 0 && Pose(world, mine).Supply.Amount == remaining,
                "A lethal hit must restore the neutral mine with the same stock");
        });

        test("Supply: a produced truck travels and pays into its own account on the Valley", () => VerifyValley(live: false));
        test("Drive: a produced wheeled truck delivers supply on the isometric Valley", () => VerifyValley(live: true));

        static void VerifyValley(bool live)
        {
            ContentSource Read(string path) => live ? LiveContent.Read(path) : TestContent.Read(path);
            var manifest = live ? LiveContent.Manifest("isometric/game.yaml") : TestContent.Manifest("topdown/game.yaml");
            var catalog = manifest.LoadUnits();
            var oil = catalog.Units.Single(u => u.Id == "oil-derrick");
            var depot = catalog.Units.Single(u => u.Supply?.Role == SupplyRole.Depot);
            NavigationChecks.Check(oil.Build is null && oil.Capturable is not null && oil.Economy?.Income > 0 &&
                depot.ConstructionRange == 0 && depot.Products.Any(p => p.Unit == "supply-truck"),
                "Oil or depot content no longer meets the supply contract");
            var map = MapScenario.Load(catalog, Read, live ? manifest.Settings.Match.DefaultMap : TestContent.DefaultMap,
                defaultStartSetPath: live ? manifest.Settings.Match.DefaultStartSet : TestContent.DefaultStartSet);
            using var a = map.CreateWorld(1);
            using var b = map.CreateWorld(4);
            var initial = Poses(a);
            var depotId = initial.Single(p => p.Presentation.Owner == 1 && catalog.Units[p.UnitType].Supply?.Role == SupplyRole.Depot).Id;
            var depotPosition = initial.Single(p => p.Id == depotId).Current;
            var mineId = initial.Where(p => catalog.Units[p.UnitType].Supply?.Role == SupplyRole.Mine)
                .MinBy(p => Math.Abs(p.Current.X - depotPosition.X) + Math.Abs(p.Current.Y - depotPosition.Y)).Id;
            var trucks = new EntitySet(initial.Where(p => catalog.Units[p.UnitType].Supply?.Role == SupplyRole.Truck).Select(p => p.Id));
            long redCredits = Credits(a, 2);
            WorldCommand[] commands =
            [
                new(1, 0, 1, CommandKind.EnqueueTask, depotId, Action: "truck"),
                new(1, 0, 2, CommandKind.SetAutoCast, Recipients: trucks, Action: "harvest", Enabled: false)
            ];
            EntityId produced = default;
            long afterPurchase = Credits(a, 1);
            for (int tick = 1; tick <= 1400; tick++)
            {
                a.Step(commands); b.Step(commands);
                commands = [];
                if (tick == 1) afterPurchase = Credits(a, 1);
                if (produced != default) continue;
                var job = a.Events.ToArray().FirstOrDefault(e => e.Kind == WorldEventKind.Produced && e.Entity == depotId);
                if (job.TargetEntity == default) continue;
                produced = job.TargetEntity;
                commands =
                [
                    new(tick + 1, 0, 1, CommandKind.UseAbility, produced, TargetEntity: mineId, Action: "harvest"),
                    new(tick + 1, 0, 2, CommandKind.UseAbility, produced, TargetEntity: depotId, Action: "harvest")
                ];
            }
            var truck = Poses(a).Single(p => p.Id == produced && catalog.Units[p.UnitType].Supply?.Role == SupplyRole.Truck);
            NavigationChecks.Check(truck.Supply.Automatic && truck.Supply.Mine == mineId && truck.Supply.Depot == depotId &&
                Credits(a, 1) > afterPurchase && Credits(a, 2) == redCredits &&
                Poses(a).Any(p => p.Id == mineId && p.Supply.Amount < p.Supply.Capacity),
                $"No delivery reached the correct account: {truck.Current}, {truck.Supply}, credits {Credits(a, 1)}");
            NavigationChecks.Check(a.Report() == b.Report(), "Supply differs across navigation workers");
        }
    }
}
