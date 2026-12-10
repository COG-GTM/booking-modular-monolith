using BuildingBlocks.HealthCheck;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Flight.Unit.Test.Common;

public class HealthCheckTests
{
    [Fact]
    public void RegistersRabbitMqCheckWithOnlyAnAspireConnectionString()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://localhost:5672" })
            .Build();
        var services = new ServiceCollection();
        services.AddCustomHealthCheck(configuration);

        using var provider = services.BuildServiceProvider();
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        Assert.Contains(registrations, check => check.Name == "rabbitmq");
    }

    [Fact]
    public async Task ServiceWithoutInfrastructureRegistersOneHealthySelfCheck()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCustomHealthCheck(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        var checks = provider.GetRequiredService<HealthCheckService>();

        var report = await checks.CheckHealthAsync();

        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Equal("self", Assert.Single(report.Entries).Key);
    }
}
