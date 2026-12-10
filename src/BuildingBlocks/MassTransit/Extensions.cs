using System.Reflection;
using BuildingBlocks.Web;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BuildingBlocks.MassTransit;

using Exception;

public static class Extensions
{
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
    )
    {
        services.AddValidateOptions<RabbitMqOptions>();

        var enabledAssemblies = FilterEnabledModuleAssemblies(configuration, assembly);

        if (env.IsEnvironment("test"))
        {
            services.AddMassTransitTestHarness(configure =>
            {
                SetupMasstransitConfigurations(services, configure, transportType, enabledAssemblies);
            });
        }
        else
        {
            services.AddMassTransit(configure =>
            {
                SetupMasstransitConfigurations(services, configure, transportType, enabledAssemblies);
            });
        }

        return services;
    }

    private static Assembly[] FilterEnabledModuleAssemblies(IConfiguration? configuration, Assembly[] assemblies)
    {
        if (configuration is null)
        {
            return assemblies;
        }

        return assemblies
            .Where(asm =>
            {
                var moduleName = asm.GetName().Name;
                if (string.IsNullOrWhiteSpace(moduleName))
                {
                    return true;
                }

                return configuration.GetValue<bool?>($"Modules:{moduleName}:BackgroundProcessingEnabled") ?? true;
            })
            .ToArray();
    }

    private static void SetupMasstransitConfigurations(
        IServiceCollection services,
        IBusRegistrationConfigurator configure,
        TransportType transportType,
        params Assembly[] assembly
    )
    {
        if (assembly.Length > 0)
        {
            configure.AddConsumers(assembly);
            configure.AddSagaStateMachines(assembly);
            configure.AddSagas(assembly);
            configure.AddActivities(assembly);
        }

        switch (transportType)
        {
            case TransportType.RabbitMq:
                configure.UsingRabbitMq(
                    (context, configurator) =>
                    {
                        var configuration = context.GetRequiredService<IConfiguration>();

                        var aspireConnectionString = configuration.GetConnectionString("rabbitmq");

                        if (!string.IsNullOrEmpty(aspireConnectionString))
                        {
                            configurator.Host(new Uri(aspireConnectionString));
                        }
                        else
                        {
                            var rabbitMqOptions = services.GetOptions<RabbitMqOptions>(nameof(RabbitMqOptions));

                            ArgumentNullException.ThrowIfNull(rabbitMqOptions);

                            configurator.Host(
                                rabbitMqOptions?.HostName,
                                rabbitMqOptions?.Port ?? 5672,
                                "/",
                                h =>
                                {
                                    h.Username(rabbitMqOptions.UserName);
                                    h.Password(rabbitMqOptions.Password);
                                }
                            );
                        }

                        configurator.ConfigureEndpoints(context);

                        configurator.UseMessageRetry(AddRetryConfiguration);
                    }
                );

                break;
            case TransportType.InMemory:
                configure.UsingInMemory(
                    (context, configurator) =>
                    {
                        configurator.ConfigureEndpoints(context);
                        configurator.UseMessageRetry(AddRetryConfiguration);
                    }
                );

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(transportType), transportType, message: null);
        }
    }

    private static void AddRetryConfiguration(IRetryConfigurator retryConfigurator)
    {
        retryConfigurator
            .Exponential(3, TimeSpan.FromMilliseconds(200), TimeSpan.FromMinutes(120), TimeSpan.FromMilliseconds(200))
            .Ignore<ValidationException>(); // don't retry if we have invalid data and message goes to _error queue masstransit
    }
}
