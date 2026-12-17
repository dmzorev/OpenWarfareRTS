using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Presentation;
using OpenWarfareRTS.Core.Visibility;
using static NavigationChecks;

internal static class WeaponBonusChecks
{
    private static WeaponDefinition Load(string bonuses, string extra = "") => WeaponCatalog.Load([new("bonuses.yaml", $$"""
        test:
          Weapon:
            Range: 4096
            AcquireRange: 4096
            Damage: 20
            WindupTicks: 0
            ReloadTicks: 10
            Bonuses: { {{bonuses}} }
            {{extra}}
        """)]).Weapons["test"];

    private static UnitDefinition Gun(WeaponDefinition weapon, int sight = 12000) =>
        new("gun", 100, ["idle", "move", "fire"], movable: false, body: BodyShape.None, weapon: weapon, visionRadius: sight);
    private static readonly PlayerDefinition[] Players = [new(1, "Blue"), new(2, "Red"), new(3, "Green")];
    private static void Check(bool success, string error) => NavigationChecks.Check(success, error);
    private static int Health(SimulationWorld world) => Poses(world).Single(p => p.Id.Value == 2).Health;
    private static WorldCommand Attack(long tick = 1) => new(tick, 1, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(2));

    internal static void Run(Action<string, Action> test)
    {
        test("Weapon bonuses: YAML validation and canonical rule order", () =>
        {
            static byte[] State(WeaponDefinition w)
            {
                using var buffer = new MemoryStream();
                using var writer = new BinaryWriter(buffer);
                w.WriteState(writer);
                return buffer.ToArray();
            }
            const string air = "air: { Targets: [air], RangePercent: 200 }";
            const string track = "spot: { RadarTracked: true, DamagePercent: 120 }";
            Check(State(Load(air + ", " + track)).SequenceEqual(State(Load(track + ", " + air))) &&
                !State(Load(air)).SequenceEqual(State(Load(track))), "The fingerprint must use the rules in canonical order.");
            NavigationChecks.Reject<ContentException>(() => Load("bad: { RangePercent: 0 }"));
            NavigationChecks.Reject<ContentException>(() => Load("bad: { ScatterPercent: -1 }"));
            NavigationChecks.Reject<ContentException>(() => Load("bad: { Targets: [air] }"));
            NavigationChecks.Reject<ContentException>(() => Load("bad: { Targets: [], ReloadPercent: 50 }"));
        });

        test("Weapon bonuses: acquisition and explicit orders use the same spatial target range", () =>
        {
            var weapon = Load("air: { Targets: [air, plane], RangePercent: 200 }", "Targets: [ground, air]");
            foreach (bool manual in new[] { false, true })
            foreach (int height in new[] { 0, 3200, 7000 })
            {
                using var sim = new SimulationWorld([Gun(weapon), new("target", 100, body: BodyShape.None,
                    flight: height == 0 ? null : new(cruiseAltitude: height))], 20000, 12000);
                sim.AddInitialUnit(0, new(2000, 4000), 1);
                sim.AddInitialUnit(1, new(8200, 4000, height), 2);
                sim.Step(manual ? [Attack()] : []);
                for (int i = 0; i < 6; i++) sim.Step();
                Check(Health(sim) == (height == 3200 ? 80 : 100), $"Wrong spatial bonus at height {height}, manual={manual}.");
            }
        });

        test("Weapon bonuses: allied radar stacks once with target class and is lost on jamming", () =>
        {
            var weapon = Load("armor: { Targets: [mechanical], DamagePercent: 125 }, spot: { RadarTracked: true, RangePercent: 200, DamagePercent: 150, ReloadPercent: 50 }");
            using var world = new SimulationWorld([
                Gun(weapon), new("target", 200, sensors: new(["visual", "radar.ground"]), targetCategories: new(["ground", "mechanical"])),
                new("observer", 100, sensors: new(detectors: [new("radar", "radar.ground", 12000)])),
                new("screen", 100, sensors: new(jamRange: 2500))], 20000, 12000, players: Players);
            world.SetInitialTeams(new Dictionary<uint, uint> { [1] = 1, [3] = 1 });
            world.AddInitialUnit(0, new(2000, 4000), 1);
            world.AddInitialUnit(1, new(8000, 4000), 2);
            world.AddInitialUnit(2, new(2000, 6000), 3);
            world.AddInitialUnit(2, new(2000, 8000), 3);
            world.Step([Attack()]);
            Check(Health(world) == 165, "Two allied detectors should grant a single additive bonus.");
            for (int i = 0; i < 5; i++) world.Step();
            Check(Health(world) == 130, "The adjusted reload was ignored.");
            world.Step([new(7, 0, 1, CommandKind.Spawn, Position: new(8000, 5500), UnitType: 3, Owner: 2)]);
            for (int i = 0; i < 13; i++) world.Step();
            Check(Health(world) == 130 && world.IsVisible(1, new(2)), "Visual observation replaced a jammed radar lock.");
        });

        test("Weapon bonuses: unseen tracked contacts gain range, sonar contacts do not", () =>
        {
            foreach (bool manual in new[] { false, true })
            foreach (bool radar in new[] { true, false })
            {
                var weapon = Load("lock: { RadarTracked: true, RangePercent: 200, DamagePercent: 150 }", "MinimumContact: Classified");
                using var sim = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 }, [
                    Gun(weapon, 0), new("target", 100, sensors: new(["visual", "radar.ground"])),
                    new("observer", 100, sensors: new(detectors: [new(radar ? "radar" : "sonar", "radar.ground", 12000, SensorDisplay.Classified)]))
                ], 20000, 12000, players: Players);
                sim.AddInitialUnit(0, new(2000, 4000), 1);
                sim.AddInitialUnit(1, new(8000, 4000), 2);
                sim.AddInitialUnit(2, new(2000, 6000), 1);
                if (manual)
                {
                    var frames = new FrameExchange();
                    frames.TryPublish(sim);
                    using var frame = frames.AcquireLatest(1)!;
                    sim.Step([new WorldCommand(1, 1, 1, CommandKind.AttackContact, new(1)) { ContactId = frame.Contacts[0].Knowledge.OrderId }]);
                }
                for (int i = 0; i < 8; i++) sim.Step();
                Check(!sim.IsVisible(1, new(2)) && Health(sim) == (radar ? 70 : 100), $"Wrong track bonus, radar={radar}.");
            }
        });

        test("Weapon bonuses: a stationary target only benefits from its own side's interference", () =>
        {
            var weapon = Load("screen: { TargetJammed: true, SourceMoving: false, TargetMoving: false, DamagePercent: 50 }");
            foreach (uint owner in new uint[] { 1, 2 })
            {
                using var world = new SimulationWorld([Gun(weapon), new("target", 100, body: BodyShape.None),
                    new("screen", 100, sensors: new(jamRange: 1500))], 16000, 12000, players: Players);
                world.AddInitialUnit(0, new(2000, 4000), 1);
                world.AddInitialUnit(1, new(5000, 4000), 2);
                world.AddInitialUnit(2, new(5000, 5000), owner);
                world.Step([Attack()]);
                Check(Health(world) == (owner == 1 ? 80 : 90), "Wrong jamming side or movement filter.");
            }
        });

        test("Weapon bonuses: scatter responds to hostile but not friendly fields", () =>
        {
            var weapon = Load("aim: { SourceJammed: false, ScatterPercent: 0 }, noisy: { SourceJammed: true, ScatterPercent: 200 }", "ScatterRadius: 400");
            foreach (uint owner in new uint[] { 1, 2 })
            {
                using var world = new SimulationWorld([Gun(weapon), new("target", 100, body: BodyShape.None),
                    new("screen", 100, sensors: new(jamRange: 2000))], 16000, 12000, players: Players);
                world.AddInitialUnit(0, new(2000, 4000), 1);
                world.AddInitialUnit(1, new(5000, 4000), 2);
                world.AddInitialUnit(2, new(2000, 5500), owner);
                world.Step([Attack()]);
                var fire = world.Events.ToArray().Single(e => e.Kind == WorldEventKind.WeaponFired);
                long dx = fire.Position.X - 5000, dy = fire.Position.Y - 4000;
                long squared = dx * dx + dy * dy;
                Check(owner == 1 ? squared == 0 : squared is > 0 and <= 640000, "Scatter ignored field ownership.");
            }
        });

        test("Weapon bonuses: projectile keeps launch damage across lock loss and recovery", () =>
        {
            var weapon = Load("spot: { RadarTracked: true, DamagePercent: 175 }", "Projectile: Cannon\n    Speed: 200");
            SimulationWorld Create()
            {
                var sim = new SimulationWorld([Gun(weapon), new("target", 100, sensors: new(["visual", "radar.ground"])),
                    new("observer", 100, sensors: new(detectors: [new("radar", "radar.ground", 10000)]))], 16000, 12000, players: Players);
                sim.AddInitialUnit(0, new(2000, 4000), 1);
                sim.AddInitialUnit(1, new(5400, 4000), 2);
                sim.AddInitialUnit(2, new(2000, 6000), 1);
                return sim;
            }
            using var original = Create();
            original.Step([Attack()]);
            using var restored = SimulationWorld.RestoreSnapshot(original.CaptureSnapshot(), Create);
            foreach (var sim in new[] { original, restored })
            {
                sim.Step([new(2, 0, 1, CommandKind.Remove, new(3))]);
                for (int i = 0; i < 18; i++) sim.Step();
                Check(Health(sim) == 65, "Damage was recalculated at impact.");
            }
            Check(original.Report() == restored.Report(), "Bonus snapshot diverged.");
        });
    }
}
