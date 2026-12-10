using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.TestBase;
using Flight;
using Flight.Data.Seed;
using Grpc.Health.V1;
using Grpc.Net.Client;
using MassTransit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Testcontainers.MongoDb;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;
using FlightHostProgram = Flight.Host.Program;

namespace Integration.Test;

public class FlightHostTests
{
    [Fact]
    public async Task Host_seeds_its_stores_serves_rest_and_grpc_and_publishes_reserved_seat()
    {
        await using var postgres = new PostgreSqlBuilder()
            .WithImage(TestContainers.PostgresContainerConfiguration.ImageName)
            .WithDatabase("flight_service")
            .WithCommand("-c", "max_prepared_transactions=10")
            .Build();
        await using var mongo = new MongoDbBuilder()
            .WithImage(TestContainers.MongoContainerConfiguration.ImageName)
            .Build();
        await using var rabbit = new RabbitMqBuilder()
            .WithImage(TestContainers.RabbitMqContainerConfiguration.ImageName)
            .Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var cancellationToken = timeout.Token;
        await Task.WhenAll(
            postgres.StartAsync(cancellationToken),
            mongo.StartAsync(cancellationToken),
            rabbit.StartAsync(cancellationToken)
        );

        const string issuer = "https://flight-host-test.example";
        const string audience = "booking-modular-monolith";
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var discovery = new OpenIdConnectConfiguration { Issuer = issuer };
        discovery.SigningKeys.Add(key);

        var broker = new Uri(rabbit.GetConnectionString());
        var published = new TaskCompletionSource<(SeatReserved Message, string? CorrelationId)>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var subscriber = Bus.Factory.CreateUsingRabbitMq(config =>
        {
            config.Host(broker);
            config.ReceiveEndpoint(
                $"flight-host-test-{Guid.NewGuid():N}",
                endpoint =>
                {
                    endpoint.Handler<SeatReserved>(context =>
                    {
                        context.Headers.TryGetHeader("CorrelationId", out var correlationId);
                        published.TrySetResult((context.Message, correlationId?.ToString()));
                        return Task.CompletedTask;
                    });
                }
            );
        });
        await subscriber.StartAsync(cancellationToken);
        try
        {
            await using var factory = new WebApplicationFactory<FlightHostProgram>().WithWebHostBuilder(web =>
            {
                web.UseEnvironment("Production");
                web.UseSetting("ConnectionStrings:rabbitmq", broker.ToString());
                web.ConfigureAppConfiguration(config =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["PostgresOptions:ConnectionStrings:Flight"] = postgres.GetConnectionString(),
                            ["MongoOptions:ConnectionString"] = mongo.GetConnectionString(),
                            ["Jwt:Authority"] = issuer,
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

            var flightId = InitialData.Flights.First().Id.Value.ToString();
            using var rest = factory.CreateClient();
            Assert.Equal("Healthy", await rest.GetStringAsync("/health/live", cancellationToken));
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await rest.GetAsync($"/api/v1/flight/{flightId}", cancellationToken)).StatusCode
            );
            var token = new JwtSecurityToken(
                issuer,
                audience,
                claims: [new Claim("scope", audience)],
                expires: DateTime.UtcNow.AddMinutes(2),
                signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
            );
            rest.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                new JwtSecurityTokenHandler().WriteToken(token)
            );
            Assert.Contains(
                flightId,
                await rest.GetStringAsync($"/api/v1/flight/{flightId}", cancellationToken),
                StringComparison.Ordinal
            );

            using var grpcHttpClient = factory.CreateClient();
            using var channel = GrpcChannel.ForAddress(
                grpcHttpClient.BaseAddress!,
                new GrpcChannelOptions { HttpClient = grpcHttpClient }
            );
            var health = new Health.HealthClient(channel);
            var flight = new FlightGrpcService.FlightGrpcServiceClient(channel);
            var serving = await health.CheckAsync(
                new HealthCheckRequest { Service = FlightReflection.Descriptor.Services[0].FullName },
                cancellationToken: cancellationToken
            );
            Assert.Equal(HealthCheckResponse.Types.ServingStatus.Serving, serving.Status);
            Assert.Equal(
                flightId,
                (await flight.GetByIdAsync(new GetByIdRequest { Id = flightId }, cancellationToken: cancellationToken))
                    .FlightDto
                    .Id
            );
            var seats = await flight.GetAvailableSeatsAsync(
                new GetAvailableSeatsRequest { FlightId = flightId },
                cancellationToken: cancellationToken
            );
            Assert.Equal(InitialData.Seats.Count, seats.SeatDtos.Count);
            var seatToReserve = InitialData.Seats.First();
            var correlationId = Guid.NewGuid();
            var reservation = await flight.ReserveSeatAsync(
                new ReserveSeatRequest { FlightId = flightId, SeatNumber = seatToReserve.SeatNumber.Value },
                headers: new Grpc.Core.Metadata { { "correlationid", correlationId.ToString() } },
                cancellationToken: cancellationToken
            );
            Assert.Equal(seatToReserve.Id.Value.ToString(), reservation.Id);
            var publishedSeat = await published.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            Assert.Equal(Guid.Parse(reservation.Id), publishedSeat.Message.Id);
            Assert.Equal(correlationId.ToString(), publishedSeat.CorrelationId);
        }
        finally
        {
            await subscriber.StopAsync();
        }
    }
}
