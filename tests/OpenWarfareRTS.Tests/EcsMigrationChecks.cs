using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using static NavigationChecks;

internal static class EcsMigrationChecks
{
    public static void Run(Action<string, Action> test)
    {
        foreach (var scenario in new[] { "direct", "navigation", "combat", "buildings", "production" })
            test("ECS baseline: " + scenario, () =>
            {
                const string fixture = "tests/OpenWarfareRTS.Tests/Fixtures/ecs-baseline";
                var terrain = LocomotionCatalog.Load([Read("terrain.yaml")]);
                var armor = ArmorCatalog.Load([Read("armor.yaml")]);
                var weapons = WeaponCatalog.Load([Read("weapons.yaml")], armor);
                var units = UnitCatalog.Load([Read("units.yaml")], terrain, weapons, armor);
                var buildings = UnitCatalog.Load([Read("units.yaml"), Read("buildings.yaml")], terrain, weapons, armor);
                static ContentSource Read(string file) => new(file, File.ReadAllText(Path.Combine(fixture, file)));
                using var world = scenario switch
                {
                    "direct" => DiagnosticScenario.Create(units, 100),
                    "navigation" => NavigationScenario.Create(units, 100, 1),
                    "combat" => ShowcaseScenario.Create(units),
                    _ => BuildingScenario.Create(buildings)
                };
                int ticks = scenario == "production" ? 160 : scenario == "navigation" ? 32 : 24;
                WorldCommand[] commands = scenario switch
                {
                    "direct" => DiagnosticScenario.Commands(100, ticks),
                    "navigation" => NavigationScenario.Commands(100, ticks),
                    "combat" => ShowcaseScenario.VerificationCommands(units),
                    "production" => ProductionScenario.Commands(buildings),
                    _ => BuildingScenario.Commands(buildings)
                };
                using var trace = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var frames = new FrameExchange();
                for (int tick = 0; tick <= ticks; tick++)
                {
                    if (tick != 0) world.Step(commands.Where(c => c.Tick == tick).ToArray());
                    frames.TryPublish(world);
                    using var frame = frames.AcquireLatest()!;
                    trace.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        State = world.Report(), Commands = world.AppliedCommands.ToArray(), Events = world.Events.ToArray(),
                        Entities = frame.Poses.ToArray(), Weapons = frame.Weapons.ToArray(),
                        Projectiles = frame.Projectiles.ToArray(), Tasks = frame.Tasks.ToArray(), Players = frame.Players.ToArray(), Projects = frame.ConstructionProjects.ToArray()
                    }, TraceOptions));
                }
                string actual = Convert.ToHexString(trace.GetHashAndReset());
                NavigationChecks.Check(actual == Expected[scenario], $"{scenario} trace changed: {actual}");
            });
    }

    // Frozen fixture catalog with the canonical YAML armor names and modifiers in the state hash.
    private static readonly Dictionary<string, string> Expected = new()
    {
        ["direct"] = "09B1216682D6B12AFD1B7F083B482721909DDBE178304A20F24DF5AC519A24E9",
        // Formation leg anchors and prepared tree keys now participate in navigation state.
        ["navigation"] = "785DC6F83E957D10FAEC602E76F869C8CA6F6709B544AEBA4E4D9E5E57EA8FDD",
        ["combat"] = "B1ADBEA09DDC2C44945CD713EA82DFF52486039F4FDF02E3F2AB203021CAFB8E",
        ["buildings"] = "2155DA114661B536E8C4B3F6E5901C0019FC630E706E09C1480F59B2ACAF2270",
        ["production"] = "7F074E86E25895DA03C3E7C1B7560F9AD157A06DF1EAAF815953BFA9DC577DE8"
    };

    internal static readonly JsonSerializerOptions TraceOptions = new() { Converters = { new EntitySetWriter() } };
    private sealed class EntitySetWriter : JsonConverter<EntitySet>
    {
        public override EntitySet Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, EntitySet value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value.Ids.ToArray(), options);
    }
}
