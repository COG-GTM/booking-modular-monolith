using System.Net;
using Booking;
using BuildingBlocks.Web;
using EventStore.Client;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Xunit;
using BookingProgram = Booking.Host.Program;

namespace Integration.Test.Booking.Features;

public class EventStoreHttpReadinessTests
{
    [Theory]
    [InlineData(HttpStatusCode.NoContent, HttpStatusCode.OK, false, "https://eventstore.test:2114/health/live")]
    [InlineData(
        HttpStatusCode.ServiceUnavailable,
        HttpStatusCode.ServiceUnavailable,
        false,
        "https://eventstore.test:2114/health/live"
    )]
    [InlineData(
        HttpStatusCode.ServiceUnavailable,
        HttpStatusCode.ServiceUnavailable,
        true,
        "http://override.test:2115/health/live"
    )]
    public async Task EventStore_availability_affects_readiness_but_not_liveness(
        HttpStatusCode eventStoreStatus,
        HttpStatusCode expectedReadiness,
        bool useConnectionStringOverride,
        string expectedAddress
    )
    {
        using var probe = new EventStoreProbe(eventStoreStatus);
        await using var host = new WebApplicationFactory<BookingProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureAppConfiguration(
                (_, configuration) =>
                    configuration.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:rabbitmq"] = "amqp://localhost",
                            ["EventStoreOptions:ConnectionString"] = "esdb://eventstore.test:2114",
                            ["ConnectionStrings:eventstore"] = useConnectionStringOverride
                                ? "esdb://override.test:2115?tls=false"
                                : null,
                            ["Modules:Booking:BackgroundProcessingEnabled"] = "false",
                            ["PersistMessageOptions:Enabled"] = "false",
                        }
                    )
            );
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IModuleOutboxMigration<BookingRoot>>();
                services.RemoveMassTransitHostedService();
                services.AddHttpClient("EventStoreHttpHealthCheck").ConfigurePrimaryHttpMessageHandler(() => probe);
                services.PostConfigure<HealthCheckServiceOptions>(options =>
                {
                    var externalChecks = options.Registrations.Where(check =>
                        !check.Tags.Contains("live") && check.Name != "booking-eventstore"
                    );
                    foreach (var check in externalChecks.ToArray())
                    {
                        options.Registrations.Remove(check);
                    }
                });
            });
        });
        using var client = host.CreateClient();

        using var live = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Empty(probe.Requests);

        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(expectedReadiness, ready.StatusCode);
        var (method, address) = Assert.Single(probe.Requests);
        Assert.Equal(HttpMethod.Get, method);
        Assert.Equal(new Uri(expectedAddress), address);
    }

    [Theory]
    [InlineData("esdb+discover://cluster.test:2113", false, "https://cluster.test:2113/health/live")]
    [InlineData(
        "esdb+discover://cluster.test:2113,127.0.0.1:2114?tls=false",
        true,
        "http://127.0.0.1:2114/health/live"
    )]
    public async Task EventStore_discovery_probes_configured_seeds(
        string connectionString,
        bool includeHealthySeed,
        string expectedHealthyAddress
    )
    {
        var expectedUri = new Uri(expectedHealthyAddress);
        using var probe = new EventStoreProbe(address =>
            includeHealthySeed && address == expectedUri ? HttpStatusCode.NoContent : HttpStatusCode.ServiceUnavailable
        );
        using var client = new HttpClient(probe);
        var check = new global::Booking.Extensions.Infrastructure.EventStoreHttpHealthCheck(
            client,
            EventStoreClientSettings.Create(connectionString)
        );

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Contains((HttpMethod.Get, expectedUri), probe.Requests);
        if (includeHealthySeed)
            Assert.Contains((HttpMethod.Get, new Uri("http://cluster.test:2113/health/live")), probe.Requests);
        Assert.Equal(includeHealthySeed ? HealthStatus.Healthy : HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task EventStore_direct_node_is_unhealthy_when_unreachable()
    {
        using var probe = new EventStoreProbe(_ => throw new HttpRequestException("Connection refused."));
        using var client = new HttpClient(probe);
        var check = new global::Booking.Extensions.Infrastructure.EventStoreHttpHealthCheck(
            client,
            EventStoreClientSettings.Create("esdb://eventstore.test:2114")
        );

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal("The EventStoreDB HTTP health endpoint could not be reached.", result.Description);
        Assert.Equal(
            (HttpMethod.Get, new Uri("https://eventstore.test:2114/health/live")),
            Assert.Single(probe.Requests)
        );
    }

    [Theory]
    [InlineData(true, HealthStatus.Healthy)]
    [InlineData(false, HealthStatus.Unhealthy)]
    public async Task EventStore_discovery_reports_health_when_a_seed_is_unreachable(
        bool secondSeedIsHealthy,
        HealthStatus expectedStatus
    )
    {
        var firstSeed = new Uri("http://cluster.test:2113/health/live");
        var secondSeed = new Uri("http://127.0.0.1:2114/health/live");
        using var probe = new EventStoreProbe(address =>
            secondSeedIsHealthy && address == secondSeed
                ? HttpStatusCode.NoContent
                : throw new HttpRequestException("Connection refused.")
        );
        using var client = new HttpClient(probe);
        var check = new global::Booking.Extensions.Infrastructure.EventStoreHttpHealthCheck(
            client,
            EventStoreClientSettings.Create("esdb+discover://cluster.test:2113,127.0.0.1:2114?tls=false")
        );

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(expectedStatus, result.Status);
        if (!secondSeedIsHealthy)
            Assert.Equal("No EventStoreDB gossip seed passed its HTTP health check.", result.Description);
        Assert.Equal(2, probe.Requests.Count);
        Assert.Contains((HttpMethod.Get, firstSeed), probe.Requests);
        Assert.Contains((HttpMethod.Get, secondSeed), probe.Requests);
    }

    private sealed class EventStoreProbe(Func<Uri?, HttpStatusCode> getStatus) : HttpMessageHandler
    {
        public EventStoreProbe(HttpStatusCode status)
            : this(_ => status) { }

        public List<(HttpMethod Method, Uri? Address)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests.Add((request.Method, request.RequestUri));
            return Task.FromResult(new HttpResponseMessage(getStatus(request.RequestUri)));
        }
    }
}
