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
            var registrations = sp.GetServices<IModuleDispatchRegistration>().ToArray();
            var first = registrations.FirstOrDefault();
            return new EventDispatcher(
                sp.GetServices<IEventMapper>().Concat(registrations.Select(registration => registration.GetMapper(sp))),
                sp.GetRequiredService<ILogger<EventDispatcher>>(),
                sp.GetService<IEventDelivery>()
                    ?? (first is not null && registrations.All(registration => registration.ModuleType == first.ModuleType)
                        ? first.GetDelivery(sp)
                        : null),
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
            sp.GetServices<IModuleDispatchRegistration>()
                .Where(registration => registration.ModuleType == typeof(TModule))
                .Select(registration => registration.GetMapper(sp)),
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
        Type ModuleType { get; }
        IEventMapper GetMapper(IServiceProvider services);
        IEventDelivery? GetDelivery(IServiceProvider services);
    }

    private sealed class ModuleDispatchRegistration<TModule, TEventMapper> : IModuleDispatchRegistration
        where TEventMapper : class, IEventMapper
    {
        public Type ModuleType => typeof(TModule);
        public IEventMapper GetMapper(IServiceProvider services) => services.GetRequiredService<TEventMapper>();
        public IEventDelivery? GetDelivery(IServiceProvider services) => services.GetService<IEventDelivery<TModule>>();
    }
}
