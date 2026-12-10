using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.TestBase;
using Flight;
using Flight.Data.Seed;
using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.Client;
using MassTransit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using RabbitMQ.Client;
using Testcontainers.MongoDb;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;
using FlightHostProgram = Flight.Host.Program;

namespace Integration.Test;

public sealed class FlightHostContainerFixture : IAsyncLifetime
{
    public const string Issuer = "https://flight-host-behavior-test.example";
    public const string Audience = "booking-modular-monolith";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage(TestContainers.PostgresContainerConfiguration.ImageName)
        .WithDatabase("flight_service")
        .WithCommand("-c", "max_prepared_transactions=10")
        .Build();

    private readonly MongoDbContainer _mongo = new MongoDbBuilder()
        .WithImage(TestContainers.MongoContainerConfiguration.ImageName)
        .Build();

    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder()
        .WithImage(TestContainers.RabbitMqContainerConfiguration.ImageName)
        .Build();

    public SymmetricSecurityKey SigningKey { get; } = new(RandomNumberGenerator.GetBytes(32));

    public string PostgresConnectionString => _postgres.GetConnectionString();

    public string MongoConnectionString => _mongo.GetConnectionString();

    public Uri RabbitMqUri => new(_rabbit.GetConnectionString());

    public WebApplicationFactory<FlightHostProgram> ActiveHost { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        await Task.WhenAll(
            _postgres.StartAsync(timeout.Token),
            _mongo.StartAsync(timeout.Token),
            _rabbit.StartAsync(timeout.Token)
        );

        ActiveHost = CreateHostFactory(
            PostgresConnectionString,
            "flight_service_read",
            backgroundProcessingEnabled: true
        );
    }

    public async Task DisposeAsync()
    {
        if (ActiveHost is not null)
        {
            await ActiveHost.DisposeAsync();
        }

        await Task.WhenAll(
            _postgres.DisposeAsync().AsTask(),
            _mongo.DisposeAsync().AsTask(),
            _rabbit.DisposeAsync().AsTask()
        );
    }

    public WebApplicationFactory<FlightHostProgram> CreateHostFactory(
        string postgresConnectionString,
        string mongoDatabaseName,
        bool backgroundProcessingEnabled
    )
    {
        var discovery = new OpenIdConnectConfiguration { Issuer = Issuer };
        discovery.SigningKeys.Add(SigningKey);

        return new WebApplicationFactory<FlightHostProgram>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Production");
            web.ConfigureAppConfiguration(config =>
                config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["PostgresOptions:ConnectionStrings:Flight"] = postgresConnectionString,
                        ["MongoOptions:ConnectionString"] = MongoConnectionString,
                        ["MongoOptions:Services:Flight:DatabaseName"] = mongoDatabaseName,
                        ["ConnectionStrings:rabbitmq"] = RabbitMqUri.ToString(),
                        ["Jwt:Authority"] = Issuer,
                        ["Modules:Flight:BackgroundProcessingEnabled"] = backgroundProcessingEnabled.ToString(),
                        ["PersistMessageOptions:Interval"] = "1",
                    }
                )
            );
            web.ConfigureServices(services =>
                services.PostConfigure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    options =>
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                            discovery
                        )
                )
            );
        });
    }

    public string CreateToken(string scope)
    {
        var token = new JwtSecurityToken(
            Issuer,
            Audience,
            claims: [new Claim("scope", scope)],
            expires: DateTime.UtcNow.AddMinutes(2),
            signingCredentials: new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256)
        );
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public async Task<string> CreateDatabaseAsync(string databaseName, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(PostgresConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE \"{databaseName}\"";
        await command.ExecuteNonQueryAsync(cancellationToken);

        var builder = new NpgsqlConnectionStringBuilder(PostgresConnectionString) { Database = databaseName };
        return builder.ConnectionString;
    }
}

