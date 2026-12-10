using System.Net;
using BuildingBlocks.TestBase;
using Grpc.Health.V1;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.MongoDb;
using Testcontainers.PostgreSql;
using Xunit;

namespace Passenger.Host.Test;

public sealed class PassengerHostReadinessTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage(TestContainers.PostgresContainerConfiguration.ImageName)
        .Build();
    private readonly MongoDbContainer _mongo = new MongoDbBuilder()
        .WithImage(TestContainers.MongoContainerConfiguration.ImageName)
        .Build();

    public Task InitializeAsync() => Task.WhenAll(_postgres.StartAsync(), _mongo.StartAsync());

    public Task DisposeAsync() => Task.WhenAll(_postgres.DisposeAsync().AsTask(), _mongo.DisposeAsync().AsTask());

    [Fact]
    public async Task Mongo_outage_marks_rest_and_grpc_unready_without_affecting_liveness()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await using var factory = new WebApplicationFactory<Program>();
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("PostgresOptions:ConnectionStrings:Passenger", _postgres.GetConnectionString());
            builder.UseSetting("MongoOptions:ConnectionString", _mongo.GetConnectionString());
            builder.UseSetting("MassTransitOptions:Transport", "InMemory");
            builder.UseSetting("Modules:Passenger:BackgroundProcessingEnabled", "false");
        });
        using var http = host.CreateClient();
        using var channel = GrpcChannel.ForAddress(http.BaseAddress!, new GrpcChannelOptions { HttpClient = http });
        var health = new Health.HealthClient(channel);
        var request = new HealthCheckRequest { Service = PassengerReflection.Descriptor.Services[0].FullName };

        using var ready = await http.GetAsync("/health/ready", token);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var grpcReady = await health.CheckAsync(request, cancellationToken: token);
        Assert.Equal(HealthCheckResponse.Types.ServingStatus.Serving, grpcReady.Status);

        await _mongo.StopAsync(token);

        using var notReady = await http.GetAsync("/health/ready", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);
        using var legacyHealth = await http.GetAsync("/health", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, legacyHealth.StatusCode);
        var grpcNotReady = await health.CheckAsync(request, cancellationToken: token);
        Assert.Equal(HealthCheckResponse.Types.ServingStatus.NotServing, grpcNotReady.Status);

        using var alive = await http.GetAsync("/alive", token);
        Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
    }
}
