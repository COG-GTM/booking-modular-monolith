using System.Reflection;
using BuildingBlocks.Core.Event;
using BuildingBlocks.Web;
using MassTransit;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BuildingBlocks.MassTransit;

using Exception;

public static class Extensions
{
    /// <summary>
    /// Registers MassTransit with the transport selected by <c>MassTransitOptions:Transport</c>
    /// (RabbitMq by default, InMemory for in-process tests).
    /// </summary>
    public static IServiceCollection AddCustomMassTransit(
        this IServiceCollection services,
        IWebHostEnvironment env,
        IConfiguration configuration,
        params MessagingModule[] modules
    ) => services.AddCustomMassTransit(env, configuration, consumeFilter: null, modules);

    public static IServiceCollection AddCustomMassTransit(
        this IServiceCollection services,
        IWebHostEnvironment env,
        IConfiguration configuration,
        Type? consumeFilter,
        params MessagingModule[] modules
    )
    {
        var transportType =
            configuration.GetSection(nameof(MassTransitOptions)).Get<MassTransitOptions>()?.Transport
            ?? TransportType.RabbitMq;

        return services.AddCustomMassTransit(env, configuration, transportType, consumeFilter, modules);
    }

    /// <summary>
    /// Registers each assembly as its own module, named after the assembly.
    /// </summary>
    public static IServiceCollection AddCustomMassTransit(
        this IServiceCollection services,
        IWebHostEnvironment env,
        TransportType transportType,
        params Assembly[] assembly
    ) => services.AddCustomMassTransit(env, transportType, configuration: null, assembly);

    public static IServiceCollection AddCustomMassTransit(
        this IServiceCollection services,
        IWebHostEnvironment env,
        TransportType transportType,
        IConfiguration? configuration,
        params Assembly[] assembly
    ) =>
        services.AddCustomMassTransit(
            env,
            configuration ?? new ConfigurationBuilder().Build(),
            transportType,
            assembly
                .Where(a => !string.IsNullOrWhiteSpace(a.GetName().Name))
                .Select(a => new MessagingModule(a.GetName().Name!, a))
                .ToArray()
        );

    public static IServiceCollection AddCustomMassTransit(
        this IServiceCollection services,
        IWebHostEnvironment env,
        IConfiguration configuration,
        TransportType transportType,
        params MessagingModule[] modules
    ) => services.AddCustomMassTransit(env, configuration, transportType, consumeFilter: null, modules);

    public static IServiceCollection AddCustomMassTransit(
        this IServiceCollection services,
        IWebHostEnvironment env,
        IConfiguration configuration,
        TransportType transportType,
        Type? consumeFilter,
        params MessagingModule[] modules
    )
    {
        services.AddValidateOptions<RabbitMqOptions>();
        services.AddValidateOptions<MassTransitOptions>();

        services.AddSingleton(new InboxStores(modules, configuration));

        if (env.IsEnvironment("test"))
        {
            services.AddMassTransitTestHarness(configure =>
                SetupMasstransitConfigurations(configure, configuration, transportType, consumeFilter, modules)
            );
        }
        else
        {
            services.AddMassTransit(configure =>
                SetupMasstransitConfigurations(configure, configuration, transportType, consumeFilter, modules)
            );

            // Endpoints (queues + bindings) must exist before the outbox poller publishes, or RabbitMQ drops the events.
            services.AddOptions<MassTransitHostOptions>().Configure(options => options.WaitUntilStarted = true);
        }

        return services;
    }

    private static void SetupMasstransitConfigurations(
        IBusRegistrationConfigurator configure,
        IConfiguration configuration,
        TransportType transportType,
        Type? consumeFilter,
        MessagingModule[] modules
    )
    {
        configure.SetKebabCaseEndpointNameFormatter();

        foreach (var module in modules)
        {
            // Modules:<Module>:BackgroundProcessingEnabled=false leaves the module's queues to the host that owns it.
            if (!module.IsBackgroundProcessingEnabled(configuration))
            {
                continue;
            }

            foreach (var consumerType in module.GetConsumerTypes())
            {
                configure.AddConsumer(consumerType).Endpoint(e => e.Name = module.GetEndpointName(consumerType));
            }
        }

        switch (transportType)
        {
            case TransportType.RabbitMq:
                configure.UsingRabbitMq(
                    (context, configurator) =>
                    {
                        var aspireConnectionString =
                            configuration.GetConnectionString("rabbitmq")
                            ?? context.GetService<IConfiguration>()?.GetConnectionString("rabbitmq");

                        if (!string.IsNullOrEmpty(aspireConnectionString))
                        {
                            configurator.Host(new Uri(aspireConnectionString));
                        }
                        else
                        {
                            var rabbitMqOptions = context.GetRequiredService<RabbitMqOptions>();

                            ArgumentException.ThrowIfNullOrEmpty(
                                rabbitMqOptions.HostName,
                                nameof(RabbitMqOptions.HostName)
                            );

                            configurator.Host(
                                rabbitMqOptions.HostName,
                                rabbitMqOptions.Port ?? 5672,
                                string.IsNullOrEmpty(rabbitMqOptions.VirtualHost) ? "/" : rabbitMqOptions.VirtualHost,
                                h =>
                                {
                                    h.Username(rabbitMqOptions.UserName);
                                    h.Password(rabbitMqOptions.Password);
                                }
                            );
                        }

                        ConfigureBus(context, configurator, consumeFilter);
                    }
                );

                break;
            case TransportType.InMemory:
                configure.UsingInMemory((context, configurator) => ConfigureBus(context, configurator, consumeFilter));

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(transportType), transportType, message: null);
        }
    }

    private static void ConfigureBus<TEndpointConfigurator>(
        IBusRegistrationContext context,
        IBusFactoryConfigurator<TEndpointConfigurator> configurator,
        Type? consumeFilter
    )
        where TEndpointConfigurator : IReceiveEndpointConfigurator
    {
        // Base interfaces are not routable contracts; publish only to the concrete event exchanges.
        configurator.Publish<IEvent>(p => p.Exclude = true);
        configurator.Publish<INotification>(p => p.Exclude = true);

        // Retry wraps the inbox filter so every attempt is deduplicated against the inbox.
        configurator.UseMessageRetry(AddRetryConfiguration);
        if (consumeFilter is not null)
            configurator.UseConsumeFilter(consumeFilter, context);

        configurator.ConfigureEndpoints(context);
    }

    private static void AddRetryConfiguration(IRetryConfigurator retryConfigurator)
    {
        retryConfigurator
            .Exponential(3, TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(120), TimeSpan.FromMilliseconds(200))
            .Ignore<ValidationException>(); // don't retry if we have invalid data and message goes to _error queue masstransit
    }
}
