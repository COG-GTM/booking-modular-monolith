using System.Net;
using Booking;
using BuildingBlocks.Web;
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

    [Fact]
    public async Task EventStore_discovery_is_unhealthy_without_probing_a_node()
    {
        using var probe = new EventStoreProbe(HttpStatusCode.NoContent);
        await using var host = new WebApplicationFactory<BookingProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureAppConfiguration(
                (_, configuration) =>
                    configuration.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:rabbitmq"] = "amqp://localhost",
                            ["ConnectionStrings:eventstore"] = "esdb+discover://cluster.test:2113",
                            ["EventStoreOptions:ConnectionString"] = "esdb://fallback.test:2114",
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
            });
        });

        var healthChecks = host.Services.GetRequiredService<HealthCheckService>();
        var report = await healthChecks.CheckHealthAsync(check => check.Name == "booking-eventstore");
        var eventStore = report.Entries["booking-eventstore"];

        Assert.Equal(HealthStatus.Unhealthy, eventStore.Status);
        Assert.Equal("EventStoreDB readiness requires a direct node connection.", eventStore.Description);
        Assert.Empty(probe.Requests);
    }

    private sealed class EventStoreProbe(HttpStatusCode status) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri? Address)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests.Add((request.Method, request.RequestUri));
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}
