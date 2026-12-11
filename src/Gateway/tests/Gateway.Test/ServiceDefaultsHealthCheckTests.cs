using System.Net;
using BuildingBlocks.HealthCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Gateway.Test;

public sealed class ServiceDefaultsHealthCheckTests
{
    [Fact]
    public async Task HealthProbesAreMappedInProductionAndIsolateReadyChecksFromLiveness()
    {
        var builder = CreateBuilder(Environments.Production);
        builder.AddServiceDefaults();
        builder
            .Services.AddHealthChecks()
            .AddCheck("dependency", () => HealthCheckResult.Unhealthy("down"), tags: ["ready"]);

        await using var app = builder.Build();
        app.UseServiceDefaults();
        await app.StartAsync();
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task UseServiceDefaultsCanIncludeReadinessChecksInLegacyHealthEndpoint()
    {
        var builder = CreateBuilder(Environments.Production);
        builder.AddServiceDefaults();
        builder
            .Services.AddHealthChecks()
            .AddCheck("dependency", () => HealthCheckResult.Unhealthy("down"), tags: ["ready"]);

        await using var app = builder.Build();
        app.UseServiceDefaults(includeReadinessInLegacyHealth: true);
        await app.StartAsync();
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task UseServiceDefaultsWithMapReadinessFalseLeavesReadyEndpointUnmapped()
    {
        var builder = CreateBuilder(Environments.Production);
        builder.AddServiceDefaults();

        await using var app = builder.Build();
        app.UseServiceDefaults(mapReadiness: false);
        await app.StartAsync();
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task UseCustomHealthCheckIsNoOpWhenHealthCheckServiceIsNotRegistered()
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Production }
        );
        builder.WebHost.UseTestServer();

        await using var app = builder.Build();
        app.UseCustomHealthCheck();
        await app.StartAsync();
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/health/live")).StatusCode);
    }

    private static WebApplicationBuilder CreateBuilder(string environmentName)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environmentName });
        builder.WebHost.UseTestServer();
        builder.Configuration["HealthOptions:Enabled"] = "false";
        builder.Configuration["ObservabilityOptions:InstrumentationName"] = "health_check_test";
        builder.Configuration["ObservabilityOptions:UsePrometheusExporter"] = "false";
        builder.Configuration["ObservabilityOptions:UseOTLPExporter"] = "false";
        builder.Configuration["ObservabilityOptions:UseAspireOTLPExporter"] = "false";
        return builder;
    }
}
