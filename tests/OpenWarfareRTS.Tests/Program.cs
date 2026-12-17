using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;

string? filter = args.FirstOrDefault(a => a.StartsWith("--filter=", StringComparison.Ordinal))?[9..];
string? suite = args.FirstOrDefault(a => a.StartsWith("--suite=", StringComparison.Ordinal))?[8..];
if (suite is not (null or "main" or "navigation"))
    throw new ArgumentException($"Unknown test suite: {suite}");
if (filter is not null && string.IsNullOrWhiteSpace(filter))
    throw new ArgumentException("--filter requires non-blank text");

int passed = 0;
var failures = new List<Exception>();
void Check(bool value, string message) { if (!value) throw new Exception(message); }
void Test(string name, Action check)
{
    if (suite != "navigation") Run(name, check);
}
void NavigationTest(string name, Action check)
{
    if (suite != "main") Run(name, check);
}
void Run(string name, Action check)
{
    if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) return;
    try { check(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception error) { failures.Add(error); Console.WriteLine($"FAIL {name}: {error.Message}"); }
}
void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
UnitCatalog Load(string text) => UnitCatalog.Load([new("units.yaml", text)]);

Test("Core definition rejects invalid IDs and health", () =>
{
    Reject<ArgumentException>(() => new UnitDefinition(" ", 10));
    Reject<ArgumentOutOfRangeException>(() => new UnitDefinition("scout", 0));
});
Test("Inherited content becomes typed gameplay definitions", () =>
{
    var catalog = Load("^base: {Health: {HP: 100}}\nscout: {Inherits: ^base}\ntank: {Inherits: ^base, Health: {HP: 300}}\n");
    Check(catalog.Units.Select(u => u.Id).SequenceEqual(["scout", "tank"]), "Stable ordinal order");
    Check(catalog.Units[0].MaxHealth == 100 && catalog.Units[1].MaxHealth == 300, "Inheritance");
});
Test("Fingerprint ignores file order and YAML formatting", () =>
{
    var first = Load("b: {Health: {HP: 20}}\na: {Health: {HP: 10}}\n");
    var second = UnitCatalog.Load([new("a", "a:\n  Health:\n    HP: 10\n"), new("b", "b: {Health: {HP: 20}}")]);
    Check(first.Summary == second.Summary, "Equivalent content must match");
    Check(first.Summary != Load("a: {Health: {HP: 11}}\nb: {Health: {HP: 20}}\n").Summary, "Changed gameplay data must differ");
});
Test("Invalid concrete and abstract definitions fail before use", () =>
{
    Reject<ContentException>(() => Load("x: {Health: {HP: 0}}"));
    Reject<ContentException>(() => Load("x: {Health: {Hp: 10}}"));
    Reject<ContentException>(() => Load("x: {}"));
    Reject<ContentException>(() => Load("^unused: {Health: {Typo: 10}}\nx: {Health: {HP: 1}}"));
    Reject<ArgumentException>(() => Load("^base: {Health: {HP: 1}}"));
});
ConfigurationChecks.Run(Test);
GameCompositionChecks.Run(Test);
GameModuleChecks.Run(Test);
LocalMatchChecks.Run(Test);
CampaignChecks.Run(Test);
FogChecks.Run(Test);
SensorChecks.Run(Test);
PresentationChecks.Run(Test);
Test("Ground spray follows wheel travel, substrate and observer time", GroundSprayChecks.Run);
Test("Ground tracks follow both sides and expire per observer", GroundTrackChecks.Run);
Test("Grass contacts separate stems, flatten and recover per observer", GrassContactChecks.Run);
Test("Shore field keeps channels open and deflects current at cliffs", ShoreFieldChecks.Run);
LocomotionChecks.Run(Test, NavigationTest);
NavalChecks.Run(Test);
OrderChecks.Run(Test);
WeaponChecks.Run(Test);
WeaponBonusChecks.Run(Test);
VeterancyChecks.Run(Test);
AmmoChecks.Run(Test);
AviationChecks.Run(Test);
DroneEscortChecks.Run(Test);
UtilityDroneChecks.Run(Test);
AirOperationsChecks.Run(Test);
InterceptionChecks.Run(Test);
Test("Bridges: collapse, detour, repair and field cache invalidation", () =>
    Check(BridgeScenario.VerifyDetour(1, false) == BridgeScenario.VerifyDetour(4, true), "Bridge detour differs by worker count."));
