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
        var connectivity = eventStore.ConnectivitySettings;
        if (connectivity.Address is { } address)
            return await ProbeAsync(new Uri(address, "/health/live"), cancellationToken);

        var scheme = !connectivity.Insecure && connectivity.GossipOverHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
        var endpoints = (connectivity.DnsGossipSeeds ?? [])
            .Select(seed => (Host: seed.Host, seed.Port))
            .Concat((connectivity.IpGossipSeeds ?? []).Select(seed => (Host: seed.Address.ToString(), seed.Port)));
        using var probeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = endpoints
            .Select(seed =>
                ProbeAsync(new UriBuilder(scheme, seed.Host, seed.Port, "/health/live").Uri, probeCancellation.Token)
            )
            .ToList();

        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending);
            pending.Remove(completed);
            if ((await completed).Status == HealthStatus.Healthy)
            {
                await probeCancellation.CancelAsync();
                return HealthCheckResult.Healthy();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return HealthCheckResult.Unhealthy("No EventStoreDB gossip seed passed its HTTP health check.");
    }

    private async Task<HealthCheckResult> ProbeAsync(Uri healthAddress, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(healthAddress, cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy($"EventStoreDB returned HTTP {(int)response.StatusCode}.");
        }
        catch (HttpRequestException)
        {
            return HealthCheckResult.Unhealthy("The EventStoreDB HTTP health endpoint could not be reached.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("The EventStoreDB HTTP health probe was canceled.");
        }
    }
}
