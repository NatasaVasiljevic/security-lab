using System.Reflection;
using Platform.Access.Contracts;

namespace Platform.Access.Tests;

[TestFixture]
[Property("RequirementId", "ACC-05")]
public class ArchitectureTests
{
    private static readonly Assembly AccessAssembly = typeof(IAccessDecision).Assembly;

    private static readonly string[] InnerNamespaces =
    [
        "Platform.Access.Contracts",
        "Platform.Access.Domain",
        "Platform.Access.Application",
    ];

    [Test]
    public void ACC05_InnerLayers_DoNotDependOnAspNetOrInfrastructure()
    {
        var offenders = new List<string>();

        foreach (var type in AccessAssembly.GetTypes().Where(IsInnerLayer))
        {
            foreach (var used in UsedTypes(type))
            {
                var ns = used.Namespace ?? string.Empty;
                if (ns.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) ||
                    ns.StartsWith("Platform.Access.Infrastructure", StringComparison.Ordinal) ||
                    ns.StartsWith("Platform.Access.Composition", StringComparison.Ordinal))
                {
                    offenders.Add($"{type.FullName} -> {used.FullName}");
                }
            }
        }

        Assert.That(offenders, Is.Empty, string.Join(Environment.NewLine, offenders));
    }

    [Test]
    [Property("RequirementId", "ACC-08")]
    public void ACC08_Middleware_DoesNotDependOnInfrastructureOrComposition()
    {
        var middlewareTypes = AccessAssembly.GetTypes()
    .Where(t => (t.Namespace ?? string.Empty)
        .StartsWith("Platform.Access.Middleware", StringComparison.Ordinal))
    .ToArray();

        Assert.That(middlewareTypes, Is.Not.Empty,
            "No types were found in Platform.Access.Middleware");

        var forbiddenNamespaces = new[]
        {
            "Platform.Access.Infrastructure",
            "Platform.Access.Composition"
        };

        var offenders = middlewareTypes
            .SelectMany(type => UsedTypes(type)
                .Where(used => forbiddenNamespaces.Any(ns =>
                    (used.Namespace ?? string.Empty).StartsWith(ns, StringComparison.Ordinal)))
                .Select(used => $"{type.FullName} -> {used.FullName}"))
            .ToArray();

        Assert.That(offenders, Is.Empty, string.Join(Environment.NewLine, offenders));
    }

    [Test]
    public void ACC05_ExactlyOneAccessDecisionContractExists()
    {
        var contracts = AccessAssembly.GetTypes().Where(t => t.IsInterface && t.Name == "IAccessDecision").ToArray();

        Assert.That(contracts.Length, Is.EqualTo(1));
        Assert.That(contracts[0].GetMethods().Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "DecideAsync" }));
    }

    private static bool IsInnerLayer(Type type) =>
        InnerNamespaces.Any(ns => (type.Namespace ?? string.Empty).StartsWith(ns, StringComparison.Ordinal));

    private static IEnumerable<Type> UsedTypes(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic |
                                 BindingFlags.Instance | BindingFlags.Static |
                                 BindingFlags.DeclaredOnly;

        var candidates = new List<Type>();

        if (type.BaseType is not null)
            candidates.Add(type.BaseType);

        candidates.AddRange(type.GetInterfaces());
        candidates.AddRange(type.GetFields(all).Select(f => f.FieldType));
        candidates.AddRange(type.GetProperties(all).Select(p => p.PropertyType));

        foreach (var constructor in type.GetConstructors(all))
            candidates.AddRange(constructor.GetParameters().Select(p => p.ParameterType));

        foreach (var method in type.GetMethods(all))
        {
            candidates.Add(method.ReturnType);
            candidates.AddRange(method.GetParameters().Select(p => p.ParameterType));
            candidates.AddRange(method.GetGenericArguments());
        }

        candidates.AddRange(type.GetGenericArguments());

        var visited = new HashSet<Type>();

        IEnumerable<Type> Expand(Type candidate)
        {
            if (!visited.Add(candidate))
                yield break;

            yield return candidate;

            if (candidate.HasElementType && candidate.GetElementType() is { } elementType)
            {
                foreach (var nested in Expand(elementType))
                    yield return nested;
            }

            if (candidate.IsGenericType)
            {
                foreach (var argument in candidate.GetGenericArguments())
                {
                    foreach (var nested in Expand(argument))
                        yield return nested;
                }
            }

            if (candidate.IsGenericParameter)
            {
                foreach (var constraint in candidate.GetGenericParameterConstraints())
                {
                    foreach (var nested in Expand(constraint))
                        yield return nested;
                }
            }
        }

        foreach (var candidate in candidates)
        {
            foreach (var nested in Expand(candidate))
                yield return nested;
        }
    }
}
