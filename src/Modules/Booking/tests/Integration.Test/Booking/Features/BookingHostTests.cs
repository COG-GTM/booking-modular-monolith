using System.Net;
using System.Net.Http.Json;
using Booking.Booking.Features.CreatingBook.V1;
using Booking.Booking.Models;
using Booking.Data;
using BuildingBlocks.Constants;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.EventStoreDB.Events;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using EventStore.Client;
using Flight;
using Grpc.Core;
using Integration.Test.Fakes;
using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Npgsql;
using Passenger;
using Testcontainers.EventStoreDb;
using Testcontainers.MongoDb;
using Testcontainers.RabbitMq;
using WebMotions.Fake.Authentication.JwtBearer;
using Xunit;
using BookingProgram = Booking.Host.Program;
using BookingRoot = global::Booking.BookingRoot;

namespace Integration.Test.Booking.Features;

public class BookingHostTests
{
    [Fact]
    public async Task Standalone_host_creates_booking_over_grpc_and_projects_its_event()
    {
        await using var postgres = TestContainers.PostgresPersistTestContainer();
        var mongoOptions = TestContainers.MongoContainerConfiguration;
        await using var mongo = new MongoDbBuilder()
            .WithImage(mongoOptions.ImageName)
            .WithUsername(mongoOptions.UserName)
            .WithPassword(mongoOptions.Password)
            .Build();
        await using var eventStore = new EventStoreDbBuilder()
            .WithImage(TestContainers.EventStoreContainerConfiguration.ImageName)
            .Build();
        var rabbitOptions = TestContainers.RabbitMqContainerConfiguration;
        await using var rabbit = new RabbitMqBuilder()
            .WithImage(rabbitOptions.ImageName)
            .WithUsername(rabbitOptions.UserName)
            .WithPassword(rabbitOptions.Password)
            .Build();
        await Task.WhenAll(postgres.StartAsync(), mongo.StartAsync(), eventStore.StartAsync(), rabbit.StartAsync());

        var upstreamBuilder = WebApplication.CreateBuilder();
        upstreamBuilder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2)
        );
        upstreamBuilder.Services.AddSingleton<FlightEndpoint>();
        upstreamBuilder.Services.AddGrpc();
        upstreamBuilder
            .Services.AddGrpcHealthChecks(options =>
            {
                options.Services.Map(FlightReflection.Descriptor.Services[0].FullName, _ => true);
                options.Services.Map(PassengerReflection.Descriptor.Services[0].FullName, _ => true);
            })
            .AddCheck("upstreams", () => HealthCheckResult.Healthy());
        await using var upstream = upstreamBuilder.Build();
        upstream.MapGrpcService<FlightEndpoint>();
        upstream.MapGrpcService<PassengerEndpoint>();
        upstream.MapGrpcHealthChecksService();
        await upstream.StartAsync();
        var upstreamAddress = upstream.Urls.Single();

        const string outboxDatabase = "booking_host_test_outbox";
        const string readDatabase = "booking_host_test_read";
        var postgresConnection = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString());
        await using (var admin = new NpgsqlConnection(postgresConnection.ConnectionString))
        {
            await admin.OpenAsync();
            await using var provision = new NpgsqlCommand($"CREATE DATABASE {outboxDatabase}", admin);
            await provision.ExecuteNonQueryAsync();
        }
        postgresConnection.Database = outboxDatabase;

        var published = new TaskCompletionSource<(Guid BookingId, Guid? MessageId)>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        await using var subscriber = await StartBookingSubscriber(rabbit, published);

        await using var factory = new WebApplicationFactory<BookingProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureAppConfiguration(
                (_, configuration) =>
                    configuration.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:booking-persist-message"] = postgresConnection.ConnectionString,
                            ["ConnectionStrings:mongo"] = mongo.GetConnectionString(),
                            ["ConnectionStrings:rabbitmq"] = rabbit.GetConnectionString(),
                            ["PersistMessageOptions:Interval"] = "1",
                            ["EventStoreOptions:ConnectionString"] = eventStore.GetConnectionString(),
                            ["MongoOptions:Services:Booking:DatabaseName"] = readDatabase,
                            ["Grpc:FlightAddress"] = "http://flight",
                            ["Grpc:PassengerAddress"] = "http://passenger",
                            ["Services:flight:http:0"] = upstreamAddress,
                            ["Services:passenger:http:0"] = upstreamAddress,
                        }
                    )
            );
            builder.ConfigureServices(services =>
            {
                services.AddAuthentication().AddFakeJwtBearer();
                services.AddAuthorization(options =>
                    options.AddPolicy(
                        IdentityConstant.ApiScopePolicy,
                        policy =>
                            policy
                                .AddAuthenticationSchemes(FakeJwtBearerDefaults.AuthenticationScheme)
                                .RequireAuthenticatedUser()
                                .RequireClaim("scope", "booking-modular-monolith")
                    )
                );
            });
        });

        using var client = factory.CreateClient();
        using var live = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!deadline.IsCancellationRequested)
        {
            using var ready = await client.GetAsync("/health/ready", deadline.Token);
            if (ready.IsSuccessStatusCode)
                break;
            await Task.Delay(200, deadline.Token);
        }
        deadline.Token.ThrowIfCancellationRequested();

        var body = new
        {
            FlightId = Guid.NewGuid(),
            PassengerId = Guid.NewGuid(),
            Description = "Standalone booking",
        };
        using var unauthenticated = await client.PostAsJsonAsync("/api/v1/booking", body);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        client.SetFakeBearerToken(new Dictionary<string, object> { ["scope"] = "booking-modular-monolith" });
        using var created = await client.PostAsJsonAsync("/api/v1/booking", body);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        Assert.Equal("33F", upstream.Services.GetRequiredService<FlightEndpoint>().ReservedSeat);

        var esdb = factory.Services.GetRequiredService<EventStoreClient>();
        var events = esdb.ReadAllAsync(Direction.Forwards, Position.Start, cancellationToken: deadline.Token);
        var bookingEvent = await events.FirstAsync(
            item => item.Event.EventType == EventTypeMapper.ToName<BookingCreatedDomainEvent>(),
            deadline.Token
        );

        await using var scope = factory.Services.CreateAsyncScope();
        var projection = scope.ServiceProvider.GetRequiredService<BookingReadDbContext>().Booking;
        Assert.Equal(readDatabase, projection.CollectionNamespace.DatabaseNamespace.DatabaseName);
        while (
            await projection.CountDocumentsAsync(
                FilterDefinition<BookingReadModel>.Empty,
                cancellationToken: deadline.Token
            ) == 0
        )
            await Task.Delay(200, deadline.Token);

        var document = await projection.Find(_ => true).SingleAsync(deadline.Token);
        Assert.NotEqual(Guid.Empty, document.BookId);
        Assert.EndsWith(
            document.BookId.ToString(),
            bookingEvent.Event.EventStreamId,
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Equal("Test", document.PassengerInfo.Name);
        Assert.Equal("33F", document.Trip.SeatNumber);

        var received = await published.Task.WaitAsync(deadline.Token);
        Assert.Equal(document.BookId, received.BookingId);
        var outbox = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<BookingRoot>>();
        Assert.Equal(outboxDatabase, outbox.Database.GetDbConnection().Database);
        var outboxId = Assert.IsType<Guid>(received.MessageId);
        var row = await outbox.PersistMessage.AsNoTracking().SingleAsync(row => row.Id == outboxId, deadline.Token);
        Assert.Equal(MessageDeliveryType.Outbox, row.DeliveryType);
    }

    private static async Task<StartedBus> StartBookingSubscriber(
        RabbitMqContainer rabbit,
        TaskCompletionSource<(Guid BookingId, Guid? MessageId)> published
    )
    {
        var bus = Bus.Factory.CreateUsingRabbitMq(config =>
        {
            config.Host(new Uri(rabbit.GetConnectionString()));
            config.ReceiveEndpoint(
                $"booking-host-test-{Guid.NewGuid():N}",
                endpoint =>
                {
                    endpoint.Handler<BookingCreated>(context =>
                    {
                        published.TrySetResult((context.Message.Id, context.MessageId));
                        return Task.CompletedTask;
                    });
                }
            );
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await bus.StartAsync(deadline.Token);
        return new StartedBus(bus);
    }

    private sealed class StartedBus(IBusControl bus) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await bus.StopAsync(deadline.Token);
        }
    }

    private sealed class FlightEndpoint : FlightGrpcService.FlightGrpcServiceBase
    {
        public string? ReservedSeat { get; private set; }

        public override Task<GetFlightByIdResult> GetById(Flight.GetByIdRequest request, ServerCallContext context) =>
            Task.FromResult(FakeFlightResponse.Generate());

        public override Task<GetAvailableSeatsResult> GetAvailableSeats(
            GetAvailableSeatsRequest request,
            ServerCallContext context
        ) => Task.FromResult(FakeGetAvailableSeatsResponse.Generate());

        public override Task<ReserveSeatResult> ReserveSeat(ReserveSeatRequest request, ServerCallContext context)
        {
            ReservedSeat = request.SeatNumber;
            return Task.FromResult(FakeReserveSeatResponse.Generate());
        }
    }

    private sealed class PassengerEndpoint : PassengerGrpcService.PassengerGrpcServiceBase
    {
        public override Task<GetPassengerByIdResult> GetById(
            Passenger.GetByIdRequest request,
            ServerCallContext context
        ) => Task.FromResult(FakePassengerResponse.Generate());
    }
}
