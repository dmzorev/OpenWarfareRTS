using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using static NavigationChecks;

internal static class AmmoChecks
{
    private static AmmoSnapshot Stores(SimulationWorld world)
    {
        NavigationChecks.Check(world.TryGetAmmo(new(1), out var ammo), "Missing inventory.");
        return ammo;
    }

    public static void Run(Action<string, Action> test)
    {
        test("Ammo: named pools and costs compile and reject invalid bindings", () =>
        {
            const string yaml = """
                actor:
                  Health: { HP: 100 }
                  Presentation: { Model: test, Animations: [idle, move, fire] }
                  Ammo: { Pools: { shared: 3, reserve: 1 } }
                  OnAmmoDepleted: { Action: RequestSupply }
                  Armaments:
                    Mounts:
                      main: { Weapon: grenade, AmmoPool: shared, AmmoConsumption: PerBurst, AmmoCost: 2 }
                  Actions:
                    Definitions:
                      sweep: { Recon: { Radius: 2048, DurationTicks: 3, CooldownTicks: 6 }, AmmoPool: shared }
                depot:
                  Health: { HP: 100 }
                  AmmoSupplier: { Radius: 2048, IntervalTicks: 5, Amount: 2 }
                """;
            UnitCatalog Load(string rules) => UnitCatalog.Load([new("ammo", rules)], weapons: LocomotionChecks.Weapons());
            var units = Load(yaml).Units;
            var actor = units.Single(u => u.Id == "actor");
            NavigationChecks.Check(actor.Ammo!.Pools.Count == 2 && actor.OnAmmoDepleted == AmmoDepletion.RequestSupply &&
                actor.Weapons.Single() is { AmmoCost: 2, AmmoConsumption: AmmoConsumption.PerBurst, AmmoPool: "shared" } &&
                actor.Abilities.Single().AmmoPool == "shared" && units.Single(u => u.Id == "depot").AmmoSupplier?.Amount == 2,
                "Invalid compiled inventory.");
            NavigationChecks.Reject<ContentException>(() => Load(yaml.Replace("AmmoPool: shared", "AmmoPool: missing")));
            NavigationChecks.Reject<ContentException>(() => Load(yaml.Replace("AmmoCost: 2", "AmmoCost: 4")));
            NavigationChecks.Reject<ContentException>(() => Load(yaml.Replace("shared: 3", "shared: 0")));
        });

        test("Ammo: shared ground ability and mount only pay for successful actions", () =>
        {
            var unit = new UnitDefinition("actor", 100, ["idle", "move", "fire"],
                ammo: new(new AmmoPoolDefinition("shared", 3)),
                weapons: [new("main", new(4096, 4096, 10, 4, 0), AmmoPool: "shared", AmmoCost: 2)],
                abilities: [new("shot", "main"), new("sweep", "", GroundTarget: true, Kind: AbilityKind.Recon, Range: 2048,
                    DurationTicks: 3, CooldownTicks: 6, AmmoPool: "shared")]);
            using var world = new SimulationWorld([unit, new("target", 100)], 16384, 16384);
            var actor = world.AddInitialUnit(0, new(4096, 4096), 1);
            var target = world.AddInitialUnit(1, new(7168, 4096), 2);
            var before = Stores(world);
            WorldCommand Sweep(int tick, int x) => new(tick, 0, 1, CommandKind.UseAbility, actor, new(x, 4096), Action: "sweep");
            world.Step([Sweep(1, 4096) with { TargetEntity = target }]);
            NavigationChecks.Check(Stores(world)[0].Remaining == 3, "Invalid action charged.");
            world.Step([Sweep(2, 4096)]);
            world.Step([Sweep(3, 4096)]);
            NavigationChecks.Check(before[0].Remaining == 3 && Stores(world)[0].Remaining == 2, "Cooldown charged or published inventory mutated.");
            world.Step([new(4, 0, 1, CommandKind.UseAbility, actor, TargetEntity: target, Action: "shot")]);
            for (int i = 0; i < 10; i++) world.Step();
            NavigationChecks.Check(Stores(world)[0].Remaining == 0 && Poses(world).Single(p => p.Id == target).Health == 90, "Shared cost not enforced.");
        });

        test("Ammo: interrupting a paid burst cannot transfer its remaining shots to another order", () =>
        {
            var unit = new UnitDefinition("actor", 100, ["idle", "move", "fire"],
                ammo: new(new AmmoPoolDefinition("shared", 1)), onAmmoDepleted: AmmoDepletion.RequestSupply,
                weapons: [new("main", new(4096, 4096, 10, 100, 0, burst: 3, burstIntervalTicks: 3),
                    AmmoPool: "shared", AmmoConsumption: AmmoConsumption.PerBurst)]);
            using var world = new SimulationWorld([unit, new("target", 100)], 16384, 16384);
            var actor = world.AddInitialUnit(0, new(4096, 4096), 1);
            var first = world.AddInitialUnit(1, new(7168, 4096), 2);
            var second = world.AddInitialUnit(1, new(4096, 7168), 2);
            world.Step([new(1, 0, 1, CommandKind.AttackTarget, actor, TargetEntity: first)]);
            world.Step([new(2, 0, 1, CommandKind.AttackTarget, actor, TargetEntity: second)]);
            for (int i = 0; i < 10; i++) world.Step();
            NavigationChecks.Check(Stores(world).SupplyRequested && Poses(world).Single(p => p.Id == second).Health == 100 &&
                Poses(world).Single(p => p.Id == first).Health == 90, "Transferred a prepaid burst.");
        });

        test("Ammo: only the owner observes inventory and a live request", () =>
        {
            var unit = new UnitDefinition("actor", 100, ammo: new(new AmmoPoolDefinition("shared", 1)),
                onAmmoDepleted: AmmoDepletion.RequestSupply, abilities: [new("sweep", "", GroundTarget: true,
                    Kind: AbilityKind.Recon, Range: 2048, DurationTicks: 3, CooldownTicks: 6, AmmoPool: "shared")]);
            using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
                [unit, new("observer", 100, visionRadius: 8192)], 16384, 16384, players: [new(1, "Blue"), new(2, "Red")]);
            var actor = world.AddInitialUnit(0, new(4096, 4096), 1);
            world.AddInitialUnit(1, new(7168, 4096), 2);
            world.Step([new(1, 0, 1, CommandKind.UseAbility, actor, new(4096, 4096), Action: "sweep")]);
            var frames = new FrameExchange();
            frames.TryPublish(world);
            using var own = frames.AcquireLatest(1)!;
            using var enemy = frames.AcquireLatest(2)!;
            NavigationChecks.Check(own.Poses.ToArray().Single(p => p.Id == actor).Ammo is { Count: 1, SupplyRequested: true } &&
                enemy.Poses.ToArray().Single(p => p.Id == actor).Ammo is { Count: 0, SupplyRequested: false }, "Leaked ammo.");
        });

