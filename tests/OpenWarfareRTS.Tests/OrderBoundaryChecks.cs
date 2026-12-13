using System.Reflection;
using OpenWarfareRTS.Core;

internal static class OrderBoundaryChecks
{
    internal static void Run(Action<string, Action> test)
    {
        test("Orders: handlers and systems take no concrete world dependencies", () =>
        {
            const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var context = typeof(OrderExecution);
            NavigationChecks.Check(!context.IsNested && context.IsByRefLike, "Execution must remain a standalone borrowed context");
            foreach (var type in context.Assembly.GetTypes().Where(t => t.Namespace == typeof(OrderHandler).Namespace))
            {
                var fields = type.GetFields(members).Select(field => field.FieldType);
                var methods = type.GetMethods(members);
                var parameters = methods.Cast<MethodBase>().Concat(type.GetConstructors(members))
                    .SelectMany(method => method.GetParameters()).Select(parameter => parameter.ParameterType);
                var dependencies = fields.Concat(parameters).Concat(methods.Select(method => method.ReturnType));
                NavigationChecks.Check(!dependencies.Any(ReferencesWorld), $"{type.FullName} depends on the concrete world");
            }

            static bool ReferencesWorld(Type type) => type == typeof(SimulationWorld) ||
                type.DeclaringType == typeof(SimulationWorld) || type.HasElementType && ReferencesWorld(type.GetElementType()!) ||
                type.IsGenericType && type.GetGenericArguments().Any(ReferencesWorld);
        });
    }
}
