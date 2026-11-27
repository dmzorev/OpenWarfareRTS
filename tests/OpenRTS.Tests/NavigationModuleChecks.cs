using System.Reflection;
using OpenRTS.Core;
using OpenRTS.Core.Navigation;

internal static class NavigationModuleChecks
{
    public static void Run(Action<string, Action> test)
    {
        test("Navigation module: depends on Core and the runtime only", () =>
        {
            var references = typeof(WeightedNavigator).Assembly.GetReferencedAssemblies()
                .Select(reference => reference.Name ?? "")
                .ToArray();
            Check(references.Contains("OpenRTS.Core"), "Navigation must reference OpenRTS.Core.");
            string[] forbidden = ["OpenRTS.Gameplay", "OpenRTS.Content", "OpenRTS.AI", "OpenRTS.Network", "OpenRTS.Godot"];
            Check(!references.Any(forbidden.Contains), "Navigation references a gameplay-level assembly: " + string.Join(", ", references.Intersect(forbidden)));
            var other = references.Where(name => name.StartsWith("OpenRTS.", StringComparison.Ordinal) && name != "OpenRTS.Core").ToArray();
            Check(other.Length == 0, "Navigation references an unexpected OpenRTS assembly: " + string.Join(", ", other));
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
