using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildingBlocks.Core;

public static class EventDispatchingExtensions
{
    public static IServiceCollection AddEventDispatching(this IServiceCollection services)
    {
        services.TryAddScoped<IEventDispatcher, EventDispatcher>();
        return services;
    }
}
