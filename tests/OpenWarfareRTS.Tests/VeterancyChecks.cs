using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Combat;
using OpenWarfareRTS.Core.Orders;
using static NavigationChecks;

internal static class VeterancyChecks
{
    private static VeterancyDefinition Ranks(params ExperienceRule[] rules) =>
        new(new Dictionary<string, int> { ["Veteran"] = 10, ["Elite"] = 20 }, rules);
    private static int Xp(SimulationWorld world, EntityId id) => Poses(world).Single(p => p.Id == id).Experience;
    private static UnitDefinition Gun(string name, VeterancyDefinition? ranks = null, int damage = 20,
        WeaponEffect effect = WeaponEffect.Damage, int burst = 1, bool ability = false, DamageModifier[]? modifiers = null) =>
        new(name, 1000, ["idle", "move", "fire"], movable: false, body: BodyShape.None,
            weapon: new(6000, 6000, damage, 1, windupTicks: 0, effect: effect, burst: burst, burstIntervalTicks: 1),
            abilities: ability ? [new("cast", "main")] : null, veterancy: ranks, damageModifiers: modifiers);

    internal static void Run(Action<string, Action> test)
    {
        test("Veterancy: YAML thresholds, passive progress, frame and snapshot", Passive);
        test("Veterancy: stacking, excluding and mitigating damage", Modifiers);
        test("Veterancy: effective damage and a single kill, no overkill", Damage);
        test("Veterancy: allied healing, no excess healing or resurrection", Healing);
        test("Veterancy: ability earned once per burst, not on rejected orders", Ability);
        test("Veterancy: a custom mechanic awards points to the isometric guard", Extension);
        test("Veterancy: a projectile keeps launch damage across a promotion and restore", Projectile);
        test("Veterancy: passengers retain projectile credit through a snapshot", Passenger);
        test("Veterancy: no rewards for friendly fire and no enemy XP in player frames", Friendly);
        test("Veterancy: invalid declarations and fingerprints", Validation);
    }

    private static UnitCatalog Load(string traits) => UnitCatalog.Load([new("xp.yaml",
        "unit:\n  Health: { HP: 100 }\n  " + traits.Replace("\n", "\n  "))]);

    private static void Passive()
    {
        var catalog = Load("""
            Veterancy: { Levels: { Veteran: 10, Elite: 20, Hero: 22 } }
            Experience@walk: { On: Distance, Every: 256, Amount: 10 }
            Experience@time: { On: Tick, Every: 3, Amount: 1 }
            Presentation:
              Model: unit
              States: [stripe]
              ConditionStates: { stripe: { RequiresCondition: [Veteran], UnlessCondition: [Elite] } }
            """);
        SimulationWorld Create()
        {
            var w = new SimulationWorld(catalog.Units, 10000, 10000, speedPerTick: 128);
            w.AddInitialUnit(0, new(2000, 2000), 1);
            w.AddInitialUnit(0, new(2000, 4000), 1);
            return w;
        }
        using var world = Create();
        EntityId id = new(1);
        world.Step([new(1, 1, 1, CommandKind.Move, id, new(2512, 2000))]);
        using var copy = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        for (int tick = 2; tick <= 9; tick++)
        {
            world.Step();
            copy.Step();
            int xp = Math.Min(2, tick / 2) * 10 + tick / 3;
            NavigationChecks.Check(Xp(world, id) == xp && Xp(world, new(2)) == tick / 3, $"Cross-actor or partial XP at {tick}: {Xp(world, id)}");
            NavigationChecks.Check(world.MeetsCondition(id, new(["Veteran"])) == (xp > 10) &&
                world.MeetsCondition(id, new(["Elite"])) == (xp > 20) &&
                world.MeetsCondition(id, new(["Hero"])) == (xp > 22), "Threshold or cumulative conditions changed.");
            NavigationChecks.Check((Poses(world)[0].Presentation.States != 0) == (xp > 10 && xp <= 20), "Presentation ignored conditions.");
            NavigationChecks.Check(world.Report() == copy.Report(), "Progress diverged after restoring a partial distance and time interval.");
        }
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var frame = frames.AcquireLatest()!;
        NavigationChecks.Check(frame.Poses[0].Experience == 23, "Frame omitted experience.");
    }

