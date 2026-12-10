using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.PersistMessageProcessor;
using Identity.Host;
using Identity.Identity.Features.RegisteringNewUser.V1;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Xunit;

namespace Identity.Host.Test;

public class IdentityHostTests
{
    private const string Issuer = "http://localhost";
    private const string RegistrationPath = "/api/v1/identity/register-user";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IssuesTokensAndRegistersUsersWhileTheSwitchControlsPublishing(bool backgroundProcessingEnabled)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var cancellationToken = timeout.Token;
        await using var postgres = new PostgreSqlBuilder()
            .WithImage(Environment.GetEnvironmentVariable("PostgresContainerOptions__ImageName") ?? "postgres:16")
            .WithDatabase("identity_service")
            .WithCommand("-c", "max_prepared_transactions=10")
            .Build();
        await using var rabbit = new RabbitMqBuilder()
            .WithImage(
                Environment.GetEnvironmentVariable("RabbitMqContainerOptions__ImageName") ?? "rabbitmq:management"
            )
            .Build();
        await Task.WhenAll(postgres.StartAsync(cancellationToken), rabbit.StartAsync(cancellationToken));

        var broker = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
        await using var connection = await broker.CreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
        var exchange = $"{typeof(UserCreated).Namespace}:{nameof(UserCreated)}";
        await channel.ExchangeDeclareAsync(
            exchange,
            ExchangeType.Fanout,
            durable: true,
            cancellationToken: cancellationToken
        );
        var queue = await channel.QueueDeclareAsync(cancellationToken: cancellationToken);
        await channel.QueueBindAsync(queue.QueueName, exchange, string.Empty, cancellationToken: cancellationToken);

        var keyDirectory = Directory.CreateTempSubdirectory("identity-host-test-");
        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Production);
                builder.ConfigureAppConfiguration(
                    (_, configuration) =>
                        configuration.AddInMemoryCollection(
                            new Dictionary<string, string?>
                            {
                                ["PostgresOptions:ConnectionStrings:Identity"] = postgres.GetConnectionString(),
                                ["ConnectionStrings:rabbitmq"] = rabbit.GetConnectionString(),
                                ["AuthOptions:IssuerUri"] = Issuer,
                                ["AuthOptions:SigningKeyPath"] = Path.Combine(keyDirectory.FullName, "tempkey.jwk"),
                                ["AuthOptions:DataProtectionKeysPath"] = Path.Combine(
                                    keyDirectory.FullName,
                                    "DataProtection-Keys"
                                ),
                                ["AuthOptions:SeedDemoUsers"] = "true",
                                ["Modules:Identity:BackgroundProcessingEnabled"] =
                                    backgroundProcessingEnabled.ToString(),
                                ["Jwt:Authority"] = Issuer,
                                ["ObservabilityOptions:UseOTLPExporter"] = "false",
                            }
                        )
                );
            });
            using var client = factory.CreateClient(
                new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Issuer) }
            );
            var bearer = factory
                .Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
                .Get(JwtBearerDefaults.AuthenticationScheme);
            bearer.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                $"{Issuer}/.well-known/openid-configuration",
                new OpenIdConnectConfigurationRetriever(),
                new HttpDocumentRetriever(client) { RequireHttps = false }
            );

            Assert.Equal("Healthy", await client.GetStringAsync("/health", cancellationToken));
            Assert.Equal("Healthy", await client.GetStringAsync("/alive", cancellationToken));
            var userName = $"host-{Guid.NewGuid():N}"[..20];
            var password = "IdentityHost123!";
            var request = new RegisterNewUserRequestDto(
                "Identity",
                "Host",
                userName,
                $"{userName}@example.com",
                password,
                password,
                "TESTAB493"
            );
            using var unauthorized = await client.PostAsJsonAsync(RegistrationPath, request, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                await IssueTokenAsync(client, "samh", "Admin@123456", cancellationToken)
            );
            using var registration = await client.PostAsJsonAsync(RegistrationPath, request, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, registration.StatusCode);
            var user = await registration.Content.ReadFromJsonAsync<RegisterNewUserResponseDto>(cancellationToken);
            Assert.NotNull(user);
            Assert.Equal(userName, user.Username);
            client.DefaultRequestHeaders.Authorization = null;
            Assert.NotEmpty(await IssueTokenAsync(client, userName, password, cancellationToken));

            await using var scope = factory.Services.CreateAsyncScope();
            var outbox = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<IdentityRoot>>();
            var outboxId = await outbox
                .PersistMessage.AsNoTracking()
                .Where(row =>
                    row.DeliveryType == MessageDeliveryType.Outbox && row.Data.Contains(request.PassportNumber)
                )
                .Select(row => row.Id)
                .SingleAsync(cancellationToken);

            if (!backgroundProcessingEnabled)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                Assert.Null(await channel.BasicGetAsync(queue.QueueName, autoAck: true, cancellationToken));
                return;
            }

            using var deliveryTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deliveryTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            await AssertBrokerDeliveryAsync(
                channel,
                queue.QueueName,
                outboxId,
                user.Id,
                request.PassportNumber,
                deliveryTimeout.Token
            );
        }
        finally
        {
            keyDirectory.Delete(recursive: true);
        }
    }

    private static async Task<string> IssueTokenAsync(
        HttpClient client,
        string username,
        string password,
        CancellationToken cancellationToken
    )
    {
        using var form = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = "client",
                ["client_secret"] = "secret",
                ["username"] = username,
                ["password"] = password,
                ["scope"] = "booking-modular-monolith",
            }
        );
        using var response = await client.PostAsync("/connect/token", form, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        return token.GetProperty("access_token").GetString()!;
    }

    private static async Task AssertBrokerDeliveryAsync(
        IChannel channel,
        string queue,
        Guid outboxId,
        Guid userId,
        string passport,
        CancellationToken cancellationToken
    )
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var result = await channel.BasicGetAsync(queue, autoAck: true, cancellationToken);
            if (result is not null)
            {
                using var envelope = JsonDocument.Parse(result.Body);
                var message = envelope.RootElement.GetProperty("message");
                if (message.GetProperty("id").GetGuid() == userId)
                {
                    Assert.Equal(passport, message.GetProperty("passportNumber").GetString());
                    Assert.Equal(outboxId, Guid.Parse(result.BasicProperties.MessageId!));
                    return;
                }
            }
            else
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }
}
