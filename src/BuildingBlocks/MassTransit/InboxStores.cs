using Microsoft.Extensions.Configuration;

namespace BuildingBlocks.MassTransit;

/// <summary>Maps each module receive endpoint to the module store that keeps its inbox.</summary>
public sealed class InboxStores
{
    private readonly Dictionary<string, Type> _storeTypes = new(StringComparer.Ordinal);

    public InboxStores(IEnumerable<MessagingModule> modules, IConfiguration configuration)
    {
        foreach (var module in modules)
        {
            if (module.StoreType is null || !module.IsBackgroundProcessingEnabled(configuration))
                continue;

            foreach (var consumerType in module.GetConsumerTypes())
                _storeTypes[module.GetEndpointName(consumerType)] = module.StoreType;
        }
    }

    public Type? Find(Uri? inputAddress) => _storeTypes.GetValueOrDefault(GetEndpointName(inputAddress));

    public static string GetEndpointName(Uri? inputAddress) =>
        inputAddress?.Segments.LastOrDefault()?.Trim('/') ?? string.Empty;
}
