using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Booking.Host;

internal sealed class EventStoreHealthOptions
{
    public Uri? HealthAddress { get; set; }
}

internal sealed class EventStoreHttpHealthCheck(HttpClient client, IOptions<EventStoreHealthOptions> options)
    : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    )
    {
        var healthAddress = new Uri(options.Value.HealthAddress!, "/health/live");
        using var response = await client.GetAsync(healthAddress, cancellationToken);
        return response.IsSuccessStatusCode
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"EventStoreDB returned HTTP {(int)response.StatusCode}.");
    }
}
