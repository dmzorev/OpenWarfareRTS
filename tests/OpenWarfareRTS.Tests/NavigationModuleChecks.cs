using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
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

        test("Navigation module: Gameplay has no friend access", () =>
        {
            var navigation = typeof(NavigationMap).Assembly;
            string gameplay = typeof(SimulationWorld).Assembly.GetName().Name!;
            var friends = navigation.GetCustomAttributes<System.Runtime.CompilerServices.InternalsVisibleToAttribute>();
            Check(!friends.Any(friend => string.Equals(new AssemblyName(friend.AssemblyName).Name, gameplay, StringComparison.OrdinalIgnoreCase)),
                "Gameplay must use public navigation contracts.");
            foreach (string type in new[] { "Ground.NavigationAgentState", "Ground.NavigationRoute", "Routing.TerrainRoutePlanner", "Ground.GroupDestinations" })
                Check(!navigation.GetType($"OpenWarfareRTS.Core.Navigation.{type}", throwOnError: true)!.IsVisible,
                    $"{type} must stay internal to Navigation.");
            Check(typeof(MotionIndex).GetNestedType("BodyToken", BindingFlags.Public) is null, "Motion index tokens must stay internal.");
        });

        test("Navigation module: Gameplay calls the movement API without low-level route algorithms", () =>
        {
            using var stream = File.OpenRead(typeof(SimulationWorld).Assembly.Location);
            using var image = new PEReader(stream);
            var metadata = image.GetMetadataReader();
            var algorithmTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                "LocalMotionSearch", "RouteRequest", "RouteGeometry", "NavigationRoute",
                "WeightedNavigator", "GridNavigator", "DestinationResolver", "SharedRouteTree",
                "CoarseCorridorSearch", "TerrainCost", "TerrainRoutePlanner", "NavigationAgentState", "GroupDestinations"
            };
            var leaked = metadata.TypeReferences.Select(metadata.GetTypeReference)
                .Where(type => metadata.GetString(type.Namespace).StartsWith("OpenWarfareRTS.Core.Navigation", StringComparison.Ordinal))
                .Select(type => metadata.GetString(type.Name)).Where(algorithmTypes.Contains).ToArray();
            Check(leaked.Length == 0, "Gameplay calls low-level movement algorithms: " + string.Join(", ", leaked));
        });

        test("Navigation module: a live map owns its profile mapping", () =>
        {
            var grid = new NavigationGrid(4, 4);
            Locomotor[] locomotors = [Locomotor.Default];
            int[] byType = [0];
            var map = new NavigationMap(grid, new(locomotors, byType, useClearance: false, useWeighted: true));
            byType[0] = -1;
            locomotors[0] = new("different", [new(true, false, 1024, 1024)]);
            Check(map.CanStop(0, Locomotor.Default, new(1536, 1536)), "A caller changed the live profile mapping.");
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
