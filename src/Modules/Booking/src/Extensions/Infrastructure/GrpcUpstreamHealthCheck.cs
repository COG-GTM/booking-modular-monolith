using Booking.Configuration;
using Flight;
using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Passenger;

namespace Booking.Extensions.Infrastructure;

internal sealed class GrpcUpstreamHealthCheck(GrpcClientFactory factory, IOptions<GrpcOptions> options) : IHealthCheck
{
    internal const string FlightClientName = "flight-health";
    internal const string PassengerClientName = "passenger-health";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    )
    {
        var deadline = DateTime.UtcNow + options.Value.HealthDeadline;
        var results = await Task.WhenAll(
            CheckAsync(FlightClientName, FlightReflection.Descriptor.Services[0].FullName, deadline, cancellationToken),
            CheckAsync(
                PassengerClientName,
                PassengerReflection.Descriptor.Services[0].FullName,
                deadline,
                cancellationToken
            )
        );

        return results.All(ready => ready)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"Upstream gRPC readiness: Flight={results[0]}, Passenger={results[1]}.");
    }

    private async Task<bool> CheckAsync(
        string name,
        string service,
        DateTime deadline,
        CancellationToken cancellationToken
    )
    {
        var client = factory.CreateClient<Health.HealthClient>(name);
        try
        {
            using var call = client.CheckAsync(
                new HealthCheckRequest { Service = service },
                deadline: deadline,
                cancellationToken: cancellationToken
            );
            var result = await call.ResponseAsync;
            return result.Status == HealthCheckResponse.Types.ServingStatus.Serving;
        }
        catch (RpcException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
