using System.Net;
using BuildingBlocks.Constants;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using Grpc.Health.V1;
using Grpc.Net.Client;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Passenger.Data;
using Passenger.Identity.Consumers.RegisteringNewUser.V1;
using WebMotions.Fake.Authentication.JwtBearer;
using Xunit;

namespace Passenger.Host.Test;

public sealed class PassengerHostTests : IAsyncLifetime
{
    private const string Database = "passenger_service";
    private const string Audience = "booking-modular-monolith";

    private readonly Testcontainers.PostgreSql.PostgreSqlContainer _postgres = TestContainers.PostgresTestContainer();
    private readonly Testcontainers.MongoDb.MongoDbContainer _mongo = TestContainers.MongoTestContainer();
    private readonly Testcontainers.RabbitMq.RabbitMqContainer _rabbit = TestContainers.RabbitMqTestContainer();

    public Task InitializeAsync() => Task.WhenAll(_postgres.StartAsync(), _mongo.StartAsync(), _rabbit.StartAsync());

    public Task DisposeAsync() =>
        Task.WhenAll(
            _postgres.DisposeAsync().AsTask(),
            _mongo.DisposeAsync().AsTask(),
            _rabbit.DisposeAsync().AsTask()
        );

    [Fact]
    public async Task Consumes_UserCreated_and_serves_the_projected_passenger()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await using var host = CreateHost(backgroundProcessingEnabled: true);
        using var http = host.CreateClient();

        using var healthResponse = await http.GetAsync("/health/ready", token);
        Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);

        using var channel = GrpcChannel.ForAddress(http.BaseAddress!, new GrpcChannelOptions { HttpClient = http });
        var health = new Health.HealthClient(channel);
        var grpcService = PassengerReflection.Descriptor.Services[0].FullName;
        var healthStatus = await health.CheckAsync(
            new HealthCheckRequest { Service = grpcService },
            cancellationToken: token
        );
        Assert.Equal(HealthCheckResponse.Types.ServingStatus.Serving, healthStatus.Status);

        var messageId = NewId.NextGuid();
        var passport = NewId.NextGuid().ToString("N")[^10..];
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var bus = services.GetRequiredService<IBus>();
        await bus.Publish(new UserCreated(NewId.NextGuid(), "Sam", passport), c => c.MessageId = messageId, token);

        var db = services.GetRequiredService<PassengerDbContext>();
        var inbox = services.GetRequiredService<PersistMessageDbContext<PassengerRoot>>();
        Assert.Equal(Database, db.Database.GetDbConnection().Database);
        Assert.Equal(Database, inbox.Database.GetDbConnection().Database);

        var passengerId = await Eventually(
            () =>
                db
                    .Passengers.Where(p => p.PassportNumber.Value == passport)
                    .Select(p => p.Id)
                    .SingleOrDefaultAsync(token),
            token
        );
        var inboxId = InboxMessageId.Create(
            messageId,
            new Uri("rabbitmq://localhost/passenger-register-new-user-handler")
        );
        await Eventually(
            () =>
                inbox
                    .PersistMessage.AsNoTracking()
                    .SingleOrDefaultAsync(p => p.Id == inboxId && p.MessageStatus == MessageStatus.Processed, token),
            token
        );

        var readDb = services.GetRequiredService<PassengerReadDbContext>();
        Assert.Equal("passenger_service_read", readDb.Passenger.Database.DatabaseNamespace.DatabaseName);
        await Eventually(
            () => readDb.Passenger.Find(p => p.PassengerId == passengerId.Value).FirstOrDefaultAsync(token),
            token
        );
        var grpc = new PassengerGrpcService.PassengerGrpcServiceClient(channel);
        var passenger = (
            await grpc.GetByIdAsync(new GetByIdRequest { Id = passengerId.Value.ToString() }, cancellationToken: token)
        ).PassengerDto;
        Assert.Equal("Sam", passenger.Name);
        Assert.Equal(passport, passenger.PassportNumber);

        var path = $"/api/v1/passenger/{passengerId.Value}";
        using var unauthorized = await http.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        http.SetFakeBearerToken(new { scope = Audience });
        using var response = await http.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(passport, await response.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Does_not_register_the_consumer_when_background_processing_is_disabled()
    {
        await using var host = CreateHost(backgroundProcessingEnabled: false);
        using var http = host.CreateClient();

        using var response = await http.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(host.Services.GetService<RegisterNewUserHandler>());
    }

    private WebApplicationFactory<Program> CreateHost(bool backgroundProcessingEnabled)
    {
        var postgres = new Npgsql.NpgsqlConnectionStringBuilder(_postgres.GetConnectionString())
        {
            Database = Database,
        };
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("PostgresOptions:ConnectionStrings:Passenger", postgres.ConnectionString);
            builder.UseSetting("MongoOptions:ConnectionString", _mongo.GetConnectionString());
            builder.UseSetting("ConnectionStrings:rabbitmq", _rabbit.GetConnectionString());
            builder.UseSetting("Modules:Passenger:BackgroundProcessingEnabled", backgroundProcessingEnabled.ToString());
            builder.UseSetting("PersistMessageOptions:Interval", "1");
            builder.ConfigureTestServices(services =>
            {
                services.AddAuthentication().AddFakeJwtBearer();
                services.AddAuthorization(options =>
                    options.AddPolicy(
                        IdentityConstant.ApiScopePolicy,
                        policy =>
                            policy
                                .AddAuthenticationSchemes(FakeJwtBearerDefaults.AuthenticationScheme)
                                .RequireAuthenticatedUser()
                                .RequireClaim("scope", Audience)
                    )
                );
            });
        });
    }

    private static async Task<T> Eventually<T>(Func<Task<T?>> observe, CancellationToken cancellationToken)
        where T : class
    {
        while (true)
        {
            if (await observe() is { } value)
                return value;

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
        }
    }
}