Test("Bridges: grounded and airborne actors, waiting orders and snapshot while repairing", () =>
{
    var first = BridgeScenario.VerifyCollapse(1, false);
    var parallel = BridgeScenario.VerifyCollapse(4, true);
    Check(first.Hash == parallel.Hash && first.LostOnDeck.SequenceEqual(parallel.LostOnDeck), "Bridge collapse differs by worker count.");
});
Test("Bridges: deck clearance and idempotent collapse", () => BridgeScenario.VerifyClearance(4, true));
Test("Bridges: combat collapse uses positions after movement", () =>
    Check(BridgeScenario.VerifyMovementBeforeCombat(1, false) == BridgeScenario.VerifyMovementBeforeCombat(4, true),
        "Bridge collapse during crossing differs by worker count."));
Test("Bridges: a group resumes its distinct destinations after repair", () =>
    Check(BridgeScenario.VerifyGroup(1, false) == BridgeScenario.VerifyGroup(4, true), "Bridge group differs by worker count."));
Test("Bridges: attack and repair from either bank under fog", BridgeScenario.VerifyBothBanks);
Test("Bridges: occupied exit, reversal, and a restored queue in both orientations", () =>
{
    foreach (bool alongY in new[] { false, true })
        Check(BridgeScenario.VerifyAdmission(1, false, alongY) == BridgeScenario.VerifyAdmission(4, true, alongY),
            "Bridge admission differs by worker count.");
});
Test("Bridges: hold on a bridge and fire between deck and shore", BridgeScenario.VerifyDeckCombat);
Test("Bridges: a discharged column fills its original group slots after restoring a snapshot", BridgeDischargeScenario.Verify);
Test("Mixed terrain: the column fills its original group slots after restoring a snapshot", MixedTerrainScenario.Verify);
Test("Bridges: simultaneous passage above and below, snapshot and collapse", BridgeScenario.VerifyUnderpass);
Test("Bridges: the slab blocks cross-level sight, cliff shots and fire paths", BridgeScenario.VerifyUnderpassCombat);
AirSupportChecks.Run(Test);
AirBoardingChecks.Run(Test);
CombatTargetRuleChecks.Run(Test);
ConditionGrantChecks.Run(Test);
FootprintChecks.Run(Test);
ActionProductionChecks.Run(Test);
OrderBoundaryChecks.Run(Test);
StanceChecks.Run(Test);
PatrolChecks.Run(Test);
RegularTrafficChecks.Run(Test);
ForceFireChecks.Run(Test);
RallyChecks.Run(Test);
DefinitionChecks.Run(Test);
TransportChecks.Run(Test);
EcsMigrationChecks.Run(Test);
EcsStorageChecks.Run(Test);
SpatialHealthChecks.Run(Test);
OrdersMotionChecks.Run(Test);
CombatPresentationChecks.Run(Test);
EcsNavigationIntegrationChecks.Run(Test);
PlayerChecks.Run(Test);
SupplyChecks.Run(Test);
UpgradeChecks.Run(Test);
MapChecks.Run(Test);
MapCompilationChecks.Run(Test);
SkirmishAiChecks.Run(Test);
BaseConstructionPlannerChecks.Run(Test);
CaptureMechanicChecks.Run(Test);
TransportConstructionMechanicChecks.Run(Test);
Test("Transit: speed, route choice, ownership, chained group moves, destruction and snapshot", () =>
{
    Check(OpenWarfareRTS.Samples.TransitScenario.Verify(1, false) == OpenWarfareRTS.Samples.TransitScenario.Verify(4, true),
        "Transit outcomes depend on navigation workers or completion order.");
});
Test("Transit: installed endpoint defaults and map network overrides round-trip", TransitMapChecks.Verify);
ConstructionChecks.Run(Test);
ConstructionWorkflowChecks.Run(Test);
TransformationChecks.Run(Test);
SimulationChecks.Run(Test);
ExactMovementChecks.Run(Test);
DriveChecks.Run(Test);
NavigationModuleChecks.Run(Test);
NavigationBaselineChecks.Run(Test);
GlobalNavigationChecks.Run(Test);
GlobalNavigationCacheChecks.Run(Test);
PortalNavigationChecks.Run(Test);
NavigationChecks.Run(Test, NavigationTest);
NavigationMechanicChecks.Run(Test);
GroupNavigationChecks.Run(Test);
PlaybackChecks.Run(Test);
LocalNavigationChecks.Run(NavigationTest);
if (filter is not null && passed == 0 && failures.Count == 0)
{
    Console.Error.WriteLine($"No engine checks match --filter={filter}");
    return 1;
}
Console.WriteLine($"{passed} OpenWarfare RTS checks passed; {failures.Count} failed.");
if (failures.Count > 0) throw new AggregateException(failures);
return 0;
