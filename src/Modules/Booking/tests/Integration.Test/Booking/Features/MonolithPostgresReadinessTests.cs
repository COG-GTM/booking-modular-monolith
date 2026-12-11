using Api.Extensions;
using BuildingBlocks.TestBase;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Testcontainers.PostgreSql;
using Xunit;

namespace Integration.Test.Booking.Features;

public class MonolithPostgresReadinessTests
{
    [Fact]
    public async Task Postgres_readiness_checks_use_host_connection_strings_overridden_after_registration()
    {
        await using var postgres = new PostgreSqlBuilder()
            .WithImage(TestContainers.PostgresContainerConfiguration.ImageName)
            .Build();
        await postgres.StartAsync();

        var databaseProbes = new Dictionary<string, string>
        {
            ["identity-postgres"] = "ConnectionStrings:identity",
            ["passenger-postgres"] = "PostgresOptions:ConnectionStrings:Passenger",
            ["booking-outbox"] = "ConnectionStrings:booking-persist-message",
        };
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["AppOptions:Name"] = "Booking";
        builder.Configuration["HealthOptions:Enabled"] = "false";
        builder.Configuration["MassTransitOptions:Transport"] = "InMemory";
        foreach (var configKey in databaseProbes.Values)
            builder.Configuration[configKey] = "Host=127.0.0.1;Port=1;Database=booking;Username=booking";
        builder.AddSharedInfrastructure();

        var connectionString = postgres.GetConnectionString();
        var overrides = databaseProbes.Values.ToDictionary(key => key, _ => (string?)connectionString);
        builder.Configuration.AddInMemoryCollection(overrides);

        await using var app = builder.Build();
        var healthChecks = app.Services.GetRequiredService<HealthCheckService>();
        var report = await healthChecks.CheckHealthAsync(check => databaseProbes.ContainsKey(check.Name));

        foreach (var checkName in databaseProbes.Keys)
        {
            var registered = report.Entries.TryGetValue(checkName, out var entry);
            Assert.True(registered, $"Missing readiness check: {checkName}");
            Assert.True(entry.Status == HealthStatus.Healthy, $"{checkName}: {entry.Status}. {entry.Exception}");
        }
    }
}