public class FlightHostBehaviorTests(FlightHostContainerFixture fixture) : IClassFixture<FlightHostContainerFixture>
{
    [Fact]
    public async Task Host_remains_live_but_is_not_ready_when_rabbitmq_is_unreachable()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var unavailableBroker = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        unavailableBroker.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)unavailableBroker.LocalEndPoint!).Port;

        var isolatedDb = await fixture.CreateDatabaseAsync($"flight_service_probes_{Guid.NewGuid():N}", timeout.Token);
        await using var factory = fixture.CreateHostFactory(
            isolatedDb,
            $"flight_service_read_probes_{Guid.NewGuid():N}",
            backgroundProcessingEnabled: false
        );
        await using var host = factory.WithWebHostBuilder(web =>
        {
            web.UseSetting("MassTransitOptions:Transport", "InMemory");
            web.ConfigureAppConfiguration(config =>
                config.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = $"amqp://127.0.0.1:{port}/" }
                )
            );
            web.ConfigureServices(services =>
                services.PostConfigure<MassTransitHostOptions>(options =>
                    options.StartTimeout = TimeSpan.FromSeconds(10)
                )
            );
        });
        using var client = host.CreateClient();

        var taggedReadiness = await host
            .Services.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(check => check.Tags.Contains("ready"), timeout.Token);
        Assert.Equal(HealthStatus.Healthy, taggedReadiness.Status);
        Assert.Equal("Healthy", await client.GetStringAsync("/health/live", timeout.Token));

        using var readiness = await client.GetAsync("/health/ready", timeout.Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, readiness.StatusCode);
        Assert.Equal("Unhealthy", await readiness.Content.ReadAsStringAsync(timeout.Token));

        using var channel = GrpcChannel.ForAddress(client.BaseAddress!, new GrpcChannelOptions { HttpClient = client });
        var namedProbe = await new Health.HealthClient(channel).CheckAsync(
            new HealthCheckRequest { Service = FlightReflection.Descriptor.Services[0].FullName },
            cancellationToken: timeout.Token
        );
        Assert.Equal(HealthCheckResponse.Types.ServingStatus.NotServing, namedProbe.Status);
    }

    [Fact]
    public async Task Host_exposes_readiness_metrics_and_only_flight_grpc_health()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.ActiveHost.CreateClient();

        var brokerFactory = fixture.ActiveHost.Services.GetRequiredKeyedService<IConnectionFactory>("rabbitmq-health");
        Assert.Equal(fixture.RabbitMqUri.Port, brokerFactory.Uri.Port);
        var readyResponse = await client.GetAsync("/health/ready", timeout.Token);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
        Assert.Equal("Healthy", await readyResponse.Content.ReadAsStringAsync(timeout.Token));

        var brokerHealth = await fixture
            .ActiveHost.Services.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(check => check.Name == "rabbitmq", timeout.Token);
        Assert.Equal(HealthStatus.Healthy, brokerHealth.Entries["rabbitmq"].Status);

        var grpcHealthOptions = fixture
            .ActiveHost.Services.GetRequiredService<IOptions<Grpc.AspNetCore.HealthChecks.GrpcHealthChecksOptions>>()
            .Value;
        var defaultMapping = grpcHealthOptions.Services.Single(mapping => mapping.Name.Length == 0);
        Assert.False(defaultMapping.HealthCheckPredicate(new("MongoDB-Health", [])));
        Assert.True(defaultMapping.HealthCheckPredicate(new("flight-grpc-mongo", ["ready"])));
        Assert.True(defaultMapping.HealthCheckPredicate(new("rabbitmq", [])));

        var metricsResponse = await client.GetAsync("/metrics", timeout.Token);
        Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);

        using var grpcHttpClient = fixture.ActiveHost.CreateClient();
        using var channel = GrpcChannel.ForAddress(
            grpcHttpClient.BaseAddress!,
            new GrpcChannelOptions { HttpClient = grpcHttpClient }
        );
        var health = new Health.HealthClient(channel);

        var defaultProbe = await health.CheckAsync(
            new HealthCheckRequest { Service = string.Empty },
            cancellationToken: timeout.Token
        );
        Assert.Equal(HealthCheckResponse.Types.ServingStatus.Serving, defaultProbe.Status);

        var unknownServiceError = await Assert.ThrowsAsync<RpcException>(
            () =>
                health
                    .CheckAsync(
                        new HealthCheckRequest
                        {
                            Service = Passenger.PassengerReflection.Descriptor.Services[0].FullName,
                        },
                        cancellationToken: timeout.Token
                    )
                    .ResponseAsync
        );
        Assert.Equal(StatusCode.NotFound, unknownServiceError.StatusCode);
    }

    [Fact]
    public async Task Host_enforces_jwt_scope_and_maps_rest_problem_details_and_grpc_exceptions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var flightId = InitialData.Flights.First().Id.Value.ToString();

        using var wrongScopeClient = fixture.ActiveHost.CreateClient();
        wrongScopeClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            fixture.CreateToken("other-scope")
        );
        var forbidden = await wrongScopeClient.GetAsync($"/api/v1/flight/{flightId}", timeout.Token);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var authorizedClient = fixture.ActiveHost.CreateClient();
        authorizedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            fixture.CreateToken(FlightHostContainerFixture.Audience)
        );
        var missingRest = await authorizedClient.GetAsync($"/api/v1/flight/{Guid.NewGuid()}", timeout.Token);
        Assert.Equal(HttpStatusCode.BadRequest, missingRest.StatusCode);
        Assert.Equal("application/problem+json", missingRest.Content.Headers.ContentType?.MediaType);
        Assert.Contains(
            "Flight not found!",
            await missingRest.Content.ReadAsStringAsync(timeout.Token),
            StringComparison.Ordinal
        );

        using var grpcHttpClient = fixture.ActiveHost.CreateClient();
        using var channel = GrpcChannel.ForAddress(
            grpcHttpClient.BaseAddress!,
            new GrpcChannelOptions { HttpClient = grpcHttpClient }
        );
        var flightClient = new FlightGrpcService.FlightGrpcServiceClient(channel);

        var grpcError = await Assert.ThrowsAsync<RpcException>(
            () =>
                flightClient
                    .GetByIdAsync(
                        new GetByIdRequest { Id = Guid.NewGuid().ToString() },
                        cancellationToken: timeout.Token
                    )
                    .ResponseAsync
        );
        Assert.Equal(StatusCode.Internal, grpcError.StatusCode);
        Assert.Contains("not found", grpcError.Status.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Host_serves_requests_without_publishing_outbox_events_when_background_processing_is_disabled()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var isolatedDb = await fixture.CreateDatabaseAsync($"flight_service_bg_off_{Guid.NewGuid():N}", timeout.Token);

        var published = new TaskCompletionSource<SeatReserved>(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscriber = Bus.Factory.CreateUsingRabbitMq(config =>
        {
            config.Host(fixture.RabbitMqUri);
            config.ReceiveEndpoint(
                $"flight-host-bg-off-{Guid.NewGuid():N}",
                endpoint =>
                {
                    endpoint.Handler<SeatReserved>(context =>
                    {
                        published.TrySetResult(context.Message);
                        return Task.CompletedTask;
                    });
                }
            );
        });
        await subscriber.StartAsync(timeout.Token);

        try
        {
            await using var disabledHost = fixture.CreateHostFactory(
                isolatedDb,
                $"flight_service_read_bg_off_{Guid.NewGuid():N}",
                backgroundProcessingEnabled: false
            );

            using var rest = disabledHost.CreateClient();
            Assert.Equal("Healthy", await rest.GetStringAsync("/health/live", timeout.Token));
            Assert.Equal("Healthy", await rest.GetStringAsync("/health/ready", timeout.Token));

            using var grpcHttpClient = disabledHost.CreateClient();
            using var channel = GrpcChannel.ForAddress(
                grpcHttpClient.BaseAddress!,
                new GrpcChannelOptions { HttpClient = grpcHttpClient }
            );
            var flightClient = new FlightGrpcService.FlightGrpcServiceClient(channel);
            var flightId = InitialData.Flights.First().Id.Value.ToString();
            var seatToReserve = InitialData.Seats.First();

            var reservation = await flightClient.ReserveSeatAsync(
                new ReserveSeatRequest { FlightId = flightId, SeatNumber = seatToReserve.SeatNumber.Value },
                cancellationToken: timeout.Token
            );
            Assert.Equal(seatToReserve.Id.Value.ToString(), reservation.Id);

            var completed = await Task.WhenAny(published.Task, Task.Delay(TimeSpan.FromSeconds(3), timeout.Token));
            Assert.NotSame(published.Task, completed);
        }
        finally
        {
            await subscriber.StopAsync();
        }
    }
}
