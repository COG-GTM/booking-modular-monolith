using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Api.Extensions;
using Booking.Extensions.Infrastructure;
using Flight;
using Flight.Extensions.Infrastructure;
using Grpc.AspNetCore.HealthChecks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Passenger.Extensions.Infrastructure;
using Xunit;

namespace Integration.Test.Messaging;

public class ApiGrpcHealthRegistrationTests
{
    [Fact]
    public async Task Provider_registrations_do_not_include_booking_upstreams_in_the_unnamed_probe()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "test" });
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["AppOptions:Name"] = "Booking-Modular-Monolith",
                ["Jwt:Authority"] = "https://localhost:3000",
                ["Jwt:Audience"] = "booking-modular-monolith",
            }
        );
        builder.AddSharedInfrastructure();
        builder.AddFlightModules();
        builder.AddPassengerModules();
        builder.Services.AddGrpcClients();
        await using var provider = builder.Services.BuildServiceProvider();

        var mappings = provider.GetRequiredService<IOptions<GrpcHealthChecksOptions>>().Value.Services;
        var unnamed = mappings.Single(mapping => mapping.Name.Length == 0).HealthCheckPredicate;
        var flight = FlightReflection.Descriptor.Services[0].FullName;
        Assert.False(unnamed(new HealthCheckMapContext("booking-grpc-upstreams", ["booking-ready"])));
        Assert.True(unnamed(new HealthCheckMapContext("flight-grpc-mongo", [flight])));
        Assert.Contains(mappings, mapping => mapping.Name == flight);

        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        string[] readinessChecks =
            ["booking-grpc-upstreams", "flight-grpc-mongo", "flight-grpc-postgres", "passenger-grpc-mongo"];
        foreach (var name in readinessChecks)
        {
            Assert.Contains("ready", registrations.Single(check => check.Name == name).Tags);
        }
    }
}