    private static void Modifiers()
    {
        var gun = Gun("test", Ranks(new ExperienceRule(ExperienceSource.Tick, 11)), damage: 100,
            modifiers: [new(110, 90, new(["Veteran"])), new(120, 80, new(["Elite"])),
                new(130, 70, new(["Veteran"], ["Elite"]))]);
        using var world = new SimulationWorld([gun, Gun("other", damage: 100)], 10000, 10000);
        world.AddInitialUnit(0, new(2000, 4000), 1);
        world.AddInitialUnit(1, new(4000, 4000), 2);
        world.Step([new(1, 1, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(2)),
            new(1, 2, 1, CommandKind.AttackTarget, new(2), TargetEntity: new(1))]);
        var first = Poses(world);
        NavigationChecks.Check(first[0].Health == 940 && first[1].Health == 860, $"First modifiers {first[0].Health}, {first[1].Health}");
        world.Step();
        var second = Poses(world);
        NavigationChecks.Check(second[0].Health == 870 && second[1].Health == 730, "Elite did not replace the exclusive buff.");
    }

    private static void Damage()
    {
        var gun = Gun("gun", Ranks(new(ExperienceSource.Damage, 1), new(ExperienceSource.Kill, 30)));
        using var world = new SimulationWorld([gun, new("victim", 25)], 10000, 10000);
        var a = world.AddInitialUnit(0, new(2000, 3000), 1);
        var b = world.AddInitialUnit(0, new(2000, 5000), 1);
        var victim = world.AddInitialUnit(1, new(4000, 4000), 2);
        world.Step([new(1, 1, 1, CommandKind.AttackTarget, a, TargetEntity: victim),
            new(1, 1, 2, CommandKind.AttackTarget, b, TargetEntity: victim)]);
        NavigationChecks.Check(world.Count == 2 && Xp(world, a) == 20 && Xp(world, b) == 35, $"Incorrect lethal credit {Xp(world, a)} + {Xp(world, b)}");
        NavigationChecks.Check(world.MeetsCondition(b, new(["Veteran", "Elite"])), "Multiple levels crossed by one hit were lost.");
    }

    private static void Healing()
    {
        foreach (bool killed in new[] { false, true })
        {
            var medic = Gun("medic", Ranks(new ExperienceRule(ExperienceSource.Healing, 2)), effect: WeaponEffect.Repair, ability: true);
            using var world = new SimulationWorld([medic, new("ally", 100), Gun("enemy", damage: 120)], 10000, 10000,
                players: [new(1, "Blue"), new(2, "Red"), new(3, "Green")]);
            world.SetInitialTeams(new Dictionary<uint, uint> { [1] = 1, [3] = 1 });
            var a = world.AddInitialUnit(0, new(2000, 3000), 1);
            var b = world.AddInitialUnit(0, new(2000, 5000), 1);
            var target = world.AddInitialMapUnit(1, new(4000, 4000), 3, false, initialHealth: 75);
            WorldCommand[] orders = [new(1, 1, 1, CommandKind.UseAbility, a, TargetEntity: target, Action: "cast"),
                new(1, 1, 2, CommandKind.UseAbility, b, TargetEntity: target, Action: "cast")];
            if (killed)
            {
                var enemy = world.AddInitialUnit(2, new(5000, 4000), 2);
                orders = [.. orders, new(1, 2, 1, CommandKind.AttackTarget, enemy, TargetEntity: target)];
            }
            world.Step(orders);
            NavigationChecks.Check(Xp(world, a) + Xp(world, b) == (killed ? 0 : 50), $"Wrong repair XP: {Xp(world, a)}, {Xp(world, b)}");
        }
    }

