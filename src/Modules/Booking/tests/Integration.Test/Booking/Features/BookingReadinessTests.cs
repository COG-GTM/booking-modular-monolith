using System.Net;
using Api.Extensions;
using Booking.Extensions.Infrastructure;
using Grpc.Health.V1;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Integration.Test.Booking.Features;

public class BookingReadinessTests
{
    [Theory]
    [InlineData("ConnectionStrings:identity", "identity-postgres", false)]
    [InlineData("PostgresOptions:ConnectionStrings:Passenger", "passenger-postgres", false)]
    [InlineData("ConnectionStrings:booking-persist-message", "booking-outbox", true)]
    [InlineData("ConnectionStrings:booking-mongo", "booking-mongo", true)]
    public async Task Monolith_database_checks_are_used_by_readiness_but_not_liveness(
        string configKey,
        string checkName,
        bool bookingReadinessOnly
    )
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["AppOptions:Name"] = "Booking";
        builder.Configuration["HealthOptions:Enabled"] = "false";
        builder.Configuration["MassTransitOptions:Transport"] = "InMemory";
        builder.Configuration[configKey] =
            checkName == "booking-mongo"
                ? "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=100"
                : "Host=127.0.0.1;Port=1;Database=booking;Username=booking";
        builder.AddSharedInfrastructure();
        builder.Services.PostConfigure<HealthCheckServiceOptions>(options =>
        {
            foreach (
                var check in options
                    .Registrations.Where(check => check.Name != checkName && check.Name != "self")
                    .ToArray()
            )
                options.Registrations.Remove(check);
        });

        await using var app = builder.Build();
        app.UserSharedInfrastructure();
        app.UseBookingModules(includeHostReadiness: true);
        app.MapGrpcHealthChecksService();
        await app.StartAsync();

        var options = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>();
        var check = Assert.Single(options.Value.Registrations, registration => registration.Name == checkName);
        Assert.Contains("ready", check.Tags);
        using var client = app.GetTestClient();
        using var readiness = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, readiness.StatusCode);
        using var liveness = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveness.StatusCode);

        using var channel = GrpcChannel.ForAddress(client.BaseAddress!, new GrpcChannelOptions { HttpClient = client });
        var health = new Health.HealthClient(channel);
        var response = await health.CheckAsync(new HealthCheckRequest());
        Assert.Equal(
            bookingReadinessOnly
                ? HealthCheckResponse.Types.ServingStatus.Serving
                : HealthCheckResponse.Types.ServingStatus.NotServing,
            response.Status
        );
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("esdb://eventstore.test:2114", null, true)]
    [InlineData(null, "esdb://eventstore.test:2114", true)]
    public async Task Booking_module_registers_EventStore_readiness_only_when_configured(
        string? connectionString,
        string? fallbackConnectionString,
        bool expected
    )
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["ConnectionStrings:eventstore"] = connectionString;
        builder.Configuration["EventStoreOptions:ConnectionString"] = fallbackConnectionString;
        builder.AddBookingModules();

        await using var app = builder.Build();
        var options = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>();
        var probes = options.Value.Registrations.Where(check => check.Name == "booking-eventstore");
        if (expected)
        {
            var probe = Assert.Single(probes);
            Assert.Contains("booking-ready", probe.Tags);
            Assert.Contains("ready", probe.Tags);
        }
        else
        {
            Assert.Empty(probes);
        }
    }

    [Theory]
    [InlineData("booking-ready", false, HttpStatusCode.ServiceUnavailable)]
    [InlineData("booking-ready", true, HttpStatusCode.ServiceUnavailable)]
    [InlineData("ready", false, HttpStatusCode.OK)]
    [InlineData("ready", true, HttpStatusCode.ServiceUnavailable)]
    [InlineData("live", false, HttpStatusCode.OK)]
    [InlineData("live", true, HttpStatusCode.OK)]
    public async Task Booking_readiness_only_includes_probes_for_the_selected_host(
        string failingProbeTag,
        bool includeHostReadiness,
        HttpStatusCode expectedStatus
    )
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder
            .Services.AddHealthChecks()
            .AddCheck("failing-dependency", () => HealthCheckResult.Unhealthy(), tags: [failingProbeTag]);
        await using var app = builder.Build();
        if (includeHostReadiness)
            app.UseBookingModules(includeHostReadiness: true);
        else
            app.UseBookingModules();
        await app.StartAsync();

        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(expectedStatus, response.StatusCode);
    }
}
