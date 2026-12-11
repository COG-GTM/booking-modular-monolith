using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Api;
using Api.Extensions;
using Booking;
using Booking.Data;
using BuildingBlocks.PersistMessageProcessor;
using Flight.Data;
using Identity.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Passenger.Data;
using Passenger.Identity.Consumers.RegisteringNewUser.V1;
using Xunit;

namespace Integration.Test.Messaging;

public class ApiModuleDecommissionTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void passenger_consumer_registration_follows_module_enablement(string? enabled, bool consumerRegistered)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "test" });
        var settings = new Dictionary<string, string?>
        {
            ["AppOptions:Name"] = "Booking-Modular-Monolith",
            ["Jwt:Authority"] = "https://localhost:3000",
            ["Jwt:Audience"] = "booking-modular-monolith",
            ["MassTransitOptions:Transport"] = "InMemory",
            ["Modules:Passenger:BackgroundProcessingEnabled"] = "true",
        };
        if (enabled is not null)
            settings["Modules:Passenger:Enabled"] = enabled;
        builder.Configuration.AddInMemoryCollection(settings);

        builder.AddSharedInfrastructure();

        Assert.Equal(
            consumerRegistered,
            builder.Services.Any(service => service.ServiceType == typeof(RegisterNewUserHandler))
        );
    }

    [Fact]
    public async Task api_host_without_modules_serves_shared_routes_but_not_module_endpoints()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("test");
            builder.UseSetting("MassTransitOptions:Transport", "InMemory");
            builder.UseSetting("Modules:Flight:Enabled", "false");
            builder.UseSetting("Modules:Identity:Enabled", "false");
            builder.UseSetting("Modules:Passenger:Enabled", "false");
            builder.UseSetting("Modules:Booking:Enabled", "false");
            builder.UseSetting(
                "ConnectionStrings:identity",
                "Host=127.0.0.1;Port=1;Database=identity;Username=identity"
            );
            builder.UseSetting(
                "ConnectionStrings:passenger",
                "Host=127.0.0.1;Port=1;Database=passenger;Username=passenger"
            );
            builder.UseSetting(
                "ConnectionStrings:booking-persist-message",
                "Host=127.0.0.1;Port=1;Database=booking;Username=booking"
            );
            builder.UseSetting("ConnectionStrings:booking-mongo", "mongodb://127.0.0.1:1");
        });
        using var client = factory.CreateClient();
        var services = factory.Services.GetRequiredService<IServiceProviderIsService>();
        Assert.False(services.IsService(typeof(FlightDbContext)));
        Assert.False(services.IsService(typeof(IdentityContext)));
        Assert.False(services.IsService(typeof(PassengerDbContext)));
        Assert.False(services.IsService(typeof(BookingReadDbContext)));
        Assert.False(services.IsService(typeof(PersistMessageDbContext<BookingRoot>)));
        var checks = factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        string[] moduleReadinessChecks =
        [
            "identity-postgres",
            "passenger-postgres",
            "booking-outbox",
            "booking-mongo",
            "booking-eventstore",
        ];
        Assert.DoesNotContain(checks, check => moduleReadinessChecks.Contains(check.Name));

        using var readiness = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);

        using var root = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);

        (HttpMethod Method, string Path)[] moduleRoutes =
        [
            (HttpMethod.Get, "/api/v1/flight/get-available-flights"),
            (HttpMethod.Post, "/api/v1/identity/register-user"),
            (HttpMethod.Get, "/.well-known/openid-configuration"),
            (HttpMethod.Get, "/api/v1/passenger/ab750d90-fa66-452e-b42b-53f38bbe9879"),
            (HttpMethod.Post, "/api/v1/booking"),
        ];
        foreach (var (method, path) in moduleRoutes)
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("Identity", new[] { "identity-postgres" })]
    [InlineData("Passenger", new[] { "passenger-postgres" })]
    [InlineData("Booking", new[] { "booking-outbox", "booking-mongo" })]
    public async Task disabling_a_module_removes_only_its_monolith_readiness_checks(
        string disabledModule,
        string[] removedChecks
    )
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "test" });
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["AppOptions:Name"] = "Booking-Modular-Monolith",
                ["Jwt:Authority"] = "https://localhost:3000",
                ["Jwt:Audience"] = "booking-modular-monolith",
                ["MassTransitOptions:Transport"] = "InMemory",
                ["ConnectionStrings:identity"] = "Host=127.0.0.1;Port=1;Database=identity;Username=identity",
                ["ConnectionStrings:passenger"] = "Host=127.0.0.1;Port=1;Database=passenger;Username=passenger",
                ["ConnectionStrings:booking-persist-message"] =
                    "Host=127.0.0.1;Port=1;Database=booking;Username=booking",
                ["ConnectionStrings:booking-mongo"] = "mongodb://127.0.0.1:1",
                [$"Modules:{disabledModule}:Enabled"] = "false",
            }
        );

        builder.AddSharedInfrastructure();
        await using var app = builder.Build();

        var registered = app
            .Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value.Registrations.Select(check => check.Name)
            .ToHashSet();
        string[] monolithReadinessChecks =
        [
            "identity-postgres",
            "passenger-postgres",
            "booking-outbox",
            "booking-mongo",
        ];
        foreach (var check in monolithReadinessChecks)
            Assert.Equal(!removedChecks.Contains(check), registered.Contains(check));
    }
}