        test("Ammo: field service can dispatch a truck or send a client to the depot and resume", () =>
        {
            foreach (var action in new[] { AmmoDepletion.RequestSupply, AmmoDepletion.ReturnAndResume, AmmoDepletion.ReturnAndStay })
            {
                SimulationWorld Create()
                {
                    var unit = new UnitDefinition("actor", 100, ammo: new(new AmmoPoolDefinition("shared", 1)),
                        onAmmoDepleted: action, abilities: [new("sweep", "", GroundTarget: true, Kind: AbilityKind.Recon,
                            Range: 2048, DurationTicks: 3, CooldownTicks: 6, AmmoPool: "shared")]);
                    var world = new SimulationWorld([unit, new("service", 100, movable: action == AmmoDepletion.RequestSupply,
                        ammoSupplier: new(1536, 2, ResponseRadius: 12288))], 24576, 16384);
                    world.AddInitialUnit(0, new(4096, 4096), 1);
                    world.AddInitialUnit(1, new(12288, 4096), 1);
                    world.AddInitialUnit(1, new(4096, 5632), 2);
                    return world;
                }
                using var world = Create();
                world.Step([new(1, 0, 1, CommandKind.UseAbility, new(1), new(4096, 4096), Action: "sweep")]);
                for (int i = 0; i < 6; i++) world.Step();
                NavigationChecks.Check(Stores(world).SupplyRequested && Stores(world)[0].Remaining == 0, "Enemy supplied a request.");
                using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                for (int i = 0; i < 350; i++) { world.Step(); copy.Step(); }
                var actors = Poses(world);
                var client = actors.Single(p => p.Id.Value == 1);
                var supplier = actors.Single(p => p.Id.Value == 2);
                NavigationChecks.Check(copy.Report() == world.Report() && Stores(world)[0].Remaining == 1 &&
                    !Stores(world).SupplyRequested && (action == AmmoDepletion.ReturnAndStay ? client.Current.X > 9000 : client.Current.X < 4600) &&
                    (action == AmmoDepletion.RequestSupply ? supplier.Current.X < 7000 : supplier.Current.X == 12288),
                    $"Failed {action} with client {client.Current} and supplier {supplier.Current}, request {Stores(world).SupplyRequested}.");
            }
        });

        test("Ammo: last paid burst survives a snapshot and supply waits for its last shot", () =>
        {
            foreach (var mode in new[] { AmmoConsumption.PerBurst, AmmoConsumption.PerShoot })
            {
                SimulationWorld Create()
                {
                    var unit = new UnitDefinition("actor", 100, ["idle", "move", "fire"],
                        ammo: new(new AmmoPoolDefinition("shared", 1)), onAmmoDepleted: AmmoDepletion.RequestSupply,
                        weapons: [new("main", new(4096, 4096, 10, 100, 0, burst: 3, burstIntervalTicks: 2),
                            AmmoPool: "shared", AmmoConsumption: mode)]);
                    var world = new SimulationWorld([unit, new("target", 100),
                        new("depot", 100, ammoSupplier: new(2048, 8))], 16384, 16384);
                    world.AddInitialUnit(0, new(4096, 4096), 1);
                    world.AddInitialUnit(1, new(7168, 4096), 2);
                    world.AddInitialUnit(2, new(4096, 5632), 1);
                    return world;
                }
                using var world = Create();
                world.Step([new(1, 0, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(2))]);
                NavigationChecks.Check(Stores(world)[0].Remaining == 0 && Stores(world).SupplyRequested == (mode == AmmoConsumption.PerShoot),
                    "Request interrupted a paid burst.");
                using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
                for (int tick = 2; tick <= 8; tick++)
                {
                    world.Step(); copy.Step();
                    NavigationChecks.Check(world.Report().StateHash == copy.Report().StateHash, "Restored inventory diverged.");
                    if (tick == 6) NavigationChecks.Check(Stores(copy).SupplyRequested, "No request on exhaustion.");
                }
                NavigationChecks.Check(Stores(copy)[0].Remaining == 1 && !Stores(copy).SupplyRequested, "Depot did not refill the unit.");
                NavigationChecks.Check(Poses(copy).Single(p => p.Id.Value == 2).Health == (mode == AmmoConsumption.PerBurst ? 70 : 90),
                    "Wrong number of shots.");
            }
        });
    }
}
