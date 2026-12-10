using BuildingBlocks.HealthCheck;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Flight.Unit.Test.Common;

public class ConfiguredDependencyHealthCheckTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegistersOnlyConfiguredDependencyChecksWhenEnabled(bool enabled)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["HealthOptions:Enabled"] = enabled.ToString(),
                    ["PostgresOptions:ConnectionStrings:Flight"] = "Host=localhost;Database=flight",
                    ["PostgresOptions:ConnectionStrings:Passenger"] = " ",
                    ["MongoOptions:ConnectionString"] = "mongodb://localhost:27017/flight",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCustomHealthCheck(configuration);
        using var provider = services.BuildServiceProvider();

        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        string[] expected = enabled ? ["MongoDB-Health", "Postgres-Flight-Health", "self"] : ["self"];

        Assert.Equal(expected, registrations.Select(check => check.Name).Order(StringComparer.Ordinal));
        Assert.Contains("live", Assert.Single(registrations, check => check.Name == "self").Tags);
    }
}
