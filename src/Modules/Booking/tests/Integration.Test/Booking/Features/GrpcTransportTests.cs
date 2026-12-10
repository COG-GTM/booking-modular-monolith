using System.Net;
using Booking.Extensions.Infrastructure;
using BuildingBlocks.Exception;
using BuildingBlocks.HealthCheck;
using Flight;
using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Passenger;
using Xunit;

namespace Integration.Test.Booking.Features;

public class GrpcTransportTests
{
    [Fact]
    public async Task Legacy_health_ignores_failed_readiness_checks_when_dependency_health_is_disabled()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration["HealthOptions:Enabled"] = "false";
        builder.Services.AddCustomHealthCheck();
        builder.Services.AddHealthChecks().AddCheck("upstream", () => HealthCheckResult.Unhealthy(), ["ready"]);

        await using var app = builder.Build();
        app.UseCustomHealthCheck();
        await app.StartAsync();
        using var client = app.GetTestClient();

        var health = app.Services.GetRequiredService<HealthCheckService>();
        Assert.Equal(HealthStatus.Unhealthy, (await health.CheckHealthAsync()).Status);

        using var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_grpc_health_service_preserves_not_found_status()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2)
        );
        builder.Services.AddGrpc(options => options.Interceptors.Add<GrpcExceptionInterceptor>());
        builder.Services.AddGrpcHealthChecks();
        await using var server = builder.Build();
        server.MapGrpcHealthChecksService();
        await server.StartAsync();

        var address = server
            .Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();
        using var channel = GrpcChannel.ForAddress(address);
        var client = new Health.HealthClient(channel);

        var error = await Assert.ThrowsAsync<RpcException>(
            () => client.CheckAsync(new HealthCheckRequest { Service = "absent" }).ResponseAsync
        );

        Assert.Equal(StatusCode.NotFound, error.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Health_dashboard_mapping_matches_the_explicit_registration_configuration(bool enabled)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["HealthOptions:Enabled"] = (!enabled).ToString();
        var healthConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["HealthOptions:Enabled"] = enabled.ToString() })
            .Build();
        builder.Services.AddCustomHealthCheck(healthConfiguration);

        await using var app = builder.Build();
        app.UseCustomHealthCheck();
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/health-ui");

        Assert.Equal(enabled ? HttpStatusCode.OK : HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Booking_clients_discover_upstreams_retry_reads_and_enforce_deadlines()
    {
        var flight = new FlightEndpoint();
        var readiness = new Readiness();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2)
        );
        builder.Services.AddSingleton(flight);
        builder.Services.AddGrpc();
        builder
            .Services.AddGrpcHealthChecks(options =>
            {
                options.Services.Map(FlightReflection.Descriptor.Services[0].FullName, check => check.Name == "flight");
                options.Services.Map(
                    PassengerReflection.Descriptor.Services[0].FullName,
                    check => check.Name == "passenger"
                );
            })
            .AddCheck("flight", () => HealthCheckResult.Healthy())
            .AddCheck(
                "passenger",
                () => readiness.PassengerReady ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy()
            );

        await using var server = builder.Build();
        server.MapGrpcService<FlightEndpoint>();
        server.MapGrpcService<PassengerEndpoint>();
        server.MapGrpcHealthChecksService();
        await server.StartAsync();

        var address = server
            .Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Grpc:FlightAddress"] = "http://flight",
                    ["Grpc:PassengerAddress"] = address,
                    ["Grpc:Deadline"] = "00:00:01",
                    ["Services:flight:http:0"] = address,
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        services.AddGrpcClients();
        await using var provider = services.BuildServiceProvider();
        var flightClient = provider.GetRequiredService<FlightGrpcService.FlightGrpcServiceClient>();
        var passengerClient = provider.GetRequiredService<PassengerGrpcService.PassengerGrpcServiceClient>();
        var health = provider.GetRequiredService<HealthCheckService>();

        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Status);
        Assert.Equal("flight-1", (await flightClient.GetByIdAsync(new Flight.GetByIdRequest())).FlightDto.Id);
        Assert.Equal(2, flight.ReadAttempts);
        Assert.Equal(
            "passenger-1",
            (await passengerClient.GetByIdAsync(new Passenger.GetByIdRequest())).PassengerDto.Id
        );

        var write = await Assert.ThrowsAsync<RpcException>(
            () => flightClient.ReserveSeatAsync(new ReserveSeatRequest()).ResponseAsync
        );
        Assert.Equal(StatusCode.Unavailable, write.StatusCode);
        Assert.Equal(1, flight.WriteAttempts);

        var slowRead = await Assert.ThrowsAsync<RpcException>(
            () => passengerClient.GetByIdAsync(new Passenger.GetByIdRequest { Id = "slow" }).ResponseAsync
        );
        Assert.Equal(StatusCode.DeadlineExceeded, slowRead.StatusCode);

        readiness.PassengerReady = false;
        Assert.Equal(HealthStatus.Unhealthy, (await health.CheckHealthAsync()).Status);
    }

    private sealed class FlightEndpoint : FlightGrpcService.FlightGrpcServiceBase
    {
        private int _readAttempts;
        private int _writeAttempts;

        public int ReadAttempts => Volatile.Read(ref _readAttempts);
        public int WriteAttempts => Volatile.Read(ref _writeAttempts);

        public override Task<Flight.GetFlightByIdResult> GetById(
            Flight.GetByIdRequest request,
            ServerCallContext context
        )
        {
            if (Interlocked.Increment(ref _readAttempts) == 1)
            {
                throw new RpcException(new Status(StatusCode.Unavailable, "Transient read failure."));
            }

            return Task.FromResult(
                new Flight.GetFlightByIdResult { FlightDto = new FlightResponse { Id = "flight-1" } }
            );
        }

        public override Task<ReserveSeatResult> ReserveSeat(ReserveSeatRequest request, ServerCallContext context)
        {
            Interlocked.Increment(ref _writeAttempts);
            throw new RpcException(new Status(StatusCode.Unavailable, "Reservation result unavailable."));
        }
    }

    private sealed class PassengerEndpoint : PassengerGrpcService.PassengerGrpcServiceBase
    {
        public override async Task<Passenger.GetPassengerByIdResult> GetById(
            Passenger.GetByIdRequest request,
            ServerCallContext context
        )
        {
            if (request.Id == "slow")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
            }

            return new Passenger.GetPassengerByIdResult { PassengerDto = new PassengerResponse { Id = "passenger-1" } };
        }
    }

    private sealed class Readiness
    {
        public volatile bool PassengerReady = true;
    }
}