    private static void Ability()
    {
        var gun = Gun("gun", Ranks(new ExperienceRule(ExperienceSource.Ability, 3, Ability: "cast")), burst: 2, ability: true);
        using var world = new SimulationWorld([gun, new("target", 200)], 10000, 10000);
        var id = world.AddInitialUnit(0, new(2000, 4000), 1);
        var target = world.AddInitialUnit(1, new(4000, 4000), 2);
        world.Step([new(1, 1, 1, CommandKind.UseAbility, id, TargetEntity: id, Action: "cast")]);
        NavigationChecks.Check(Xp(world, id) == 0, "Invalid cast earned XP.");
        world.Step([new(2, 1, 1, CommandKind.UseAbility, id, TargetEntity: target, Action: "cast")]);
        world.Step();
        NavigationChecks.Check(Xp(world, id) == 3 && Poses(world)[1].Health == 160, "Burst paid per round or did not finish.");
    }

    private sealed class Training : IEndOfTickRule
    {
        public void Advance(GameplayTick tick)
        {
            NavigationChecks.Check(tick.GrantExperience(new(1), 100) && !tick.GrantExperience(new(2), 100),
                "A custom award must require a veterancy component.");
            NavigationChecks.Check(tick.MeetsCondition(new(1), new(["Veteran"])), "The awarded rank did not become active.");
        }
        public void WriteState(BinaryWriter writer) { }
    }

    private static void Extension()
    {
        var catalog = OpenWarfareRTS.Game.GameBuilder.Standard("test").Build(LiveContent.Manifest("isometric/game.yaml")).Catalog;
        var guard = catalog.Units.Single(u => u.Id == "classic-rifleman");
        var rules = new GameplayMechanics { EndOfTick = new("test.training", 1, () => new Training()) };
        using var world = SimulationWorld.CreateWithMechanics(rules, [guard, new("other", 100)], 10000, 10000);
        var id = world.AddInitialUnit(0, new(2000, 4000), 1);
        world.AddInitialUnit(1, new(4000, 4000), 1);
        var ranks = guard.Veterancy!;
        NavigationChecks.Check(ranks.Progress(50) == (null, 51), "The guard was promoted at equality.");
        world.Step();
        NavigationChecks.Check(ranks.Progress(Xp(world, id)) == ("Veteran", 151), "Expected a veteran guard.");
        world.Step();
        NavigationChecks.Check(ranks.Progress(Xp(world, id)) == ("Elite", 301), "Expected an elite guard.");
        world.Step();
        world.Step();
        NavigationChecks.Check(ranks.Progress(Xp(world, id)) == ("Hero", null) &&
            world.MeetsCondition(id, new(["Veteran", "Elite", "Hero"])), "A later rank replaced an earlier one.");
    }

    private static void Projectile()
    {
        var shooter = new UnitDefinition("shooter", 100, ["idle", "move", "fire"],
            weapon: new(6000, 6000, 40, 100, windupTicks: 0, projectile: ProjectileKind.Grenade, projectileSpeed: 256, splashRadius: 768),
            veterancy: Ranks(new(ExperienceSource.Tick, 11), new(ExperienceSource.Damage, 1)),
            damageModifiers: [new(150, Condition: new(["Veteran"])), new(200, Condition: new(["Elite"]))]);
        SimulationWorld Create()
        {
            var w = new SimulationWorld([shooter, new("target", 300)], 10000, 10000);
            w.AddInitialUnit(0, new(2000, 4000), 1);
            w.AddInitialUnit(1, new(5000, 4000), 2);
            return w;
        }
        using var world = Create();
        world.Step([new(1, 1, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(2))]);
        NavigationChecks.Check(Poses(world)[1].Health == 300, "The shot must be in flight.");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        for (int i = 0; i < 24; i++) { world.Step(); restored.Step(); }
        NavigationChecks.Check(world.Report() == restored.Report() && Poses(world)[1].Health == 240 &&
            Xp(world, new(1)) == 25 * 11 + 60, $"Report equal: {world.Report() == restored.Report()}, health {Poses(world)[1].Health}, XP {Xp(world, new(1))}");
    }

