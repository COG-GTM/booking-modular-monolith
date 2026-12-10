using System.Reflection;
using Humanizer;
using MassTransit;
using Microsoft.Extensions.Configuration;

namespace BuildingBlocks.MassTransit;

/// <summary>
/// A module whose MassTransit consumers are bound to their own receive endpoints, named
/// "{module}-{consumer}" so the queue keeps its name when the module moves to its own host.
/// </summary>
public sealed record MessagingModule(string Name, params Assembly[] Assemblies)
{
    public string EndpointPrefix => Name.Kebaberize();

    public bool IsBackgroundProcessingEnabled(IConfiguration configuration) =>
        configuration.GetValue($"Modules:{Name}:BackgroundProcessingEnabled", true);

    public IReadOnlyList<Type> GetConsumerTypes() =>
        Assemblies
            .Distinct()
            .SelectMany(a => a.GetTypes())
            .Where(t =>
                t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }
                && t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IConsumer<>))
            )
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

    public string GetEndpointName(Type consumerType)
    {
        var consumerName = consumerType.Name;

        if (consumerName.EndsWith("Consumer", StringComparison.Ordinal) && consumerName.Length > "Consumer".Length)
        {
            consumerName = consumerName[..^"Consumer".Length];
        }

        return $"{EndpointPrefix}-{KebabCaseEndpointNameFormatter.Instance.SanitizeName(consumerName)}";
    }
}
