using BuildingBlocks.HealthCheck;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Flight.Unit.Test.Common;

public class HealthCheckTests
{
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
