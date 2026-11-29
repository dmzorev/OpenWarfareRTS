using System.Reflection;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

internal static class NavigationModuleChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Navigation module: depends on Core and the runtime only", () =>
        {
            var references = typeof(WeightedNavigator).Assembly.GetReferencedAssemblies()
                .Select(reference => reference.Name ?? "")
                .ToArray();
            Check(references.Contains("OpenWarfareRTS.Core"), "Navigation must reference OpenWarfareRTS.Core.");
            string[] forbidden = ["OpenWarfareRTS.Gameplay", "OpenWarfareRTS.Content", "OpenWarfareRTS.AI", "OpenWarfareRTS.Network", "OpenWarfareRTS.Godot"];
            Check(!references.Any(forbidden.Contains), "Navigation references a gameplay-level assembly: " + string.Join(", ", references.Intersect(forbidden)));
            var other = references.Where(name => name.StartsWith("OpenWarfareRTS.", StringComparison.Ordinal) && name != "OpenWarfareRTS.Core").ToArray();
            Check(other.Length == 0, "Navigation references an unexpected OpenWarfare RTS assembly: " + string.Join(", ", other));
        });

        test("Navigation module: profile map no longer depends on UnitDefinition", () =>
        {
            var parameters = typeof(NavigationProfiles).GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => parameter.ParameterType)
                .ToArray();
            Check(parameters.All(type => type != typeof(UnitDefinition)), "Navigation profile construction must not accept UnitDefinition.");
        });
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
}
