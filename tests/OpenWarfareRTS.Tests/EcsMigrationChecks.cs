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

    // Every scenario hashes the complete frozen catalog, including the named inventories
    // and mount bindings compiled from the original Aircraft.Ammo declarations.
    private static readonly Dictionary<string, string> Expected = new()
    {
        ["direct"] = "20F2CC0689B250749FA13FD4A0EE5011B949B7496F084D76A359FFEDC495028C",
        // Formation leg anchors and prepared tree keys now participate in navigation state.
        ["navigation"] = "558B38019AD68DBCCA7F0393F65AA778C53F0DC816235F2DDB8162D2A2C220E8",
        ["combat"] = "A493876EE6E69560CC784FF255CB430D01C996B3058D5D36EA75F7A5208BC48E",
        ["buildings"] = "C06C99E8AF01F145054F541DD5FF7AF79F839BC897337916462B0ACFFBC38D0F",
        ["production"] = "BDB2E8B03B5EA8264A094CA22E1B61D8714DAF627A11F673715F238DFDC24A03"
    };

    internal static readonly JsonSerializerOptions TraceOptions = new() { Converters = { new EntitySetWriter() } };
    private sealed class EntitySetWriter : JsonConverter<EntitySet>
    {
        public override EntitySet Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, EntitySet value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value.Ids.ToArray(), options);
    }
}
