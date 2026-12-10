using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Core;

public static class EventDispatchingExtensions
{
    public static IServiceCollection AddEventDispatching(this IServiceCollection services)
    {
        services.TryAddScoped<IEventDispatcher>(sp =>
        {
            var modules = sp.GetServices<IModuleDispatchRegistration>().ToArray();
            return new EventDispatcher(
                sp.GetServices<IEventMapper>().Concat(modules.Select(module => module.GetMapper(sp))),
                sp.GetRequiredService<ILogger<EventDispatcher>>(),
                sp.GetService<IEventDelivery>() ?? (modules.Length == 1 ? modules[0].GetDelivery(sp) : null),
                sp.GetService<IEventHeaders>()
            );
        });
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
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IModuleDispatchRegistration, ModuleDispatchRegistration<TModule, TEventMapper>>()
        );
        return services.AddEventDispatching();
    }

    private interface IModuleDispatchRegistration
    {
        IEventMapper GetMapper(IServiceProvider services);
        IEventDelivery? GetDelivery(IServiceProvider services);
    }

    private sealed class ModuleDispatchRegistration<TModule, TEventMapper> : IModuleDispatchRegistration
        where TEventMapper : class, IEventMapper
    {
        public IEventMapper GetMapper(IServiceProvider services) => services.GetRequiredService<TEventMapper>();
        public IEventDelivery? GetDelivery(IServiceProvider services) => services.GetService<IEventDelivery<TModule>>();
    }
}
