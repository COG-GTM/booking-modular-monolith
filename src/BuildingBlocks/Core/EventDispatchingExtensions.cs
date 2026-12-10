using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Core;

public static class EventDispatchingExtensions
{
    public static IServiceCollection AddEventDispatching(this IServiceCollection services)
    {
        services.TryAddScoped<IEventDispatcher, EventDispatcher>();
        return services;
    }

    public static IServiceCollection AddModuleEventDispatcher<TModule, TEventMapper>(this IServiceCollection services)
        where TEventMapper : class, IEventMapper
    {
        services.TryAddScoped<TEventMapper>();
        services.TryAddScoped<IEventDispatcher<TModule>>(sp => new EventDispatcher<TModule>(
            sp.GetRequiredService<TEventMapper>(),
            sp.GetRequiredService<ILogger<EventDispatcher<TModule>>>(),
            sp.GetService<IEventDelivery<TModule>>(),
            sp.GetService<IEventHeaders>()
        ));
        services.TryAddScoped<IEventDispatcher>(sp => sp.GetRequiredService<IEventDispatcher<TModule>>());
        return services;
    }
}
