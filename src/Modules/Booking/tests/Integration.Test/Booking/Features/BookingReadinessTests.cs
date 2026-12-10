using System.Net;
using Booking.Extensions.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Integration.Test.Booking.Features;

public class BookingReadinessTests
{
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
