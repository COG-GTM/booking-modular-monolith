using BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using RabbitMQ.Client;

namespace BuildingBlocks.HealthCheck;

public static class Extensions
{
    private const string HealthEndpointPath = "/health";
    private const string AlivenessEndpointPath = "/alive";
    private const string RabbitMqFactoryKey = "rabbitmq-health";

    public static IServiceCollection AddCustomHealthCheck(this IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        return services.AddCustomHealthCheck(
            provider.GetService<IConfiguration>() ?? new ConfigurationBuilder().Build()
        );
    }

    public static IServiceCollection AddCustomHealthCheck(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var healthOptions = configuration.GetOptions<HealthOptions>(nameof(HealthOptions));
        var healthChecksBuilder = services
            .AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);

        if (healthOptions.Enabled)
        {
            var appOptions = configuration.GetOptions<AppOptions>(nameof(AppOptions));
            var postgresConnectionString = configuration["PostgresOptions:ConnectionString"];
            var eventStoreConnectionString = configuration["EventStoreOptions:ConnectionString"];
            var mongoConnectionString = configuration["MongoOptions:ConnectionString"];
            var rabbitMq = configuration.GetSection("RabbitMqOptions");
            var rabbitMqConnectionString = configuration.GetConnectionString("rabbitmq");

            if (!string.IsNullOrEmpty(rabbitMqConnectionString) || !string.IsNullOrEmpty(rabbitMq["HostName"]))
            {
                services.AddKeyedSingleton<IConnectionFactory>(
                    RabbitMqFactoryKey,
                    (_, _) =>
                    {
                        var factory = new ConnectionFactory { AutomaticRecoveryEnabled = false };
                        if (!string.IsNullOrEmpty(rabbitMqConnectionString))
                        {
                            factory.Uri = new Uri(rabbitMqConnectionString);
                        }
                        else
                        {
                            factory.HostName = rabbitMq["HostName"]!;
                            factory.Port = rabbitMq.GetValue<ushort?>("Port") ?? 5672;
                            factory.VirtualHost = rabbitMq["VirtualHost"] is { Length: > 0 } virtualHost
                                ? virtualHost
                                : "/";
                            factory.UserName = rabbitMq["UserName"] ?? factory.UserName;
                            factory.Password = rabbitMq["Password"] ?? factory.Password;
                        }

                        return factory;
                    }
                );
                services.AddSingleton(sp => new RabbitMqHealthConnection(
                    sp.GetRequiredKeyedService<IConnectionFactory>(RabbitMqFactoryKey)
                ));
                healthChecksBuilder.AddRabbitMQ(sp =>
                    sp.GetRequiredService<RabbitMqHealthConnection>().GetConnectionAsync()
                );
            }

            if (!string.IsNullOrEmpty(mongoConnectionString))
            {
                healthChecksBuilder.AddMongoDb(
                    clientFactory: _ => new MongoClient(mongoConnectionString),
                    name: "MongoDB-Health",
                    failureStatus: HealthStatus.Unhealthy,
                    timeout: TimeSpan.FromSeconds(10)
                );
            }

            if (!string.IsNullOrEmpty(postgresConnectionString))
                healthChecksBuilder.AddNpgSql(postgresConnectionString, name: "Postgres-Health");

            foreach (var database in configuration.GetSection("PostgresOptions:ConnectionStrings").GetChildren())
            {
                if (!string.IsNullOrWhiteSpace(database.Value))
                {
                    healthChecksBuilder.AddNpgSql(database.Value, name: $"Postgres-{database.Key}-Health");
                }
            }

            if (!string.IsNullOrEmpty(eventStoreConnectionString))
                healthChecksBuilder.AddEventStore(eventStoreConnectionString);

            services
                .AddHealthChecksUI(setup =>
                {
                    setup.SetEvaluationTimeInSeconds(60); // time in seconds between check
                    setup.AddHealthCheckEndpoint($"Self Check - {appOptions.Name}", HealthEndpointPath);
                })
                .AddInMemoryStorage();
            services.AddSingleton(new HealthDashboardRegistration());
        }

        return services;
    }

    public static WebApplication UseCustomHealthCheck(
        this WebApplication app,
        bool mapReadiness = true,
        bool includeReadinessInLegacyHealth = false
    )
    {
        if (app.Services.GetService<HealthCheckService>() is null)
            return app;

        app.MapHealthChecks(
            HealthEndpointPath,
            new HealthCheckOptions
            {
                Predicate = check => includeReadinessInLegacyHealth || !check.Tags.Contains("ready"),
            }
        );
        var live = new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") };
        app.MapHealthChecks(AlivenessEndpointPath, live);
        app.MapHealthChecks("/health/live", live);

        if (mapReadiness)
            app.MapHealthChecks("/health/ready");

        if (app.Services.GetService<HealthDashboardRegistration>() is not null)
            app.MapHealthChecksUI(options => options.UIPath = "/health-ui");

        return app;
    }

    private sealed class HealthDashboardRegistration { }
}
