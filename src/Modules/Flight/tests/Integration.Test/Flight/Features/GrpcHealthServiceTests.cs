using Api;
using BuildingBlocks.TestBase;
using Flight;
using Flight.Data;
using Grpc.Health.V1;
using Passenger;
using Xunit;

namespace Integration.Test.Flight.Features;

public class GrpcHealthServiceTests(TestFixture<Program, FlightDbContext, FlightReadDbContext> fixture)
    : FlightIntegrationTestBase(fixture)
{
    [Fact]
    public async Task Monolith_reports_serving_for_flight_passenger_and_default_grpc_health_probes()
    {
        using var channel = Fixture.Channel;
        var client = new Health.HealthClient(channel);

        foreach (
            var service in new[]
            {
                FlightReflection.Descriptor.Services[0].FullName,
                PassengerReflection.Descriptor.Services[0].FullName,
                string.Empty,
            }
        )
        {
            using var call = client.CheckAsync(
                new HealthCheckRequest { Service = service },
                deadline: DateTime.UtcNow.AddSeconds(10)
            );
            Assert.Equal(HealthCheckResponse.Types.ServingStatus.Serving, (await call.ResponseAsync).Status);
        }
    }
}