    private static void Passenger()
    {
        var ranks = Ranks(new ExperienceRule(ExperienceSource.Damage, 1));
        var shot = new WeaponDefinition(4096, 4096, 20, 100, 0, projectile: ProjectileKind.Cannon, projectileSpeed: 128);
        SimulationWorld Create()
        {
            var w = new SimulationWorld([
                new("infantry", 100, animations: ["idle", "move", "fire"], passenger: new("infantry"),
                    weapons: [new("main", shot, FireFromTransport: true)], veterancy: ranks),
                new("carrier", 250, transport: new(["infantry"], 2, fireFromInside: true), veterancy: ranks),
                new("target", 100)], 16000, 16000);
            w.AddInitialUnit(1, new(5000, 5000), 1);
            w.AddInitialUnit(0, new(4300, 5000), 1);
            w.AddInitialUnit(2, new(8500, 5000), 2);
            return w;
        }
        using var world = Create();
        world.Step([new(1, 1, 1, CommandKind.Enter, new(2), TargetEntity: new(1))]);
        for (int i = 0; i < 10; i++) world.Step();
        NavigationChecks.Check(world.ProjectileCount == 1 && Poses(world)[1].Carrier == new EntityId(1), "Missing passenger shot.");
        using var restored = SimulationWorld.RestoreSnapshot(world.CaptureSnapshot(), Create);
        for (int i = 0; i < 32; i++) { world.Step(); restored.Step(); }
        NavigationChecks.Check(world.Report() == restored.Report() && Xp(world, new(1)) == 0 && Xp(world, new(2)) == 20,
            "The carrier stole the passenger's XP.");
    }

    private static void Friendly()
    {
        var ranks = Ranks(new(ExperienceSource.Tick, 1), new(ExperienceSource.Damage, 1), new(ExperienceSource.Kill, 30));
        var gun = new UnitDefinition("gun", 100, ["idle", "move", "fire"], visionRadius: 8192,
            weapon: new(6000, 6000, 20, 20, windupTicks: 0), veterancy: ranks);
        using var world = SimulationWorld.CreateWithMechanics(new() { FogCellSize = 1024 },
            [gun, new("ally", 10), new("observer", 100, visionRadius: 8192)], 16384, 12288,
            players: [new(1, "Blue"), new(2, "Red")]);
        var shooter = world.AddInitialUnit(0, new(2048, 4096), 1);
        var point = new WorldPosition(6144, 4096);
        var ally = world.AddInitialUnit(1, point, 1);
        world.AddInitialUnit(2, new(4096, 6144), 2);
        var attack = SimulationSession.ToCommand(new(UnitActionKind.ForceFire, new([shooter]), point, ally));
        world.Step([attack.WithStamp(1, 1, 1)]);
        NavigationChecks.Check(world.Count == 2 && Xp(world, shooter) == 1, "Friendly fire gave combat XP.");
        var frames = new FrameExchange();
        frames.TryPublish(world);
        using var own = frames.AcquireLatest(1)!;
        using var other = frames.AcquireLatest(2)!;
        NavigationChecks.Check(own.Poses.ToArray().Single(p => p.Id == shooter).Experience == 1 &&
            other.Poses.ToArray().Single(p => p.Id == shooter).Experience == 0, "Experience leaked to the enemy.");
    }

    private static void Validation()
    {
        const string ranks = "Veterancy: { Levels: { Elite: 30, Veteran: 10 } }\n";
        string text = ranks + "Experience: { On: Kill, Amount: 10 }";
        var fingerprint = Load(text).Summary.Fingerprint;
        NavigationChecks.Check(fingerprint == Load(text.Replace("Elite: 30, Veteran: 10", "Veteran: 10, Elite: 30")).Summary.Fingerprint &&
            fingerprint != Load(text.Replace("Amount: 10", "Amount: 20")).Summary.Fingerprint &&
            fingerprint != Load(text.Replace("Elite: 30", "Elite: 40")).Summary.Fingerprint &&
            fingerprint != Load(text + "\nDamageModifier: { Dealt: 125 }").Summary.Fingerprint, "XP definition fingerprint mismatch.");
        foreach (string invalid in new[] { "Experience: { On: Kill }", ranks + "Experience: { On: Tick, Every: 0 }",
            ranks + "Experience: { On: Ability, Ability: bad }", "Veterancy: { Levels: { bad: -1 } }",
            "DamageModifier: { Received: -1 }", "DamageModifier: { RequiresCondition: [A], UnlessCondition: [A] }" })
            NavigationChecks.Reject<ContentException>(() => Load(invalid));
    }
}
