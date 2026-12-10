using EventStore.Client;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Booking.Extensions.Infrastructure;

internal sealed class EventStoreHttpHealthCheck(HttpClient client, EventStoreClientSettings eventStore) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    )
    {
        var address = eventStore.ConnectivitySettings.Address;
        if (address is null)
            return HealthCheckResult.Unhealthy("EventStoreDB readiness requires a direct node connection.");

        var healthAddress = new Uri(address, "/health/live");
        using var response = await client.GetAsync(healthAddress, cancellationToken);
        return response.IsSuccessStatusCode
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"EventStoreDB returned HTTP {(int)response.StatusCode}.");
    }
}
